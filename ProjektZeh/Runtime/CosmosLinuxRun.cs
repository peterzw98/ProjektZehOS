#if ZEHOS_LINUX_RUN
using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // UserMode und UserPageTable gelten als Vorschau.

/// <summary>
/// Ladybird V3 (seit #932 im Standardbau, aus mit <c>-p:ZehOSLinuxRun=false</c>): startet ein statisches Linux-Programm (x86-64, musl) im Ring 3 auf
/// einem eigenen Kernelthread mit eigener <see cref="UserPageTable"/>. Die Brücke leitet <c>syscall</c> an
/// <see cref="LinuxSyscalls.Dispatch"/> (V2) und Seitenfehler an <see cref="LinuxUserProcess.HandlePageFault"/>; jeder andere
/// Fehler im Ring 3 bricht das Programm ab, nie den Kernel. Ein Programm zur Zeit.
/// </summary>
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>Größter ladbarer Teil eines Programms (V28: ohne Debugabschnitte, <see cref="FileService.ReadExecutable"/>).</summary>
    public const int MaxFileSize = 128 << 20;

    /// <summary>Rückgabe von Enter nach einem Abbruch durch den Kernel (Zeitlimit, Ausnahme in der Brücke).</summary>
    private const ulong Killed = ulong.MaxValue - 16;

    /// <summary>Rückgabe von Enter nach Strg+C oder Esc im Terminal (Status <c>signal 2</c> wie SIGINT).</summary>
    private const ulong Interrupted = ulong.MaxValue - 17;

    /// <summary>
    /// So lange wartet <see cref="Run"/> nach dem Zeitlimit noch auf das Programm. Es verlässt den Ring 3 mit dem nächsten
    /// Interrupt dort oder bei der Rückkehr aus dem laufenden Aufruf; Schlafen im Kernel prüft den Abbruch je <see cref="SleepSlice"/>.
    /// </summary>
    private const int LeaveGraceMs = 5000;

    /// <summary>Längster Schlaf am Stück (poll mit Frist): danach prüft der Thread, ob das Programm abgebrochen wird (V3-Review P2).</summary>
    private const int SleepSlice = 50;

    private const ulong PageFault = 14;
    private const int Pid = 1;

    /// <summary>
    /// Umgebung wie <c>experiments/LinuxAbi/run-linux.py</c>, damit die Ausgaben mit <c>expected/</c> vergleichbar sind. V28b: HOME ist die
    /// Prozesswurzel; Ladybird und fontconfig legen Profil und Cache darunter an (<c>$HOME/.local</c>, <c>$HOME/.cache</c>) und warnen sonst.
    /// V37: dazu TMPDIR, XDG_RUNTIME_DIR und XDG_CACHE_HOME (<see cref="LinuxRunEnvironment.Defaults"/>), vor dem Start angelegt.
    /// </summary>
    public static readonly string[] Environment = LinuxRunEnvironment.Defaults;

    /// <summary>
    /// AUD-3: Mischer für <c>/dev/dsp</c> der Läufe; null ohne Audiogerät (open liefert dann -ENODEV). Setzt der Boot nach dem Start des
    /// Audiodienstes (AUD-2), danach nur gelesen.
    /// </summary>
    internal static ProjektZeh.Audio.AudioMixer? Audio { get; set; }

    // L1a: Register statt Ein-Lauf-Sperre busy. Belegt ab dem Start (TryEnter), sichtbar für die Handler ab Publish; MaxRuns 1 = wie bisher.
    private static readonly LinuxRunRegistry<Running> runs = new(LinuxRunLimits.MaxRuns);

    /// <summary>true, wenn irgendein Lauf einen Platz hält.</summary>
    internal static bool AnyRunning => runs.Any;

    // Meldung an der Grenze: im Normalbau der alte Wortlaut, mit mehreren Plätzen die Zahl. Großschreibung wie der alte Wortlaut
    // (nach "run: " klein, im Menü als Satzanfang groß).
    private static string BusyText(string single) =>
        LinuxRunLimits.MaxRuns > 1
            ? (single[0] == 'E' ? "Es" : "es") + " laufen schon " + runs.Count + " Programme; mehr gehen nicht gleichzeitig."
            : single;

    // Der erste veröffentlichte Lauf (für Shellbefehle ohne Programmthread, etwa lbprobe).
    private static Running? FirstRun()
    {
        for (int i = 0; i < runs.Capacity; i++)
        {
            if (runs.Get(i) is { } r)
            {
                return r;
            }
        }

        return null;
    }

    // Review #862, Befunde 3 und 4: Ein Lauf mit Paketbindung (Paketdateien, /save, Home) oder Datenwurzel hält /data über
    // AppStorageGate (LinuxDataHold.Needed), solange er einen Laufplatz belegt; so lehnen disk unmount und die Energieaktionen ab, statt /data
    // unter offenen Dateien auszuhängen. Ein Lauf ohne Hold startet nicht. L1b: eine Lease je Lauf, zugeordnet einem Besitzer, den jeder
    // Start direkt nach runs.TryEnter anlegt (der Running entsteht erst später, beim Menüstart im Startthread) und den der Running
    // danach trägt (DataOwner). FreeRun gibt nur die Lease dieses Besitzers frei: Ein gescheiterter Start räumt nie die Haltung eines
    // anderen Laufs ab (N3, A6), und /data bleibt gehalten, bis der letzte Lauf endet (N3, V5).
    private static readonly LinuxDataHold dataHold = new();

    /// <summary>Ob ein Lauf /data hält (für die Energieaktion im Root-Profil, die nicht über <see cref="AppStorageGate.TryBlock"/> geht).</summary>
    internal static bool DataHeld => dataHold.Held;

    /// <summary>Wie viele Läufe /data halten (Meldungen mit mehreren Läufen).</summary>
    internal static int DataHolders => dataHold.Count;

    /// <summary>false, wenn /data gerade gesperrt ist (Aushängen, Migration). Nur mit belegtem Laufplatz und dem Besitzer dieses Starts rufen.</summary>
    private static bool TryHoldData(object owner) => dataHold.TryTake(owner, () => AppStorageGate.TryBeginWrite("Linux-Programm"));

    // Erst /data freigeben, dann den Platz: Der naechste Lauf darf beim Start nicht an der noch gehaltenen Sperre scheitern.
    // owner ist der Besitzer dieses Starts; hat er keine Lease genommen (Lauf ohne Paket und Datenwurzel) oder ist er null, bleibt
    // dataHold unberührt.
    private static void FreeRun(object? owner)
    {
        if (owner != null)
        {
            dataHold.Release(owner);
        }

        runs.Leave();
    }

    private sealed class Running
    {
        public readonly TerminalDescriptor Terminal;

        /// <summary>Prozesswurzel auf der Datenplatte (Kernelpfad) oder null für ein leeres Dateisystem im Arbeitsspeicher (V8).</summary>
        public string? Root;

        /// <summary>
        /// N3-B2: Prozesswurzel aus dem Paketindex (statt <see cref="Root"/>) und die Bindung an diesen Indexstand. Die Bindung gilt
        /// fuer alle Prozesse des Laufs (Kinder teilen das Dateisystem) und endet mit <see cref="Release"/> des letzten Beteiligten.
        /// </summary>
        public ILinuxFileStore? Store;
        public IDisposable? Lease;

        /// <summary>L1b: Besitzer der /data-Lease dieses Laufs (beim Start angelegt, vor dem Running); <see cref="FreeRun"/> gibt nur sie frei.</summary>
        public required object DataOwner;

        /// <summary>Review #862, Befund 21: eingehängtes Home des Laufs; nach dem Ende ordnet die Hauptschleife dessen neue Einträge dem Konto zu.</summary>
        public HomeGrant? Home;

        /// <summary>Astra-Review #862, Befund 1: /save-Ordner des Kontos, das den Lauf gestartet hat; auf der Hauptschleife berechnet, <see cref="MountSave"/> legt ihn im Thread an.</summary>
        public SavePlan? SavePlan;

        /// <summary>V37: Umgebung des Programms; ihre Standardordner legt <see cref="Execute"/> vor dem Start an.</summary>
        public string[] Envp = [];

        /// <summary>N5-B: Speicher von /save (capability=storage), vom Lauf geoeffnet und am Ende zurueckgeschrieben; sonst null.</summary>
        public SaveFileStore? Save;

        /// <summary>Anfängliches Arbeitsverzeichnis im Prozess (wird angelegt) oder null für "/"; nur die Gastprobe setzt es.</summary>
        public string? StartCwd;

        /// <summary>Programmpfad im Prozess für /proc/self/exe (V12) oder null, wenn das Programm außerhalb der Wurzel liegt.</summary>
        public string? ExePath;

        /// <summary>V26: argv[0] als absoluter Pfad im Prozess; execve darauf startet <see cref="ExePath"/> (siehe <see cref="LinuxUserProcess.StartPath"/>).</summary>
        public string? StartPath;

        /// <summary>Gesetzt bei einem Vordergrundprogramm der Shell; dann meldet der Programmthread das Ende selbst.</summary>
        public LinuxTerminalSession? Session;
        public LinuxUserProcess? Process;
        public SchedulerThread? Thread;
        public ulong Result = UserMode.EnterRefused;
        public bool Started;
        public string? Error;
        public ulong FaultVector, FaultError, FaultAddress, FaultRip;
        public bool Fault;

        /// <summary>V30-P3: Signal des Fehlers (SIGBUS bei einer unlesbaren Dateiseite, sonst nach dem Vektor).</summary>
        public int FaultSignal;

        /// <summary>Gesetzt beim Zeitlimit: Schlafen im Kernel endet, der Aufruf kehrt zurück, die Rückkehr verlässt den Ring 3.</summary>
        public volatile bool Cancelled;

        /// <summary>
        /// Wer zuletzt fertig ist (<see cref="Run"/> oder der Programmthread), gibt den Laufplatz frei. Endet das Programm auch
        /// nach <see cref="LeaveGraceMs"/> nicht, kehrt die Shell zurück, und ein neues run geht erst nach seinem Ende.
        /// </summary>
        public int Owners = 2;

        /// <summary>
        /// V10: die Kernelthreads der Linux-Threads, Platz 0 der Hauptthread. Geschrieben unter der Sperre auf dem Feld, gelesen
        /// ohne Sperre in den Handlern (Referenzen, volatil gelesen); ein Platz wird erst frei, wenn sein Thread den Ring 3 verlassen hat.
        /// </summary>
        public readonly Bridge?[] Threads = new Bridge?[MaxRunThreads];

        /// <summary>
        /// V36: höchster je belegter Platz + 1 (wächst nur, unter der Sperre geschrieben, nach dem Platz). <see cref="CurrentBridge"/> läuft
        /// bei jedem Aufruf und durchsucht nur bis hierhin, damit die größere Tabelle kleine Läufe nicht verlangsamt.
        /// </summary>
        public int ThreadsUsed;

        /// <summary>Kernelthreads des Programms, die noch laufen; der Hauptthread räumt erst auf, wenn er der letzte ist.</summary>
        public int KernelThreads;

        /// <summary>
        /// N4-S2: CPU-Menge des Laufs, festgehalten beim Start des Programmthreads (vor dem ersten Linux-Aufruf, danach nur gelesen).
        /// Kindthreads, fork- und execve-Prozesse erben sie als Affinität; sched_getaffinity, getcpu und /proc melden sie.
        /// </summary>
        public Cosmos.Kernel.System.Threading.CpuSet Cpus = Cosmos.Kernel.System.Threading.CpuSet.Single(0);

        /// <summary>N3-F: Gerät <c>/dev/zehos</c> des Laufs (nur beim Start aus dem Desktop); ohne Hub liefert open -ENODEV.</summary>
        public ZehosDeviceHub? Hub;

        /// <summary>N3-F: true, sobald der Lauf ganz beendet ist; die Frist nach dem Schließen eines Fensters endet dann ohne Signal.</summary>
        public volatile bool Finished;

        public Running(TerminalDescriptor terminal) => Terminal = terminal;
    }

    /// <summary>Ein Linux-Thread im Kernel (V10): sein Kernelthread und, bis zu seinem ersten Aufruf, die Register aus clone.</summary>
    private sealed class Bridge
    {
        public required LinuxThread Linux;

        /// <summary>Prozess des Threads; im vfork-Kind (V15) bis zu execve oder exit das Kind, danach wieder der Elternprozess.</summary>
        public required LinuxUserProcess Process;
        public SchedulerThread? Sched;
        public int Slot;
#if ZEHOS_LINUX_RUN_PROBE

        /// <summary>Probe N5-J F1: Wächtermuster am Boden des Kernelstapels angelegt (<see cref="CosmosKernelStackCanary"/>).</summary>
        public bool StackCanary;

        /// <summary>Probe: Fehlschlag des Anlegens schon gemeldet und gezählt (einmal je Thread, Arm wird bei jedem Aufruf neu versucht).</summary>
        public bool StackCanaryReported;
#endif

        /// <summary>Frame des laufenden Aufrufs (nur auf dem eigenen Kernelstack gültig, nur dort gelesen).</summary>
        public UserFrame* Frame;

        /// <summary>Register des Elternthreads beim clone, mit rax 0 und dem neuen Stack.</summary>
        public UserFrame Start;

        /// <summary>
        /// Gesetzt, bis der Kindthread seinen ersten Aufruf macht. Er betritt den Ring 3 auf dem <c>syscall</c> des Elternthreads
        /// (<see cref="EntryRip"/>) mit genullten Registern; der Aufruf kommt sofort und übernimmt <see cref="Start"/> statt
        /// verteilt zu werden. Der Rückweg aus einem Aufruf stellt jedes Register aus dem Frame her (UserMode.s), so braucht
        /// clone keinen Cosmos-Patch.
        /// </summary>
        public bool Pending;
        public ulong EntryRip;

        /// <summary>
        /// V21 fork: fxsave-Abbild des Elternthreads beim clone; der erste Aufruf (<see cref="Pending"/>) legt es unter den Frame, fxrstor64
        /// lädt es beim Rücksprung. null bei Threads (die beginnen mit frischem FPU-Zustand).
        /// </summary>
        public byte[]? StartFpu;

        /// <summary>V15 vfork: Elternprozess, Elternthread und dessen Register beim clone; gesetzt, solange das Kind auf diesem Thread läuft.</summary>
        public LinuxUserProcess? VforkParent;
        public LinuxThread? VforkThread;
        public UserFrame VforkFrame;

        /// <summary>V15: Das vfork-Kind hat execve oder exit gerufen; nach dem Aufruf läuft der Thread wieder als Elternthread weiter.</summary>
        public bool Resume;

        /// <summary>Ausnahme im Ring 3 auf diesem Thread (V15: ein Kindprozess meldet sie selbst, nicht über <see cref="Running"/>).</summary>
        public bool Fault;
        public ulong FaultVector;
        public int FaultSignal; // V30-P3: wie Running.FaultSignal

        /// <summary>V38: Fehlercode, Adresse (CR2) und RIP der Ausnahme; im Handler nur gespeichert, gemeldet nach dem Verlassen des Ring 3.</summary>
        public ulong FaultError, FaultAddress, FaultRip;

        /// <summary>
        /// V38: Ein Signalhandler des Programms hat die Ausnahme übernommen (etwa der Absturzbericht von Ladybird, der danach mit 128 + Signal
        /// endet). Die Felder oben tragen sie; der nächste Aufruf dieses Threads meldet sie im Threadkontext (<see cref="ReportFault"/>).
        /// </summary>
        public bool FaultReportPending;
    }

    /// <summary>Ergebnis eines Laufs: Status wie bei run-linux.py (<c>exit n</c>, <c>signal n</c>) oder ein Fehlertext.</summary>
    internal readonly record struct Outcome(bool Ran, string Status, string Detail);

    private static string? JoinNotices(string? first, string? second) => first == null ? second : second == null ? first : first + " " + second;

    private static void Serial(string text) => Cosmos.Kernel.System.Diagnostics.Log.WriteString(text + "\n");

    // In Stücken, damit eine lange Ausgabe den Port nicht länger hält, als andere CPUs warten (LinuxRunMirror). Nur in Bauten mit
    // ZEHOS_LINUX_RUN_MIRROR (Prüfbauten, ProjektZeh.csproj); im Standardbau leer, damit Programmausgabe an einer echten COM-Schnittstelle
    // nicht je Zeile die Interrupts sperrt.
    private static void MirrorOut(ReadOnlySpan<byte> data)
    {
#if ZEHOS_LINUX_RUN_MIRROR
        LinuxRunMirror.Write(data, Serial);
#endif
    }

    /// <summary>
    /// V29c: CPU-Zeit des Linux-Threads aus <c>SchedulerThread.TotalRuntime</c> des Kernelthreads, gezählt ab dem Zeitpunkt der Zuordnung
    /// (der Kernelthread gehörte zuvor womöglich einer anderen Aufgabe). Die Laufzeit zählt der Zeitgeber je Tick (OnTick), nicht je Befehl.
    /// </summary>
    private static void BindCpuTime(Bridge b)
    {
        SchedulerThread? sched = Volatile.Read(ref b.Sched);
        if (sched == null)
        {
            return;
        }

        ulong start = sched.TotalRuntime;
        b.Linux.CpuNanosSource = () => (long)(sched.TotalRuntime - start);
    }

    // Der Lauf, zu dem der aufrufende Kernelthread gehört (L1a); ohne Allokation und ohne Sperre, läuft im Handlerweg.
    private static Running? Current()
    {
        for (int i = 0; i < runs.Capacity; i++)
        {
            if (runs.Get(i) is { } run && CurrentBridge(run) != null)
            {
                return run;
            }
        }

        return null;
    }

    /// <summary>Der Linux-Thread des aufrufenden Kernelthreads; ohne Allokation (Handler).</summary>
    private static Bridge? CurrentBridge(Running run)
    {
        SchedulerThread? me = FaultIsolation.CurrentSchedulerThread();
        if (me == null)
        {
            return null;
        }

        Bridge?[] threads = run.Threads;
        int used = Math.Min(Volatile.Read(ref run.ThreadsUsed), threads.Length);
        for (int i = 0; i < used; i++)
        {
            Bridge? b = Volatile.Read(ref threads[i]);
            if (b != null && ReferenceEquals(Volatile.Read(ref b.Sched), me))
            {
                return b;
            }
        }

        return null;
    }

    private static readonly CosmosLinuxHost Host = new();
}
#endif
