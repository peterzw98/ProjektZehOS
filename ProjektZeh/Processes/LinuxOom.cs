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

    // Das zuletzt gewählte Opfer oder ein Prozess, der von selbst endet, bis sein Speicher frei ist; für Aufrufe anderer Prozesse (WaitForOomVictim). Ein Lauf zur Zeit.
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

    // Ein Anforderer hat eine ganze Frist auf diesen endenden Prozess gewartet: Niemand wartet noch einmal auf ihn, und er sperrt die Auswahl nicht mehr (#974).
    private volatile bool _oomWaitExpired;

    /// <summary>
    /// Vor einem Aufruf, ohne Sperre: wartet höchstens die Frist, bis das Opfer seinen Speicher abgegeben hat. Bis dahin bekäme ein Aufruf, der
    /// in eine neue Seite schreibt, -EFAULT; warten kann er dort nicht mehr, denn er hält Sperren, die das Opfer zum Enden braucht.
    /// <paramref name="number"/>: Aufrufe, die selbst Speicher freigeben, warten nicht.
    /// </summary>
    public void WaitForOomVictim(long number = -1)
    {
        LinuxUserProcess? victim = Volatile.Read(ref dyingVictim);
        if (victim == null || EndsWithMemory
            || number is LinuxSyscalls.Munmap or LinuxSyscalls.Madvise or LinuxSyscalls.Exit or LinuxSyscalls.ExitGroup)
        {
            return;
        }

        int i = 0;
        while (i < OomSlices && !victim._memoryReleased && !victim._oomWaitExpired && !IsAborted)
        {
            SleepNanos(OomSliceNanos);
            i++;
        }

        if (victim._memoryReleased || victim._oomWaitExpired || i == OomSlices)
        {
            // Auch nach Ablauf der Frist: Ein Opfer, das nicht endet, darf nicht jeden weiteren Aufruf aufhalten.
            victim._oomWaitExpired = true;
            _ = Interlocked.CompareExchange(ref dyingVictim, null, victim);
        }
    }

    // Bis dahin macht kein Aufruf mehr Platz: im ersten Prozess für den ganzen Lauf (es half eine Sammlung oder ein Opfer), sonst nur für
    // diesen (niemand kam in Frage, ein anderer Prozess findet vielleicht ein Opfer). Nahe der Grenze sammelte sonst fast jeder Aufruf.
    private long _callPauseUntilNanos;
    private const long RunPauseNanos = 250_000_000;
    private const long OwnPauseNanos = 1_000_000_000;

    /// <summary>
    /// #974: Nur im ersten Prozess, für den ganzen Lauf: vorher kein neues Opfer. Gesetzt, wenn ein Opfer seinen Speicher abgegeben hat. Bei kleinen
    /// Prozessen ist er gleich wieder weg, und ohne Pause endete in wenigen Millisekunden einer nach dem anderen.
    /// </summary>
    private long _nextVictimNanos;

    /// <summary>
    /// #974: Unter 1 MiB privater Seiten ist ein Prozess kein Opfer: Sein Ende brächte weniger als den Abstand zur Reserve, unter dem schon jeder
    /// Aufruf Platz macht (CallPages in CosmosLinuxRun). Gelesen wird der Wert des ersten Prozesses; nur Hosttests setzen einen kleineren.
    /// </summary>
    internal long MinVictimFrames { get; set; } = (1L << 20) / (long)Page;

    /// <summary>
    /// Am Anfang eines Aufrufs, ohne Sperre, wenn <paramref name="enough"/> nicht gilt: macht Platz für die Seiten, in die er schreibt, denn mitten
    /// im Aufruf bliebe nur -EFAULT. Nur für Aufrufe, die Benutzerpuffer füllen; höchstens ein Opfer, nie der eigene Prozess.
    /// </summary>
    public void MakeRoomForCall(long number, Func<bool> enough)
    {
        if (!LinuxSyscalls.FillsUserBuffer(number) || EndsWithMemory)
        {
            return;
        }

        LinuxUserProcess root = RunRoot();
        long now = MonotonicNanos;
        if (now < Volatile.Read(ref _callPauseUntilNanos) || now < Volatile.Read(ref root._callPauseUntilNanos))
        {
            return;
        }

        if (ReclaimForThread(enough))
        {
            Volatile.Write(ref root._callPauseUntilNanos, MonotonicNanos + RunPauseNanos);
        }
        else
        {
            Volatile.Write(ref _callPauseUntilNanos, MonotonicNanos + OwnPauseNanos);
        }
    }

    /// <summary>
    /// clone eines Threads und <see cref="MakeRoomForCall"/>, ohne Sperre: macht einmal Platz, wenn <paramref name="enough"/> auch nach einer
    /// Sammlung nicht gilt (bei clone: Kernelstapel über der Reserve), mit höchstens einem Opfer. Vorher meldete clone gleich -EAGAIN, und Ladybirds
    /// erster Prozess bricht daran ab. true: Speicher ist da oder wurde frei, der Aufrufer prüft selbst noch einmal. false: niemand kommt in
    /// Frage, auch nicht der Aufrufer als größter.
    /// </summary>
    public bool ReclaimForThread(Func<bool> enough)
    {
        if (FrameReclaim.Retry(enough, static () => GC.Collect(), static () => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency))
        {
            return true;
        }

        // Mehr als ein Durchgang nur, solange die Pause nach einem Opfer läuft oder gerade Speicher frei wurde.
        for (int i = 0; i < OomSlices; i++)
        {
            long releases = Volatile.Read(ref memoryReleases);
            if (enough())
            {
                return true;
            }

            if (!ReclaimFromRun(releases, out LinuxUserProcess? ending, mayEndSelf: false))
            {
                return false;
            }

            if (ending != null)
            {
                WaitForOomVictim();
                return true;
            }

            SleepNanos(OomSliceNanos);
        }

        return false;
    }

    /// <summary>
    /// Nach einem Seitenfehler ohne freien Frame, ohne Sperre gerufen. true: gleich noch einmal versuchen, denn Speicher wurde oder wird frei
    /// (ein Prozess des Laufs endet schon oder ist jetzt das Opfer), oder die Pause nach dem letzten Opfer läuft noch. false: kein anderer Prozess
    /// kommt in Frage, der Aufrufer endet wie bisher.
    /// </summary>
    /// <param name="seenReleases"><see cref="memoryReleases"/> vor dem erfolglosen Versuch.</param>
    /// <param name="ending">Bei true der Prozess, auf dessen Speicher zu warten ist; null, wenn schon welcher frei wurde oder die Pause läuft.</param>
    /// <param name="mayEndSelf">false, wenn der Aufrufer bei false weiterläuft: Dann ist er auch als größter Prozess kein Opfer.</param>
    /// <param name="mayChoose">false: auf endende Prozesse warten, aber niemanden mehr beenden.</param>
    private bool ReclaimFromRun(long seenReleases, out LinuxUserProcess? ending, bool mayEndSelf = true, bool mayChoose = true)
    {
        ending = null;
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
                    if (p._oomWaitExpired)
                    {
                        continue; // hängt beim Beenden: kein Opfer mehr, aber auch kein Grund, auf ihn zu warten
                    }

                    ending = p;
                    Volatile.Write(ref dyingVictim, p); // auch ein Prozess, der von selbst endet: Aufrufe warten auf seinen Speicher
                    return true;
                }

                long held = p.PrivateFrames;
                if (held > frames && held >= root.MinVictimFrames && !ReferenceEquals(p, root) && !HasLiveChild(p))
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

            if (!mayChoose || victim == null || (!mayEndSelf && ReferenceEquals(victim, this)))
            {
                return false;
            }

            if (MonotonicNanos < Volatile.Read(ref root._nextVictimNanos))
            {
                return true;
            }

            ending = victim;
            victim._oomVictim = true;
            Volatile.Write(ref dyingVictim, victim);
        }

        // Ohne OomGate: SIGKILL nimmt Sperren des Opfers. Andere warten seit _oomVictim befristet auf dessen Speicher, nicht hier auf die Sperre.
        // Erst SIGKILL, dann die langsame serielle Zeile: Bis dahin könnte das Opfer noch Kinder starten.
        bool self = ReferenceEquals(victim, this);
        if (!self)
        {
            _ = SignalProcess(victim, 9);
        }

        OnOomVictim?.Invoke(victim, frames);
        return !self; // den eigenen Prozess beendet sein Seitenfehler wie bisher mit SIGKILL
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
