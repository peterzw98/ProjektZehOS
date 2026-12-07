using System.Collections.Generic;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests;

internal static class ShellCompletion
{
    /// <summary>Vervollstaendigung ohne Datei-Worker: Das Ergebnis liegt sofort vor, ohne Treffer bleibt die Zeile gleich.</summary>
    internal static string Complete(this ShellService shell, string line, int cursor, List<string>? alternatives = null)
    {
        string result = line;
        shell.Complete(line, cursor, (completed, names) => { result = completed; alternatives?.AddRange(names); });
        return result;
    }
}
