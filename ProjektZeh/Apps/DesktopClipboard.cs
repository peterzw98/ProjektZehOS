using System;
using System.Text;

namespace ProjektZeh.Apps;

/// <summary>
/// #831 Paket 6: systemweite Zwischenablage (nur Text) für Terminalfenster und native Programme (<c>ZEHOS_IOC_CLIP_SET/GET</c>); ersetzt die
/// frühere TerminalClipboard. Höchstens <see cref="MaximumBytes"/> Bytes UTF-8; längerer Text wird an einer Zeichengrenze gekürzt.
/// Wird bei Sitzungswechsel geleert, damit nach dem Abmelden nichts mitlesbar ist.
/// <para>
/// Aufrufer sind der Desktopthread (Terminal) und die Syscall-Threads der Programme. <see cref="gate"/> ist eine Blattsperre: darin wird nur
/// der Verweis getauscht, keine andere Sperre genommen und nichts protokolliert. In der Reihenfolge steht sie nach jeder anderen Sperre
/// (das Gerät ruft sie außerhalb seiner Sperre, eine Nennung unter einer Gerätesperre wäre ebenfalls zulässig, nie umgekehrt).
/// </para>
/// </summary>
internal static class DesktopClipboard
{
    /// <summary>Grenze der Ablage in Bytes UTF-8 (<c>ZEHOS_CLIP_MAX</c>).</summary>
    public const int MaximumBytes = 65536;

    private static readonly object gate = new();
    private static string text = "";

    public static string Text
    {
        get
        {
            lock (gate) return text;
        }
        set
        {
            // Kürzen außerhalb der Sperre (allokiert); nur der Tausch des Verweises liegt darin.
            string bounded = Bound(value ?? "");
            lock (gate) text = bounded;
        }
    }

    public static void Clear()
    {
        lock (gate) text = "";
    }

    // Ein ersetztes ungültiges Byte wird beim Lesen drei Bytes lang (U+FFFD); deshalb die Grenze auf dem fertigen String prüfen,
    // sonst könnte GET eine Länge über ZEHOS_CLIP_MAX melden, die libzehos nie abholen kann.
    internal static string Bound(string value)
    {
        if (value.Length <= MaximumBytes / 3 || Encoding.UTF8.GetByteCount(value) <= MaximumBytes) return value;
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        int cut = MaximumBytes;
        while (cut > 0 && (bytes[cut] & 0xC0) == 0x80) cut--;
        return Encoding.UTF8.GetString(bytes, 0, cut);
    }
}
