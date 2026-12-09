using System;
using System.Threading;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.UI;

/// <summary>
/// Eine Hintergrundarbeit je Besitzer (Seite, Fenster). Ohne Dienst (Hosttests, Recovery) laeuft alles synchron in Start.
/// Muster wie <see cref="FileJob"/>, aber ohne <see cref="FileService"/>: Alle Methoden ausser der Arbeit selbst laufen auf der
/// Ereignisschleife, das Ergebnis kommt nur ueber <see cref="Poll"/> dorthin.
/// </summary>
/// <param name="generation">Kennung der Anmeldung; ohne Angabe verfallen Ergebnisse nur nach <see cref="Close"/>.</param>
internal sealed class UiJob(BackgroundTaskService? tasks, Func<int>? generation = null)
{
    // Grenze von BackgroundTaskService.Start; ohne Dienst gilt sie genauso, damit Hosttests denselben Fehlerweg sehen.
    private const int MaximumNameLength = 40;

    private bool closed;
    private int taskId;
    private int startedGeneration;
    // Der Worker schreibt nur diese beiden Felder: progress waehrend der Arbeit, finished erst nach ihrem Ende.
    private long progress;
    private Action? finished;

    public bool IsBusy { get; private set; }
    /// <summary>Leer ohne laufende Arbeit.</summary>
    public string Name { get; private set; } = "";
    /// <summary>Zuletzt gemeldeter Wert aus BackgroundTaskContext.Report.</summary>
    public long Progress => Interlocked.Read(ref progress);

    /// <summary>work laeuft auf dem Worker; danach genau einmal done oder failed aus Poll. Ohne Dienst laufen work und der Rueckruf
    /// schon in Start (wie FileJob). Fehler von Start: kein Rueckruf. name hoechstens 40 Zeichen (Grenze des Dienstes).
    /// Ausnahmen von work werden zu ResultErr.CreateFromException, Abbruch zu FileJob.Cancelled (dieselbe Instanz, keine zweite Meldung).
    /// Beide Rueckrufe duerfen sofort neu starten.</summary>
    public ResultErr Start<T>(string name, Func<BackgroundTaskContext, T> work, Action<T> done, Action<ResultErr> failed)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(failed);
        if (closed) return ResultErr.CreateFailure(ResultCode.Failure, "Fenster geschlossen.");
        if (IsBusy) return ResultErr.CreateFailure(ResultCode.Failure, "Eine Hintergrundarbeit laeuft bereits.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumNameLength)
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Aufgabenname ungueltig (1 bis 40 Zeichen).");
        Interlocked.Exchange(ref progress, 0);
        if (tasks == null)
        {
            Name = name;
            var deliver = Run(new BackgroundTaskContext(Report, CancellationToken.None), work, done, failed);
            // Vor dem Rueckruf freigeben, damit er neu starten kann.
            Name = "";
            deliver();
            return ResultErr.CreateSuccess();
        }
        // Auf der Schleife ziehen: Bis der Worker anlaeuft, kann schon ein anderes Konto angemeldet sein.
        startedGeneration = CurrentGeneration();
        // Eigener Kontext, damit Report auch Progress setzt; die Aufgabenliste des Dienstes sieht den Wert weiterhin.
        var started = tasks.Start(name, context => Volatile.Write(ref finished, Run(
            new BackgroundTaskContext(value => { Report(value); context.Report(value); }, context.Token), work, done, failed)));
        if (!started.IsOK()) return started.Status;
        taskId = started.Value;
        Name = name;
        IsBusy = true;
        return ResultErr.CreateSuccess();
    }

    /// <summary>true, wenn done oder failed lief; nach Close oder Generationswechsel verfaellt das Ergebnis.</summary>
    /// <remarks>Ein verworfener Auftrag bleibt <see cref="IsBusy"/>, bis seine Arbeit wirklich endet: Erst dann ist
    /// <c>finished</c> frei fuer den naechsten Start.</remarks>
    public bool Poll()
    {
        if (!IsBusy) return false;
        bool discard = closed || startedGeneration != CurrentGeneration();
        if (Volatile.Read(ref finished) is not { } deliver)
        {
            if (discard) Cancel();
            return false;
        }
        finished = null;
        IsBusy = false;
        Name = "";
        if (discard) return false;
        deliver();
        return true;
    }

    /// <summary>Kooperativ ueber BackgroundTaskContext.Token: War die Arbeit nicht mehr aufzuhalten, kommt ihr wirkliches
    /// Ergebnis ueber <c>done</c>.</summary>
    public void Cancel()
    {
        if (IsBusy) tasks!.Cancel(taskId);
    }

    /// <summary>Bricht ab und verwirft jedes spaetere Ergebnis; danach lehnt Start ab.</summary>
    public void Close()
    {
        closed = true;
        Cancel();
    }

    private void Report(long value) => Interlocked.Exchange(ref progress, value);

    private int CurrentGeneration() => generation?.Invoke() ?? 0;

    private static Action Run<T>(BackgroundTaskContext context, Func<BackgroundTaskContext, T> work, Action<T> done, Action<ResultErr> failed)
    {
        try
        {
            // Vor dem Anlaufen abgebrochen (Cancel, solange die Aufgabe noch wartete): Arbeit gar nicht erst beginnen.
            context.Token.ThrowIfCancellationRequested();
            T result = work(context);
            return () => done(result);
        }
        catch (OperationCanceledException) { return () => failed(FileJob.Cancelled); }
        catch (Exception exception)
        {
            var error = ResultErr.CreateFromException(exception);
            return () => failed(error);
        }
    }
}
