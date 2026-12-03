using System;

namespace ProjektZeh.Processes;

/// <summary>
/// Spiegel der Ausgabe eines Linux-Laufs ins serielle Protokoll ("LINUXRUN OUT &lt;hex&gt;"), in Stücken zu höchstens
/// <see cref="MaxBytes"/> Bytes je Zeile. Grund: Cosmos sperrt den Port je Schreibaufruf nur begrenzt lange (Serial.cs,
/// LockSpinLimit); eine lange Zeile (classicube schrieb ~3,5k Hexzeichen) hält den Port länger, als eine andere CPU wartet,
/// und deren Zeile landet mitten im Hex (N5-K, classicube smp4 KVM). Kurze Zeilen halten den Port nur kurz; jedes Stück
/// ist für sich gültiges Hex, die Prüfskripte dekodieren es einzeln. Plattformunabhängig, damit die Hosttests das prüfen.
/// </summary>
internal static class LinuxRunMirror
{
    /// <summary>Höchstens so viele Rohbytes je Zeile (512 Hexzeichen).</summary>
    public const int MaxBytes = 256;

    public const string Prefix = "LINUXRUN OUT ";

    /// <summary>Übergibt <paramref name="data"/> als Zeilen ohne Zeilenende an <paramref name="line"/>; leere Daten ergeben keine Zeile.</summary>
    public static void Write(ReadOnlySpan<byte> data, Action<string> line)
    {
        for (int offset = 0; offset < data.Length; offset += MaxBytes)
        {
            line(Prefix + Convert.ToHexString(data.Slice(offset, Math.Min(MaxBytes, data.Length - offset))));
        }
    }
}
