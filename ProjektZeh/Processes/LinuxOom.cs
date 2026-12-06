using System;
using System.Collections.Generic;
using System.Threading;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Processes;

/// <summary>
/// #967: Fehlt dem Kernel ein Frame, endet nicht mehr der Prozess, der ihn zufällig brauchte, sondern der größte Blattprozess des Laufs
/// (Linux: <c>oom_badness</c> wählt nach Speicher). Der erste Prozess und Prozesse mit laufenden Kindern scheiden aus: Das Ende des
/// ersten beendet den Lauf, und Kinder verlören ihren Elternprozess. Gezählt werden private Seiten, denn nur sie werden sicher frei;
/// Frames einer memfd leben weiter, solange ein anderer Prozess sie hält.
/// <para>
/// Alles hier läuft im Seitenfehler oder am Anfang eines Aufrufs ohne <c>_memGate</c>, Dateisperre oder eine andere Sperre des Prozesses: Das Opfer braucht sie, um zu
/// enden (Dateien schließen, Speicher freigeben). <see cref="OomGate"/> steht deshalb zuoberst und deckt nur die Auswahl.
/// </para>
/// </summary>
internal sealed partial class LinuxUserProcess
{
    /// <summary>Ein Opfer zur Zeit: Zwei CPUs im Speichermangel beenden sonst zwei Prozesse, obwohl einer genügt.</summary>
    private static readonly object OomGate = new();

    /// <summary>Zahl der ganz freigegebenen Adressräume; ändert sie sich nach einem erfolglosen Versuch, lohnt erst ein neuer.</summary>
    private static long memoryReleases;

    // Das zuletzt gewählte Opfer, bis sein Speicher frei ist; für Aufrufe anderer Prozesse (WaitForOomVictim). Ein Lauf zur Zeit.
    private static LinuxUserProcess? dyingVictim;

    /// <summary>
    /// So oft schläft der Anforderer je <see cref="OomSliceNanos"/> (zusammen mindestens 5 s). Das Opfer braucht bis zu zwei Scheiben von
    /// 50 ms (Warten im Kernel, Warten auf seine Threads) und die Zeit zum Freigeben.
    /// </summary>
    private const int OomSlices = 500;
    private const long OomSliceNanos = 10_000_000;

    /// <summary>Kernel: meldet das Opfer und seine privaten Seiten (serielle Zeile); gerufen ohne Sperre.</summary>
    public Action<LinuxUserProcess, long>? OnOomVictim { get; set; }

    // Nach dem Zähler gesetzt (DestroyMemory): Wer den Prozess hier als fertig sieht, sieht auch den neuen Stand von memoryReleases.
    private volatile bool _memoryReleased;

    // Unter OomGate gesetzt. Wählt ein Thread den eigenen Prozess, steht dessen Ende erst fest, wenn er den Ring 3 verlassen hat; bis dahin
    // hält das Feld andere Threads davon ab, noch jemanden zu beenden.
    private bool _oomVictim;

    /// <summary>Beendet, aber der Speicher ist noch belegt: Seine Frames kommen bald, ein weiteres Opfer wäre zu viel.</summary>
    private bool EndsWithMemory => (_oomVictim || ExitCode != null || IsAborted) && !_memoryReleased;

    /// <summary>
    /// Vor einem Aufruf, ohne Sperre: wartet höchstens die Frist, bis das Opfer seinen Speicher abgegeben hat. Bis dahin bekäme ein Aufruf, der
    /// in eine neue Seite schreibt, -EFAULT; warten kann er dort nicht mehr, denn er hält Sperren, die das Opfer zum Enden braucht.
    /// </summary>
    public void WaitForOomVictim()
    {
        LinuxUserProcess? victim = Volatile.Read(ref dyingVictim);
        if (victim == null || EndsWithMemory)
        {
            return;
        }

        for (int i = 0; i < OomSlices && !victim._memoryReleased && !IsAborted; i++)
        {
            SleepNanos(OomSliceNanos);
        }

        // Auch nach Ablauf der Frist: Ein Opfer, das nicht endet, darf nicht jeden weiteren Aufruf aufhalten.
        _ = Interlocked.CompareExchange(ref dyingVictim, null, victim);
    }

    // Nach einem Versuch ohne Opfer: bis dahin kein neuer, sonst sammelte fast jeder Aufruf des Prozesses umsonst.
    private long _noRoomUntilNanos;
    private const long NoRoomPauseNanos = 1_000_000_000;

