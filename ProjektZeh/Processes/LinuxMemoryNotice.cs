using System.Globalization;
using System.Threading;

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
            + required.ToString(CultureInfo.InvariantCulture) + "."; // kurz: die Menü-Statuszeile hat zwei Zeilen
    }

    /// <summary>#1156: Meldung, nachdem der Kernel einen Prozess wegen Speichermangels beendet hat (etwa den Tab, in dem YouTube lief).</summary>
    internal const string EndedText = "Zu wenig Arbeitsspeicher: Ein Teil des Programms (etwa ein Tab) wurde beendet. Mehr RAM für die VM hilft.";

    private static int ended; // 0 oder 1; nur über Interlocked geschrieben, geteilt zwischen dem Thread des Programms und der Hauptschleife

    /// <summary>Merkt die Meldung vor; aus jedem Thread, ohne Sperre und ohne Allokation. Mehrere Enden vor dem Abholen ergeben eine Meldung.</summary>
    public static void ReportEnded() => Interlocked.Exchange(ref ended, 1);

    /// <summary>Holt die vorgemerkte Meldung einmal ab (Hauptschleife, <c>Desktop.Update</c>) oder liefert null.</summary>
    public static string? TakeEnded() => Volatile.Read(ref ended) != 0 && Interlocked.Exchange(ref ended, 0) != 0 ? EndedText : null;
}
