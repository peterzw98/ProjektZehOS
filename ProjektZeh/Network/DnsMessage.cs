using System;
using System.Collections.Generic;
using System.Text;
using ProjektZeh.Shared;

namespace ProjektZeh.Network;

/// <summary>
/// #948: DNS-Anfrage nach einer IPv4-Adresse (RFC 1035) und Auswertung der Antwort, rein und ohne Netzwerk. Der Kernel nutzt das statt
/// Cosmos' DnsClient, dessen Receive NXDOMAIN und Serverfehler nicht vom Ausbleiben der Antwort unterscheidet (3.0.97-zehos.6): ein nicht
/// existierender Name (test.de fragt images1.test.de) hielt die Auflösung bis zum Zeitlimit von 5 s auf und mit ihr alle folgenden Namen.
/// Ergebnis: Erfolg mit der Adresse in Rechnerreihenfolge; <see cref="ResultCode.NotFound"/> (NXDOMAIN oder keine A-Adresse am Ende der
/// CNAME-Kette) und <see cref="ResultCode.Failure"/> (anderer RCODE, oder abgeschnittene Antwort ohne Adresse: kein TCP-Fallback) sind endgültige Antworten; <see cref="ResultCode.InvalidArgument"/>
/// heißt fremdes oder unbrauchbares Paket, der Aufrufer wartet weiter.
/// </summary>
internal static class DnsMessage
{
    public const int Port = 53;
    private const int HeaderBytes = 12, TypeA = 1, TypeCname = 5, ClassIn = 1, RcodeNameError = 3, MaxNameChars = 253;

    /// <summary>Standardanfrage mit RD und einer Frage (Typ A, Klasse IN); <paramref name="host"/> ist bereits geprüft (NetworkTarget.ValidateHost).</summary>
    public static byte[] CreateQuery(ushort id, string host)
    {
        // Je Label ein Längenbyte statt des Punkts, ein führendes Längenbyte und die abschließende Null.
        var query = new byte[HeaderBytes + host.Length + 2 + 4];
        query[0] = (byte)(id >> 8);
        query[1] = (byte)id;
        query[2] = 0x01; // RD
        query[5] = 1; // QDCOUNT
        int i = HeaderBytes;
        foreach (string label in host.Split('.'))
        {
            query[i++] = (byte)label.Length;
            foreach (char c in label) query[i++] = (byte)c;
        }

        query[i + 2] = TypeA;
        query[i + 4] = ClassIn;
        return query;
    }

    /// <summary>Wertet die Antwort auf die Anfrage <paramref name="id"/> nach <paramref name="host"/> aus (siehe Klassenbeschreibung).</summary>
    public static ResultObject<uint> ParseResponse(ReadOnlySpan<byte> response, ushort id, string host)
    {
        if (response.Length < HeaderBytes || Read16(response, 0) != id) return Ignored("Kennung passt nicht.");
        if ((response[2] & 0xf8) != 0x80) return Ignored("Keine Antwort auf eine Standardanfrage.");
        int pos = HeaderBytes;
        string? question = Read16(response, 4) == 1 ? ReadName(response, ref pos) : null;
        if (question == null || pos + 4 > response.Length || !string.Equals(question, host, StringComparison.OrdinalIgnoreCase)
            || Read16(response, pos) != TypeA || Read16(response, pos + 2) != ClassIn)
        {
            return Ignored("Antwort passt nicht zur Frage.");
        }

        pos += 4;
        int rcode = response[3] & 0x0f;
        if (rcode == RcodeNameError) return Final(ResultCode.NotFound, "DnsNameError", "Name existiert nicht (NXDOMAIN).");
        if (rcode != 0) return Final(ResultCode.Failure, "DnsServerError", "DNS-Server meldet Fehler (RCODE " + rcode + ").");

        var records = new List<(string Owner, int Type, int Data, int Length, string? Target)>();
        for (int count = Read16(response, 6); count > 0; count--)
        {
            string? owner = ReadName(response, ref pos);
            if (owner == null || pos + 10 > response.Length) return Ignored("Antwortabschnitt abgeschnitten.");
            int type = Read16(response, pos), length = Read16(response, pos + 8), data = pos + 10;
            if (data + length > response.Length) return Ignored("Antwortabschnitt abgeschnitten.");
            string? target = null;
            if (type == TypeCname)
            {
                int at = data;
                target = ReadName(response[..(data + length)], ref at);
                if (target == null) return Ignored("CNAME-Ziel unlesbar.");
            }

            records.Add((owner, type, data, length, target));
            pos = data + length;
        }

        // Der Kette folgen, höchstens ein Schritt je Satz; eine CNAME-Schleife endet so ohne Adresse.
        string current = host;
        for (int hop = 0; hop < records.Count; hop++)
        {
            int alias = records.FindIndex(r => r.Type == TypeCname && string.Equals(r.Owner, current, StringComparison.OrdinalIgnoreCase));
            if (alias < 0) break;
            current = records[alias].Target!;
        }

        foreach (var record in records)
        {
            if (record.Type == TypeA && record.Length == 4 && string.Equals(record.Owner, current, StringComparison.OrdinalIgnoreCase))
            {
                return ResultObjectFactory.CreateSuccess((uint)(Read16(response, record.Data) << 16 | Read16(response, record.Data + 2)));
            }
        }

        if ((response[2] & 0x02) != 0) return Final(ResultCode.Failure, "DnsTruncated", "DNS-Antwort abgeschnitten (TC), kein TCP-Fallback.");
        return Final(ResultCode.NotFound, "DnsNoAddress", "Keine IPv4-Adresse für den Namen.");
    }

    /// <summary>
    /// Liest einen Namen ab <paramref name="pos"/> und setzt <paramref name="pos"/> hinter dessen Platz in der Nachricht; null, wenn er
    /// unlesbar ist. Kompressionszeiger dürfen nur rückwärts zeigen: Eine Schleife bräuchte dann ein Label und verlängerte den Namen, sie
    /// endet also an der Höchstlänge.
    /// </summary>
    private static string? ReadName(ReadOnlySpan<byte> message, ref int pos)
    {
        var name = new StringBuilder();
        int p = pos, after = -1;
        while (true)
        {
            if (p >= message.Length) return null;
            int length = message[p];
            if (length == 0)
            {
                p++;
                break;
            }

            if ((length & 0xc0) == 0xc0)
            {
                if (p + 1 >= message.Length) return null;
                int target = ((length & 0x3f) << 8) | message[p + 1];
                if (target >= p) return null;
                if (after < 0) after = p + 2;
                p = target;
                continue;
            }

            if ((length & 0xc0) != 0 || p + 1 + length > message.Length) return null; // 0x40 und 0x80 sind reserviert
            if (name.Length > 0) name.Append('.');
            for (int k = 1; k <= length; k++) name.Append((char)message[p + k]);
            if (name.Length > MaxNameChars) return null;
            p += 1 + length;
        }

        pos = after < 0 ? p : after;
        return name.ToString();
    }

    private static int Read16(ReadOnlySpan<byte> data, int at) => data[at] << 8 | data[at + 1];

    private static ResultObject<uint> Ignored(string message) => Final(ResultCode.InvalidArgument, "DnsIgnored", message);

    private static ResultObject<uint> Final(ResultCode code, string cause, string message) =>
        ResultObjectFactory.CreateFailure<uint>(code, "cause='" + cause + "' message='" + message + "'");
}
