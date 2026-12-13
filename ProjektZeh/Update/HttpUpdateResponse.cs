using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProjektZeh.Update;

/// <summary>Begrenztes HTTP ohne Umleitungen oder Transfercodierung; die Signatur prueft erst der Updatedienst.</summary>
internal static class HttpUpdateResponse
{
    public static byte[] Read(Stream stream, int maximumBytes)
    {
        byte[] body = new byte[(int)ReadLength(stream, maximumBytes)];
        int offset = 0;
        while (offset < body.Length)
        {
            int count = stream.Read(body, offset, Math.Min(65536, body.Length - offset));
            if (count == 0) throw new EndOfStreamException("Unvollstaendige HTTP-Datei.");
            offset += count;
        }
        return body;
    }

    /// <summary>Liest nur den Header und liefert die Content-Length; der Body bleibt im Strom, etwa fuer Paketdownloads.</summary>
    public static long ReadLength(Stream stream, long maximumBytes, string expectedStatus = "200", string? expectedRange = null)
    {
        var header = new StringBuilder();
        byte[] single = new byte[1];
        while (header.Length < 8192)
        {
            if (stream.Read(single, 0, 1) == 0) throw new EndOfStreamException("Unvollstaendiger HTTP-Header.");
            byte value = single[0];
            if (value > 127 || value == 0) throw new IOException("Ungueltiger HTTP-Header.");
            header.Append((char)value);
            int length = header.Length;
            if (length >= 4 && header[length - 4] == '\r' && header[length - 3] == '\n' && header[length - 2] == '\r' && header[length - 1] == '\n')
                return ParseHeader(header.ToString(), maximumBytes, expectedStatus, expectedRange);
        }
        throw new IOException("HTTP-Header ist zu gross.");
    }

    /// <summary>
    /// P2a: Header der Antwort auf "Range: bytes=offset-". Verlangt Status 206, genau den angefragten Bereich bis zum Dateiende und
    /// die passende Laenge; der Body (size - offset Bytes) bleibt im Strom.
    /// </summary>
    public static void ReadRangeHeader(Stream stream, long offset, long size)
    {
        if (offset <= 0 || offset >= size) throw new ArgumentOutOfRangeException(nameof(offset));
        long length = ReadLength(stream, size - offset, "206",
            "bytes " + offset.ToString(CultureInfo.InvariantCulture) + "-" + (size - 1).ToString(CultureInfo.InvariantCulture) + "/" + size.ToString(CultureInfo.InvariantCulture));
        if (length != size - offset) throw new IOException("Laenge des Teilabrufs passt nicht.");
    }

    private static long ParseHeader(string header, long maximumBytes, string expectedStatus, string? expectedRange)
    {
        string[] lines = header.Split("\r\n", StringSplitOptions.None);
        string[] status = lines[0].Split(' ');
        if (status.Length < 2 || status[0] is not ("HTTP/1.0" or "HTTP/1.1") || status[1] != expectedStatus)
        {
            if (expectedStatus == "206" && status.Length >= 2 && status[0] is ("HTTP/1.0" or "HTTP/1.1") && status[1] == "200")
                throw new IOException("Server liefert keine Teilabrufe (Status 200 statt 206).");
            // 404 eigens (FileNotFoundException ist eine IOException, bisherige Aufrufer sehen keinen Unterschied): pkg update
            // behandelt einen fehlenden Katalog einer Art als "keine Pakete dieser Art auf der Quelle" (PKG-B).
            if (status.Length >= 2 && status[0] is ("HTTP/1.0" or "HTTP/1.1") && status[1] == "404")
                throw new FileNotFoundException("HTTP-Download abgelehnt: " + lines[0]);
            throw new IOException("HTTP-Download abgelehnt: " + lines[0]);
        }
        long size = -1;
        string? range = null;
        for (int index = 1; index < lines.Length - 2; index++)
        {
            int colon = lines[index].IndexOf(':');
            if (colon <= 0) throw new IOException("Ungueltiger HTTP-Header.");
            string name = lines[index][..colon];
            string value = lines[index][(colon + 1)..].Trim();
            if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                throw new IOException("HTTP-Transfercodierung wird nicht unterstuetzt.");
            if (name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) && !value.Equals("identity", StringComparison.OrdinalIgnoreCase))
                throw new IOException("HTTP-Inhaltscodierung wird nicht unterstuetzt.");
            if (name.Equals("Content-Range", StringComparison.OrdinalIgnoreCase)) range = value;
            if (!name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            if (size != -1 || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 0 || size > maximumBytes)
                throw new IOException("Ungueltige oder zu grosse HTTP-Dateilaenge.");
        }
        if (expectedRange != null && !string.Equals(range, expectedRange, StringComparison.Ordinal))
            throw new IOException("Content-Range passt nicht zur Anfrage.");
        if (size == -1) throw new IOException("Content-Length fehlt.");
        return size;
    }
}
