using System;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;

namespace ProjektZeh.UI;

/// <summary>
/// Eine Hintergrundarbeit je Besitzer (Seite, Fenster). Ohne Dienst (Hosttests, Recovery) laeuft alles synchron in Start.
/// Vertrag Bedienbarkeit G0, Verhalten in G3 nach dem Muster von FileJob. Huelle: Start lehnt jede Arbeit ab.
/// </summary>
// Die Huelle liest den Dienst und die Generation noch nicht; G3 verwendet beide und entfernt die Unterdrueckung.
#pragma warning disable CS9113
internal sealed class UiJob(BackgroundTaskService? tasks, Func<int>? generation = null)
#pragma warning restore CS9113
{
    internal static readonly ResultErr NotImplemented =
        ResultErr.CreateFailure(ResultCode.Failure, "cause='NotImplemented' message='Hintergrundauftrag ist noch nicht umgesetzt.'");

    public bool IsBusy { get; private set; }
    /// <summary>Leer ohne laufende Arbeit.</summary>
    public string Name { get; private set; } = "";
    /// <summary>Zuletzt gemeldeter Wert aus BackgroundTaskContext.Report.</summary>
    public long Progress { get; private set; }

    // Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; G3 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
    /// <summary>work laeuft auf dem Worker; danach genau einmal done oder failed aus Poll. Ohne Dienst laufen work und der Rueckruf
    /// schon in Start (wie FileJob). Fehler von Start: kein Rueckruf. name hoechstens 40 Zeichen (Grenze des Dienstes).
    /// Ausnahmen von work werden zu ResultErr.CreateFromException, Abbruch zu FileJob.Cancelled (dieselbe Instanz, keine zweite Meldung).</summary>
    public ResultErr Start<T>(string name, Func<BackgroundTaskContext, T> work, Action<T> done, Action<ResultErr> failed)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(failed);
        return NotImplemented;
    }

    /// <summary>true, wenn done oder failed lief; nach Close oder Generationswechsel verfaellt das Ergebnis.</summary>
    public bool Poll() => false;

    public void Cancel() { }

    public void Close() { }
#pragma warning restore CA1822
}
