using System;
using System.Threading;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;

namespace ProjektZeh.Security;

/// <summary>
/// Gemeinsamer Kennwortbaustein (Bedienbarkeit SK): ein Worker, ein Zaehler und eine Fehlerabbildung fuer Shell, Anmeldung und
/// Einstellungsseiten. Hashen und Pruefen laufen auf dem Worker, die Uebernahme auf der Hauptschleife (<see cref="PasswordJob.Poll"/>).
/// </summary>
/// <remarks>
/// Kennwoerter, Ausnahmetexte und Ausnahmetypen der Arbeit werden nie protokolliert oder angezeigt: Meldungen aus Hash- oder
/// Vergleichsfehlern koennen Kennwortdetails enthalten. Die Rueckgabe der Uebernahme (Teil 2) stammt aus dem Kontodienst und ist frei davon.
/// </remarks>
internal sealed class PasswordJobs
{
    /// <summary>Hoechstens so viele Berechnungen gleichzeitig; mehr wuerden Hauptschleife und Speicher spuerbar belasten.</summary>
    public const int MaximumRunning = 2;

    /// <summary>Die Instanz des Kernels; der Kernel startet ihren Worker beim Boot (<see cref="Start"/>).</summary>
    internal static PasswordJobs Shared { get; } = new();

    internal const string BusyMessage = "Kennwortdienst ausgelastet. Nach Abschluss erneut eingeben.";
    internal const string PrepareFailedMessage = "Kennwortoperation konnte nicht vorbereitet werden.";
    internal const string NoHardwareRandomMessage = "Ohne RDRAND/RDSEED/virtio-rng keine Kontoanlage oder Kennwortaenderung.";
    internal const string FailedMessage = "Kennwortoperation fehlgeschlagen. Kennwortlaenge oder sichere Zufallsquelle pruefen.";

    private readonly DedicatedWorker worker;
    private int running;

    public PasswordJobs(DedicatedWorker? worker = null) => this.worker = worker ?? new DedicatedWorker();

    /// <summary>Eine Berechnung laeuft noch (Energieaktionen warten darauf). Faellt, sobald die Berechnung fertig ist, auch wenn
    /// niemand mehr pollt: geschlossene Sitzungen holen ihr Ergebnis nie ab.</summary>
    public bool HasRunning => Volatile.Read(ref running) != 0;

    /// <summary>Legt den Worker an, solange ein Thread-Start noch sicher Platz findet (Boot).</summary>
    public ResultErr Start() => worker.Start();

    /// <summary>
    /// Rechnet <paramref name="work"/> auf dem gemeinsamen Worker. Abgelehnt bei mehr als <see cref="MaximumRunning"/>.
    /// Ausnahmen werden zu Meldungen ohne Kennwortdetails; fehlender Hardwarezufall zu einer eigenen Meldung.
    /// </summary>
    public ResultObject<PasswordJob> Post(Func<Func<ResultErr>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return PostPrepared(() => work);
    }

    /// <summary>
    /// Wie <see cref="Post(Func{Func{ResultErr}})"/>, bereitet die Arbeit aber erst nach bestandener Grenze auf dem Aufrufer vor
    /// (Reihenfolge der Shell: erst die Grenze, dann die Eingabe auswerten). Scheitert die Vorbereitung, wird nichts gerechnet.
    /// </summary>
    internal ResultObject<PasswordJob> PostPrepared(Func<Func<Func<ResultErr>>> prepare)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        // Geschlossene Fenster duerfen die globale Grenze nicht durch neue Sitzungen umgehen.
        if (Interlocked.Increment(ref running) > MaximumRunning)
        {
            Interlocked.Decrement(ref running);
            return ResultObjectFactory.CreateFailure<PasswordJob>(ResultCode.Failure, BusyMessage);
        }
        Func<Func<ResultErr>> work;
        try { work = prepare(); }
        catch
        {
            Interlocked.Decrement(ref running);
            return ResultObjectFactory.CreateFailure<PasswordJob>(ResultCode.Failure, PrepareFailedMessage);
        }
        var job = new PasswordJob();
        var started = worker.Post(() =>
        {
            Func<ResultErr> completion;
            try { completion = work(); }
            catch (HardwareRandomUnavailableException)
            {
                completion = static () => ResultErr.CreateFailure(ResultCode.Failure, NoHardwareRandomMessage);
            }
            catch (Exception)
            {
                // Ausnahmen koennen Kennwortdetails enthalten und werden deshalb nicht ausgegeben.
                completion = static () => ResultErr.CreateFailure(ResultCode.Failure, FailedMessage);
            }
            Interlocked.Decrement(ref running);
            job.Complete(completion);
        });
        if (!started.IsOK())
        {
            Interlocked.Decrement(ref running);
            return ResultObjectFactory.CreateFailure<PasswordJob>(ResultCode.Failure, "Kennwortoperation konnte nicht gestartet werden: " + started.Message);
        }
        return ResultObjectFactory.CreateSuccess(job);
    }
}

/// <summary>Ein laufender Kennwortauftrag; nur die Hauptschleife ruft <see cref="Poll"/>.</summary>
internal sealed class PasswordJob
{
    private Func<ResultErr>? completion;
    private int state; // 0 rechnet, 1 gerechnet, 2 abgeholt

    /// <summary>Die Berechnung ist fertig und das Ergebnis noch nicht abgeholt.</summary>
    public bool IsComplete => Volatile.Read(ref state) == 1;

    /// <summary>Auf der Hauptschleife: true, sobald gerechnet ist; <paramref name="result"/> ist dann das Ergebnis der Uebernahme
    /// (laeuft in Poll, also genau einmal). Danach liefert Poll false.</summary>
    public bool Poll(out ResultErr result)
    {
        result = ResultErr.CreateSuccess();
        if (Volatile.Read(ref state) != 1) return false;
        var apply = completion!;
        completion = null;
        Volatile.Write(ref state, 2);
        result = apply();
        return true;
    }

    /// <summary>Verwirft ein fertiges Ergebnis ohne Uebernahme (geschlossene Sitzung); true, wenn es fertig war.</summary>
    public bool Discard()
    {
        if (Volatile.Read(ref state) != 1) return false;
        completion = null;
        Volatile.Write(ref state, 2);
        return true;
    }

    internal void Complete(Func<ResultErr> value)
    {
        completion = value;
        // Freigabe: completion ist vor dem Zustandswechsel sichtbar (Poll liest mit Volatile.Read).
        Volatile.Write(ref state, 1);
    }
}
