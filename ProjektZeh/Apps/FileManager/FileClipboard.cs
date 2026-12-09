using System;
using System.Threading;

namespace ProjektZeh.Apps.FileManager;

/// <summary>
/// Ein gemerkter Eintrag für Kopieren/Ausschneiden zwischen Dateimanager-Fenstern (Bedienbarkeit F3); gilt nur für die Anmeldung, in der
/// er gesetzt wurde. Die Anmeldung erkennt der Aufrufer an <c>UserSession.Generation</c>; alle Desktopfenster teilen dieselbe Sitzung.
/// <para>
/// Die Hauptschleife des Desktops setzt und liest (Tastenkürzel und Menü des Dateimanagers); der Worker eines Dateiauftrags leert nach
/// gelungenem Verschieben mit <see cref="ClearMoved"/>. Der Eintrag ist ein unveränderlicher Verweis, der als Ganzes getauscht wird;
/// <see cref="ClearMoved"/> tauscht nur per CompareExchange, damit ein inzwischen gemerkter Eintrag bleibt (docs/SMP_AUDIT.md).
/// </para>
/// </summary>
internal static class FileClipboard
{
    private sealed record Entry(string Path, bool IsDirectory, bool Cut, int Generation);

    private static volatile Entry? entry;

    public static void Set(string path, bool isDirectory, bool cut, int generation) => entry = new(path, isDirectory, cut, generation);

    /// <summary>null, wenn nichts gemerkt ist oder der Eintrag aus einer anderen Anmeldung stammt; dieser verfällt dabei.</summary>
    public static (string Path, bool IsDirectory, bool Cut)? Get(int generation)
    {
        var current = entry;
        if (current == null) return null;
        if (current.Generation != generation)
        {
            // Nach Ab- und Anmeldung darf kein Pfad des vorigen Kontos stehen bleiben.
            entry = null;
            return null;
        }
        return (current.Path, current.IsDirectory, current.Cut);
    }

    public static void Clear() => entry = null;

    /// <summary>Leert die Ablage nur, wenn sie noch das Ausschneiden genau dieses Pfads enthält.</summary>
    public static void ClearMoved(string path)
    {
        var current = entry;
        if (current is { Cut: true } && string.Equals(current.Path, path, StringComparison.Ordinal))
            Interlocked.CompareExchange(ref entry, null, current);
    }
}
