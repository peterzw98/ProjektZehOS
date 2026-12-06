using System.Globalization;

namespace ProjektZeh.Processes;

/// <summary>
/// #966: Warnung vor dem Start eines nativen Pakets, wenn der freie Arbeitsspeicher unter <c>memory-mib</c> des Manifests liegt.
/// Plattformunabhängig, damit die Hosttests die Grenze prüfen; der Start bleibt trotzdem möglich (die Zahl ist eine Angabe des Pakets).
/// </summary>
internal static class LinuxMemoryNotice
{
    /// <summary>Text für den Benutzer oder null, wenn das Manifest keinen Wert nennt oder der freie Speicher ihn erreicht (Gleichstand warnt nicht).</summary>
    public static string? Low(ulong freeMiB, int? requiredMiB)
    {
        if (requiredMiB is not int required || freeMiB >= (ulong)required) return null;
        return "Wenig RAM: frei " + freeMiB.ToString(CultureInfo.InvariantCulture) + " MiB, Paket braucht "
            + required.ToString(CultureInfo.InvariantCulture) + ". Mehr RAM geben."; // kurz: die Menü-Statuszeile hat zwei Zeilen
    }
}
