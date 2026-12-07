using System;
using System.Threading;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;

namespace ProjektZeh.Storage;

/// <summary>
/// Eine Dateioperation je Besitzer (Shell, Fenster) auf einem Worker (#926). Alle Methoden ausser der Arbeit selbst laufen auf der
/// Ereignisschleife. Token und Kontomomentaufnahme haengen am <see cref="FileService"/>: je Dienst nur ein FileJob, und solange
/// <see cref="IsBusy"/> gilt, greift die Schleife nicht selbst ueber denselben Dienst zu.
/// </summary>
/// <param name="tasks">Ohne Dienst (Hosttests, Installer, Recovery) laeuft alles synchron in <see cref="Start"/>.</param>
/// <param name="generation">Kennung der Anmeldung; ohne Angabe die der Sitzung von <paramref name="files"/>.</param>
internal sealed class FileJob(FileService files, BackgroundTaskService? tasks, Func<int>? generation = null)
{
    /// <summary>Genau dieses Objekt bekommt <c>failed</c> nach einem Abbruch; der Besitzer vergleicht die Referenz.</summary>
    internal static readonly ResultErr Cancelled = ResultErr.CreateFailure(ResultCode.Failure, "cause='Cancelled' message='Abgebrochen.'");

    private bool closed;
    private int taskId;
    private bool cancellable;
    private int startedGeneration;
    // Einziges Feld, das der Worker schreibt, und erst nach dem Ende der Arbeit.
    private Action? finished;

    public bool IsBusy { get; private set; }

    /// <summary>
    /// <paramref name="work"/> laeuft auf dem Worker, danach genau einmal <paramref name="done"/> oder <paramref name="failed"/> aus
    /// <see cref="Poll"/>. Beide duerfen sofort neu starten. Liefert Start einen Fehler, laeuft keiner der Rueckrufe.
    /// </summary>
    /// <param name="cancellable">
    /// false fuer angefordertes Speichern: Es laeuft auch nach Abbruch oder Kontowechsel und blockiert bis zum Ende die Energieaktion.
    /// </param>
    public ResultErr Start<T>(string name, Func<T> work, Action<T> done, Action<ResultErr> failed, bool cancellable = true)
    {
        if (closed) return ResultErr.CreateFailure(ResultCode.Failure, "Sitzung geschlossen.");
        if (IsBusy) return ResultErr.CreateFailure(ResultCode.Failure, "Eine Dateioperation laeuft bereits.");
        if (tasks == null)
        {
            Run(work, done, failed)();
            return ResultErr.CreateSuccess();
        }
        // Auf der Schleife ziehen: Bis der Worker anlaeuft, kann schon ein anderes Konto angemeldet sein.
        UserSession? snapshot = files.Session?.Snapshot();
        startedGeneration = CurrentGeneration();
        var started = tasks.Start(name, context => Volatile.Write(ref finished, Run(() =>
        {
            var token = cancellable ? context.Token : CancellationToken.None;
            files.BeginOperation(snapshot, token);
            token.ThrowIfCancellationRequested();
            return work();
        }, done, failed)));
        if (!started.IsOK()) return started.Status;
        taskId = started.Value;
        this.cancellable = cancellable;
        IsBusy = true;
        return ResultErr.CreateSuccess();
    }

    /// <summary>Holt ein fertiges Ergebnis ab; nach <see cref="Close"/> oder Kontowechsel verfaellt es.</summary>
    /// <returns>true, wenn <c>done</c> oder <c>failed</c> lief.</returns>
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
        files.EndOperation();
        IsBusy = false;
        if (discard) return false;
        deliver();
        return true;
    }

    /// <summary>Kooperativ: War die Arbeit nicht mehr aufzuhalten, kommt ihr wirkliches Ergebnis ueber <c>done</c>.</summary>
    public void Cancel()
    {
        if (IsBusy && cancellable) tasks!.Cancel(taskId);
    }

    public void Close()
    {
        closed = true;
        Cancel();
    }

    private int CurrentGeneration() => generation?.Invoke() ?? files.Session?.Generation ?? 0;

    private static Action Run<T>(Func<T> work, Action<T> done, Action<ResultErr> failed)
    {
        try
        {
            T result = work();
            return () => done(result);
        }
        catch (OperationCanceledException) { return () => failed(Cancelled); }
        catch (Exception exception)
        {
            var error = ResultErr.CreateFromException(exception);
            return () => failed(error);
        }
    }
}