    /// <summary>
    /// Am Anfang eines Aufrufs, ohne Sperre, wenn <paramref name="enough"/> nicht gilt: macht Platz für die Seiten, in die er schreibt, denn mitten
    /// im Aufruf bliebe nur -EFAULT. Nie der eigene Prozess, und nicht für Aufrufe, die selbst Speicher freigeben.
    /// </summary>
    public void MakeRoomForCall(long number, Func<bool> enough)
    {
        if (number is LinuxSyscalls.Munmap or LinuxSyscalls.Madvise or LinuxSyscalls.Exit or LinuxSyscalls.ExitGroup
            || EndsWithMemory || MonotonicNanos < Volatile.Read(ref _noRoomUntilNanos))
        {
            return;
        }

        if (!ReclaimForThread(enough))
        {
            Volatile.Write(ref _noRoomUntilNanos, MonotonicNanos + NoRoomPauseNanos);
        }
    }

    /// <summary>
    /// clone eines Threads und <see cref="MakeRoomForCall"/>, ohne Sperre: macht Platz, bis <paramref name="enough"/> gilt (bei clone: Kernelstapel
    /// über der Reserve). Vorher meldete clone gleich -EAGAIN, und Ladybirds erster Prozess bricht daran ab. false: wie bisher -EAGAIN, auch
    /// wenn der Aufrufer selbst der größte wäre.
    /// </summary>
    public bool ReclaimForThread(Func<bool> enough)
    {
        if (FrameReclaim.Retry(enough, static () => GC.Collect(), static () => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency))
        {
            return true;
        }

        for (int i = 0; i < OomSlices; i++)
        {
            long releases = Volatile.Read(ref memoryReleases);
            if (enough())
            {
                return true;
            }

            if (!ReclaimFromRun(releases, mayEndSelf: false))
            {
                return false;
            }

            SleepNanos(OomSliceNanos);
        }

        return false;
    }

    /// <summary>
    /// Nach einem Seitenfehler ohne freien Frame, ohne Sperre gerufen. true: gleich noch einmal versuchen, denn Speicher wurde oder wird frei
    /// (ein Prozess des Laufs endet schon oder ist jetzt das Opfer). false: kein anderer Prozess kommt in Frage, der Aufrufer endet wie bisher.
    /// </summary>
    /// <param name="seenReleases"><see cref="memoryReleases"/> vor dem erfolglosen Versuch.</param>
    /// <param name="mayEndSelf">false, wenn der Aufrufer bei false weiterläuft: Dann ist er auch als größter Prozess kein Opfer.</param>
    private bool ReclaimFromRun(long seenReleases, bool mayEndSelf = true)
    {
        LinuxUserProcess? victim = null;
        long frames = 0;
        lock (OomGate)
        {
            if (EndsWithMemory)
            {
                return false;
            }

            LinuxUserProcess root = RunRoot();
            var all = new List<LinuxUserProcess>();
            Collect(root, all);
            foreach (LinuxUserProcess p in all)
            {
                if (p.InVfork)
                {
                    continue; // kein eigener Speicher
                }

                if (p.EndsWithMemory)
                {
                    return true;
                }

                long held = p.PrivateFrames;
                if (held > frames && !ReferenceEquals(p, root) && !HasLiveChild(p))
                {
                    victim = p;
                    frames = held;
                }
            }

            // Nach dem Durchgang gelesen: Wer eben noch endete und jetzt fertig ist, hat vorher gezählt.
            if (Volatile.Read(ref memoryReleases) != seenReleases)
            {
                return true;
            }

            if (victim == null || (!mayEndSelf && ReferenceEquals(victim, this)))
            {
                return false;
            }

            victim._oomVictim = true;
            Volatile.Write(ref dyingVictim, victim);
        }

        // Ohne OomGate: SIGKILL nimmt Sperren des Opfers. Andere warten seit _oomVictim befristet auf dessen Speicher, nicht hier auf die Sperre.
        OnOomVictim?.Invoke(victim, frames);
        if (ReferenceEquals(victim, this))
        {
            return false; // sein Seitenfehler beendet ihn wie bisher mit SIGKILL
        }

        _ = SignalProcess(victim, 9);
        return true;
    }

    private static bool HasLiveChild(LinuxUserProcess p)
    {
        foreach (LinuxChild c in p.Children)
        {
            if (c.WaitStatus == null)
            {
                return true;
            }
        }

        return false;
    }
}
