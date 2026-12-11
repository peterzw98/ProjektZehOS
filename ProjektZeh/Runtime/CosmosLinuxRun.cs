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
internal static unsafe class CosmosLinuxRun
{
    /// <summary>
    /// V43: Seiten, die Nutzer-Frames dem Kernel lassen (<see cref="UserPageTable.ReservedPages"/>): ein Achtel des Speichers,
    /// mindestens 64 MiB, höchstens 128 MiB. Ohne Reserve nahmen die Frames aller Programme (Ladybird: mehrere Prozesse je bis
    /// <see cref="LinuxRunLimits.ProcessMaxBytes"/>) dem Kernel-Heap die letzte Seite, und der Kernel hielt mit OutOfMemoryException an; mit ihr
    /// scheitert der Seitenfehler oder mmap des Programms.
    /// </summary>
    private const ulong ReserveMinPages = (64UL << 20) / AddressSpaceMap.PageSize;

    /// <summary>Obergrenze der Reserve (<see cref="ReserveMinPages"/>).</summary>
    private const ulong ReserveMaxPages = (128UL << 20) / AddressSpaceMap.PageSize;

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

    private static int busy;

    // Review #862, Befunde 3 und 4: Ein Lauf mit Paketbindung (Paketdateien, /save, Home) oder Datenwurzel hält /data über
    // AppStorageGate (LinuxDataHold.Needed), solange er busy belegt; so lehnen disk unmount und die Energieaktionen ab, statt /data
    // unter offenen Dateien auszuhängen. Ein Lauf ohne Hold startet nicht. Genommen wird der Platz nur von dem, der
    // busy schon belegt hat: Dann gehört er immer dem laufenden Programm, und FreeBusy gibt nie den Platz eines anderen frei.
    private static readonly LinuxDataHold dataHold = new();

    /// <summary>Ob ein Lauf /data hält (für die Energieaktion im Root-Profil, die nicht über <see cref="AppStorageGate.TryBlock"/> geht).</summary>
    internal static bool DataHeld => dataHold.Held;

    /// <summary>false, wenn /data gerade gesperrt ist (Aushängen, Migration). Nur mit belegtem busy rufen.</summary>
    private static bool TryHoldData() => dataHold.TryTake(() => AppStorageGate.TryBeginWrite("Linux-Programm"));

    private static void ReleaseDataHold() => dataHold.Release();

    // Review #862, Befund 21: Home des zuletzt beendeten Laufs, bis die Hauptschleife es abholt. Ein Platz genügt: Es läuft ein
    // Programm zur Zeit, und die Zuordnung, die hier ausfiele, holt der nächste Start desselben Kontos nach (LinuxHome.Prepare); die
    // Rücknahme von Freigaben hängt nicht daran (FileAccessControl.Revoke).
    private static HomeGrant? finishedHome;

    /// <summary>
    /// Auf der Hauptschleife rufen: Nach einem Paketlauf mit Home ordnet der Kernel die Einträge, die das Programm in <c>~/Downloads</c>
    /// und <c>~/.&lt;id&gt;</c> hinterlassen hat, dem Konto zu (<see cref="LinuxHome.Adopt"/>); sonst zeigt der Dateimanager sie nicht.
    /// Nicht im Thread des Laufs: Login und Logout laufen nur auf der Hauptschleife (die Rechteverwaltung schützt <c>StorageLock</c>).
    /// </summary>
    public static void PollFinishedHome()
    {
        LinuxHome.PollRevocations?.Invoke(); // Rücknahmen laufen schon während des Programms und ohne Rücksicht auf die Sitzung
        if (Volatile.Read(ref finishedHome) == null)
        {
            return; // der Normalfall, ohne Tausch
        }

        HomeGrant? home = Interlocked.Exchange(ref finishedHome, null);
        if (home == null || LinuxHome.Adopt is not { } adopt)
        {
            return;
        }

        string[] names = new string[home.Folders.Length];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = home.Folders[i].Name;
        }

        adopt(home.Account, names);
    }

    // Erst /data freigeben, dann busy: Der naechste Lauf darf beim Start nicht an der noch gehaltenen Sperre scheitern.
    private static void FreeBusy()
    {
        ReleaseDataHold();
        Volatile.Write(ref busy, 0);
    }
    private static bool initialized;
    private static ulong hhdm;

    // Das laufende Programm; die Handler finden es über den Thread, auf dem sie laufen.
    private static Running? current;

    /// <summary>
    /// V36: Kernelthreads aller Prozesse eines Laufs zusammen (Linux-Threads, fork-, vfork- und spawn-Kinder). Vorher galt hier die
    /// Grenze eines Prozesses (<see cref="LinuxUserProcess.MaxThreads"/>, 64); Ladybird headless braucht über alle Prozesse mehr
    /// (Host-strace V31: Hub 16, Compositor 11, RequestServer 6+4, SystemProbe 1, je WebContent 19-21), und der 65. scheiterte mit
    /// <c>-EAGAIN</c> in <c>pthread_create</c>. Je Platz läuft ein Kernelthread mit eigenem Kernelstack.
    /// #945: Jeder Platz belegt auch einen Eintrag im Cosmos-Threadregister. Ladybird füllte mit sechs Tabs (241 Laufthreads, etwa 35
    /// je Tab) das Register von 256 Einträgen; seit Pin <c>smp.22</c> hat es 512, und ein Lauf lässt dem Kernel eine Reserve
    /// (<see cref="LinuxRunLimits"/>).
    /// </summary>
    public const int MaxRunThreads = LinuxRunLimits.MaxRunThreads;

    // Bricht den Bau ab ((byte)256 ist keine Konstante), wenn LinuxRunLimits ein anderes Register annimmt als die gepinnte Cosmos-Version.
    private const byte ThreadRegisterMatchesCosmos =
        (byte)(LinuxRunLimits.ThreadRegisterSize == SchedulerThread.MaxThreadCount ? 0 : 256);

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
        /// Wer zuletzt fertig ist (<see cref="Run"/> oder der Programmthread), gibt <see cref="busy"/> frei. Endet das Programm auch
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

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "VirtualToPhysical")]
    private static extern ulong ToPhysical([UnsafeAccessorType("Cosmos.Kernel.Core.Memory.PageAllocator, Cosmos.Kernel.Core")] object? owner, ulong address);

    /// <summary>
    /// Shell: <c>run [NAME=WERT...] &lt;datei&gt; [argumente...]</c>; die Zuweisungen ergänzen oder ersetzen <see cref="Environment"/> (V37). argv[0] ist der Pfad wie angegeben. Mit <paramref name="shell"/> läuft das
    /// Programm neben der Ereignisschleife (V3 stdin): Der Befehl kehrt sofort zurück, die Shell holt die Ausgabe in
    /// <see cref="ShellService.Poll"/>, Enter-Zeilen gehen an fd 0, Strg+C oder Esc bricht ab; ohne Zeitlimit.
    /// Dateien (V8): Das aktuelle Verzeichnis der Shell ist die Prozesswurzel "/" und das Arbeitsverzeichnis des Programms
    /// (etwa <c>cd /data/s1</c>, dann <c>run files</c>); in "/" oder direkt auf einem Laufwerk bekommt es ein leeres Dateisystem im Arbeitsspeicher.
    /// Eine Wurzel auf der Platte braucht Schreib- und Verwaltungsrecht des angemeldeten Nutzers (<see cref="FileService.AuthorizeProcessRoot"/>).
    /// </summary>
    public static ResultErr RunFile(FileService files, string[] words, ITextOutput output, ShellService? shell,
        ProjektZeh.Packages.PackageService2? packages = null)
    {
        if (words.Length == 0)
        {
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: run [--pkg] [NAME=WERT...] <datei> [argumente...]");
        }

        if (words[0] == "--pkg")
        {
            return RunPackage(packages, words[1..], output, shell, files.Session);
        }

        // V37: führende NAME=WERT-Wörter setzen die Umgebung wie env; der Rest ist der Programmaufruf.
        if (!LinuxRunEnvironment.Split(words, out string[] envp, out string[] arguments, out string envError))
        {
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "run: " + envError);
        }

        ResultObject<byte[]> file = files.ReadExecutable(arguments[0], MaxFileSize);
        if (!file.IsOK())
        {
            return file.Status;
        }

        string? root = RootFor(files.CurrentDirectory);
        if (root != null)
        {
            // Review V8 (P1): Das Programm schreibt im ganzen Unterbaum ohne eigene Rechteprüfung; cd prüft nur Lesen.
            ResultErr allowed = files.AuthorizeProcessRoot(root);
            if (!allowed.IsOK())
            {
                return ResultErr.CreateFailure(allowed.Code, "run: " + allowed.Message);
            }
        }

        // V12: Ladybird sucht seine ICU-Daten relativ zu /proc/self/exe. ReadBytes hat denselben Pfad eben gelesen.
        string? exe = LinuxPath.InsideRoot(System.IO.Path.GetFullPath(arguments[0], files.CurrentDirectory), root);
        if (shell != null)
        {
            return StartForeground(file.Value!, arguments, envp, shell, root, exe);
        }

        // Spiegel ins serielle Protokoll für scripts/test-linux-abi.py (V5): rohe Bytes als Hex, Status wie run-linux.py.
        Serial("LINUXRUN BEGIN " + arguments[0]);
        Outcome outcome = Run(file.Value!, arguments, envp, output, 120, MirrorOut, root,
            exePath: exe);
        Serial("LINUXRUN END " + (outcome.Ran ? outcome.Status : "notrun " + outcome.Detail));
        if (!outcome.Ran)
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "run: " + outcome.Detail);
        }

        output.WriteLine("[" + outcome.Status + (outcome.Detail.Length > 0 ? ", " + outcome.Detail : string.Empty) + "]");
        return ResultErr.CreateSuccess();
    }

    /// <summary>
    /// N3-B2: <c>run --pkg [NAME=WERT...] /usr/bin/x [argumente...]</c> startet eine Paketdatei v2 in einer Wurzel aus dem gebundenen
    /// Paketindex (schreibgeschuetzt) und einem Speicher im Arbeitsspeicher (<c>/tmp</c>, <c>/.cache</c>). Der Pfad gilt im
    /// Paketbestand, nicht im Verzeichnis der Shell. Die Datei wird beim Lesen gegen das Manifest geprueft; ein Upgrade waehrend des
    /// Laufs gilt erst fuer den naechsten Start.
    /// </summary>
    /// <param name="caller">Sitzung, die den Befehl ausführt (Astra-Review #862, Befund 1): ein Terminal kann als anderes Konto angemeldet sein als der Desktop. Home, /save und Zuordnung gelten für sie.</param>
    private static ResultErr RunPackage(ProjektZeh.Packages.PackageService2? packages, string[] words, ITextOutput output, ShellService? shell, UserSession? caller)
    {
        if (packages == null)
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "run --pkg: kein Paketdienst v2");
        }

        if (!LinuxRunEnvironment.Split(words, out string[] envp, out string[] arguments, out string envError))
        {
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "run --pkg: " + envError);
        }

        if (arguments[0].Length == 0)
        {
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "run --pkg: Programmpfad fehlt");
        }

        // Pfade gelten im Paketbestand; ".." kuerzt Normalize innerhalb der Wurzel, der Index nimmt danach nur kanonische Pfade.
        string path = LinuxPath.Normalize(arguments[0][0] == '/' ? arguments[0] : "/" + arguments[0]);

        // N3-B3: Versionen, die ein frueherer Lauf nach einem Upgrade zuletzt freigegeben hat, entfernen (das Laufende selbst greift
        // nicht auf die Platte zu). Ein Fehler laesst sie liegen und haelt den Start nicht auf. Mit Shell macht das der Thread des Laufs
        // (Review 862 Punkt 23, wie beim Menuestart), ohne Shell (Gastprobe) hier.
        if (shell == null)
        {
            TryCollectUnused(packages);
        }

        ResultObject<ProjektZeh.Packages.PackageIndexLease> bound = packages.Bind();
        if (!bound.IsOK())
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "run --pkg: " + bound.Status.Message);
        }

        ProjektZeh.Packages.PackageIndexLease? lease = bound.Value!;
        try
        {
            var resolved = lease.Index.Resolve(path);
            if (!resolved.IsOK())
            {
                return ResultErr.CreateFailure(resolved.Status.Code, "run --pkg: " + resolved.Status.Message);
            }

            if (resolved.Value!.Kind != ProjektZeh.Packages.PackageIndexKind.File || !resolved.Value.Executable)
            {
                return ResultErr.CreateFailure(ResultCode.Failure, "run --pkg: " + resolved.Value.Path + " ist keine ausfuehrbare Paketdatei");
            }

            string exe = "/" + resolved.Value.Path;
            string[] argv = [path, .. arguments[1..]];
            if (shell != null)
            {
                // Review 862 Punkt 16: Lesen und Hashen (bis 128 MiB) und Laden macht der Thread des Laufs, nicht die Shell auf der
                // Ereignisschleife; Fehler dort erscheinen als Statuszeile der Sitzung.
                HomeGrant? shellHome = PrepareHome(lease, exe, caller, out string? shellNotice);
                ResultErr started = StartPackageForeground(lease, resolved.Value.Path, argv, envp, shellHome, PrepareSave(lease, exe, caller), shell, packages,
                    JoinNotices(MemoryNotice(lease, exe), shellNotice));
                if (started.IsOK())
                {
                    lease = null; // gehoert jetzt dem Lauf
                }

                return started;
            }

            var packageRoot = new PackageRootStore(lease.Index, new MemoryFileStore());
            ResultObject<byte[]> elf = ReadPackageFile(packageRoot, resolved.Value.Path);
            if (!elf.IsOK())
            {
                return elf.Status;
            }

            HomeGrant? home = PrepareHome(lease, exe, caller, out string? notice);
            if (JoinNotices(MemoryNotice(lease, exe), notice) is string shown)
            {
                output.WriteLine(shown);
            }

            ILinuxFileStore store = MountHome(packageRoot, home, ref envp);
            if (ReferenceEquals(store, packageRoot))
            {
                home = null; // nichts eingehängt, also nichts nachzutragen (Run hält /data ohnehin wegen der Paketbindung)
            }

            Serial("LINUXRUN BEGIN " + path);
            Outcome outcome = Run(elf.Value!, argv, envp, output, 120, MirrorOut,
                exePath: exe, store: store, lease: lease, home: home, save: PrepareSave(lease, exe, caller));
            lease = null;
            Serial("LINUXRUN END " + (outcome.Ran ? outcome.Status : "notrun " + outcome.Detail));
            if (!outcome.Ran)
            {
                return ResultErr.CreateFailure(ResultCode.Failure, "run --pkg: " + outcome.Detail);
            }

            output.WriteLine("[" + outcome.Status + (outcome.Detail.Length > 0 ? ", " + outcome.Detail : string.Empty) + "]");
            return ResultErr.CreateSuccess();
        }
        finally
        {
            lease?.Dispose();

            // Nach einem Lauf ohne Shell (Gastprobe) ist die Bindung hier schon frei; was sie zuletzt hielt, gleich entfernen.
            TryCollectUnused(packages);
        }
    }

    /// <summary>Liest eine Paketdatei ueber die Prozesswurzel (geprueft gegen das Manifest), hoechstens <see cref="MaxFileSize"/>.</summary>
    private static ResultObject<byte[]> ReadPackageFile(PackageRootStore store, string path)
    {
        long opened = store.OpenFile(path, false, out ILinuxStoreFile? file);
        if (opened < 0)
        {
            return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, "run --pkg: " + path + " nicht lesbar (errno " + (-opened) + ")");
        }

        try
        {
            long length = file!.Length();
            if (length > MaxFileSize)
            {
                return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, "run --pkg: " + path + " ist zu gross");
            }

            var bytes = new byte[length];
            for (long at = 0; at < length;)
            {
                long read = file.ReadAt(at, bytes.AsSpan((int)at));
                if (read <= 0)
                {
                    return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, "run --pkg: " + path + " nicht lesbar");
                }

                at += read;
            }

            return ResultObjectFactory.CreateSuccess(bytes);
        }
        finally
        {
            file!.Close();
        }
    }

    /// <summary>
    /// Prozesswurzel für <c>run</c> aus dem Verzeichnis der Shell; null (Arbeitsspeicher) für "/" und für einen Einhängepunkt selbst.
    /// "/" nimmt <see cref="DirectoryFileStore"/> nicht an, und ein ganzes Laufwerk (etwa <c>/data</c>) gäbe dem Programm die
    /// Systemdateien darauf (Konten, Pakete); erst ein Unterordner wie <c>/data/s1</c> wird Wurzel.
    /// </summary>
    private static string? RootFor(string directory)
    {
        string root = directory.TrimEnd('/');
        if (root.Length == 0)
        {
            return null;
        }

        bool mountPoint = StorageLock.Run(() =>
        {
            foreach (Cosmos.Kernel.System.FileSystem.VfsMount mount in Cosmos.Kernel.System.FileSystem.VfsManager.Mounts)
            {
                if (string.Equals(mount.MountPoint.TrimEnd('/'), root, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        });
        return mountPoint ? null : root;
    }

    /// <summary>
    /// Startet das Programm als Vordergrundprogramm der Shell und kehrt sofort zurück. Das Ende meldet der Programmthread selbst
    /// (Statuszeile in der Sitzung, LINUXRUN END im seriellen Protokoll).
    /// </summary>
    /// <summary>V26: argv[0] als Pfad im Prozess (relativ zum Start-Arbeitsverzeichnis); null ohne Programmpfad in der Wurzel.</summary>
    private static string? StartPathOf(string[] argv, string? cwd, string? exePath)
    {
        if (exePath == null || argv.Length == 0 || argv[0].Length == 0)
        {
            return null;
        }

        return LinuxPath.Normalize(argv[0][0] == '/' ? argv[0] : (cwd ?? "/") + "/" + argv[0]);
    }

    private static ResultErr StartForeground(byte[] elf, string[] arguments, string[] envp, ShellService shell, string? root, string? exePath,
        ILinuxFileStore? store = null, IDisposable? lease = null, HomeGrant? home = null)
    {
        // Abweisungen auch seriell melden: Die Shellmeldung steht nur am Bildschirm, Gastproben brauchen einen Beleg, dass der Start
        // ankam und abgewiesen wurde (sonst sieht eine verlorene Eingabe genauso aus wie eine Abweisung).
        if (shell.HasForeground)
        {
            Serial("LINUXRUN REFUSED session");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: in dieser Sitzung läuft schon ein Programm");
        }

        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            Serial("LINUXRUN REFUSED busy");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: es läuft schon ein Programm");
        }

        Running? run = null;
        bool started = false;
        try
        {
            if (LinuxDataHold.Needed(root != null, lease != null) && !TryHoldData())
            {
                return ResultErr.CreateFailure(ResultCode.Failure, "run: /data wird gerade ausgehaengt oder gesperrt; spaeter erneut starten.");
            }

            // Auch der Shell-Weg (run, Ladybird-Demo) braucht die Reserve, nicht nur Run().
            ReserveKernelPages();
            if (!Prepare(elf, arguments, envp, root, store, out UserImage? image, out string why))
            {
                return ResultErr.CreateFailure(ResultCode.Failure, "run: " + why);
            }

            var session = new LinuxTerminalSession(Thread.Sleep);
            string name = arguments[0];
            run = new Running(new TerminalDescriptor(session) { Mirror = MirrorOut })
            {
                Session = session,
                Root = root,
                Store = store,
                Lease = lease,
                Home = home,
                Envp = envp,
                ExePath = exePath,
                StartPath = StartPathOf(arguments, null, exePath),

                // Nur der Programmthread gibt busy frei; die Shell wartet nicht auf ihn.
                Owners = 1,
            };
            Running target = run;
            session.OnInterrupt = () => Abort(target, Interrupted);
            session.SizeSource = () => shell.WindowSize;
            ResultErr attached = shell.AttachForeground(session);
            if (!attached.IsOK())
            {
                return attached;
            }

            Serial("LINUXRUN BEGIN " + name);
            var thread = new Thread(() => Body(target, image!, elf));
            thread.Start();
            started = true;
            return ResultErr.CreateSuccess();
        }
        finally
        {
            // Ohne Programmthread gibt es niemanden, der busy später freigibt.
            if (!started)
            {
                FreeBusy();
            }
        }
    }

    /// <summary>
    /// Review 862 Punkt 16: wie <see cref="StartForeground"/> für ein Paketprogramm, aber ohne das Programm zu lesen. Auf dem Aufrufer
    /// (Shell) laufen nur die Abweisungen und das Anhängen der Sitzung; <see cref="LoadPackageAndRun"/> liest die Paketdatei
    /// (Manifestprüfung), hängt das Home ein, lädt und führt aus. Gelingt der Start, gehören <paramref name="lease"/> und der Platz in
    /// <c>busy</c> dem Thread; ein Fehler beim Laden meldet er als Statuszeile der Sitzung (<c>run --pkg: …</c>) und im seriellen Protokoll.
    /// </summary>
    private static ResultErr StartPackageForeground(ProjektZeh.Packages.PackageIndexLease lease, string path, string[] argv, string[] envp,
        HomeGrant? home, SavePlan? save, ShellService shell, ProjektZeh.Packages.PackageService2 packages, string? homeNotice)
    {
        if (shell.HasForeground)
        {
            Serial("LINUXRUN REFUSED session");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: in dieser Sitzung läuft schon ein Programm");
        }

        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            Serial("LINUXRUN REFUSED busy");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: es läuft schon ein Programm");
        }

        bool started = false;
        try
        {
            // Die Bindung gehört dem Aufrufer, solange der Start scheitert (RunPackage gibt sie dann frei).
            if (!TryHoldData())
            {
                return ResultErr.CreateFailure(ResultCode.Failure, "run: /data wird gerade ausgehaengt oder gesperrt; spaeter erneut starten.");
            }

            string exe = "/" + path;
            var session = new LinuxTerminalSession(Thread.Sleep);
            var run = new Running(new TerminalDescriptor(session) { Mirror = MirrorOut })
            {
                Session = session,
                Lease = lease,
                SavePlan = save,
                ExePath = exe,
                StartPath = StartPathOf(argv, null, exe),
                Owners = 1,
            };
            session.OnInterrupt = () => Abort(run, Interrupted);
            session.SizeSource = () => shell.WindowSize;
            ResultErr attached = shell.AttachForeground(session);
            if (!attached.IsOK())
            {
                return attached;
            }

            if (homeNotice != null)
            {
                session.WriteLine(homeNotice); // vor der Ausgabe des Programms; die Shell holt sie mit der Sitzung ab
            }

            Serial("LINUXRUN BEGIN " + argv[0]);
            new Thread(() => LoadPackageAndRun(run, lease, path, argv, envp, home, packages)).Start();
            started = true;
            return ResultErr.CreateSuccess();
        }
        finally
        {
            if (!started)
            {
                FreeBusy();
            }
        }
    }

    /// <summary>Thread von <see cref="StartPackageForeground"/>: Lesen, Home, Laden, Lauf. Besitzt Bindung und <c>busy</c> bis zum Start von <see cref="Body"/>.</summary>
    private static void LoadPackageAndRun(Running run, ProjektZeh.Packages.PackageIndexLease lease, string path, string[] argv, string[] envp, HomeGrant? home,
        ProjektZeh.Packages.PackageService2 packages)
    {
        bool running = false;
        string failure = "run --pkg: nicht gestartet";
        try
        {
            // Review 862 Punkt 23: alte Versionen hier entfernen, nicht auf der Shell. Die eigene Bindung haelt den aktuellen Stand.
            TryCollectUnused(packages);
            var packageRoot = new PackageRootStore(lease.Index, new MemoryFileStore());
            ResultObject<byte[]> elf = ReadPackageFile(packageRoot, path);
            if (!elf.IsOK())
            {
                failure = elf.Status.Message;
                return;
            }

            // Strg+C waehrend Lesen und Laden setzt nur Cancelled; ohne Pruefung liefe das Programm trotzdem an.
            if (run.Cancelled)
            {
                failure = "run: abgebrochen";
                return;
            }

            ILinuxFileStore store = MountHome(packageRoot, home, ref envp);
            if (home != null && ReferenceEquals(store, packageRoot))
            {
                home = null; // Home fiel beim Einhängen weg; /data bleibt gehalten, die Paketdateien liegen dort
            }

            run.Store = store;
            run.Home = home; // Befund 21: nach dem Ende ordnet die Hauptschleife die neuen Einträge dem Konto zu
            run.Envp = envp;
            ReserveKernelPages();
            if (!Prepare(elf.Value!, argv, envp, null, store, out UserImage? image, out string why))
            {
                failure = "run: " + why;
                return;
            }

            if (run.Cancelled)
            {
                failure = "run: abgebrochen";
                return;
            }

            running = true;
            Body(run, image!, elf.Value!);
        }
        catch (Exception exception)
        {
            if (running)
            {
                throw;
            }

            failure = "run --pkg: " + exception.GetType().Name + ": " + exception.Message;
        }
        finally
        {
            if (!running)
            {
                // Reihenfolge wie Body: Release (busy) zuletzt, und auch wenn Dispose wirft.
                Serial("LINUXRUN FAILED " + failure);
                try
                {
                    run.Session!.Finish(failure);
                }
                finally
                {
                    try
                    {
                        lease.Dispose();
                    }
                    finally
                    {
                        FreeBusy();
                    }
                }
            }
        }
    }

    /// <summary>N3-F: Frist nach dem Schließen eines Fensters durch den Benutzer, bis SIGTERM an alle Prozesse des Laufs (Vertrag im N5-Plan).</summary>
    internal const int WindowCloseGraceMs = 5000;

    /// <summary>N3-F: weitere Frist nach SIGTERM bis SIGKILL.</summary>
    internal const int WindowKillGraceMs = 2000;

    private const int SigTerm = 15, SigKill = 9;

    /// <summary>
    /// N3-F: startet die native App eines Pakets v2 aus dem Startmenü (<c>entry</c> des aktiven, geprüften Bestands) mit demselben Weg wie
    /// <c>run --pkg</c>, aber ohne Terminal: Ausgaben gehen ins serielle Protokoll, Fenster über <paramref name="windows"/> (<c>/dev/zehos</c>).
    /// Auf dem Desktopthread laufen nur die kurzen Prüfungen (belegt, Index, Starteintrag); Aufräumen alter Versionen, Lesen und Laden des ELF
    /// (bei Ladybird viele MiB) macht der Thread des Laufs, damit der Desktop nicht steht. Liefert null oder eine Fehlermeldung für die Statuszeile des Menüs; Fehler
    /// beim Laden meldet der Lauf nur seriell (<c>LINUXRUN FAILED</c>). Es läuft höchstens ein Programm zugleich (wie <c>run</c>).
    /// </summary>
    public static string? StartFromMenu(ProjektZeh.Packages.PackageService2 packages, string packageId, IZehosWindowHost windows, UserSession caller)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            Serial("LINUXRUN REFUSED busy");
            return "Es laeuft schon ein Programm; zuerst beenden.";
        }

        ProjektZeh.Packages.PackageIndexLease? lease = null;
        bool started = false;
        try
        {
            ResultObject<ProjektZeh.Packages.PackageIndexLease> bound = packages.Bind();
            if (!bound.IsOK())
            {
                return bound.Status.Message;
            }

            lease = bound.Value!;
            string? entry = EntryOf(lease.Index, packageId);
            if (entry == null)
            {
                return "Paket " + packageId + " hat keinen Starteintrag.";
            }

            var resolved = lease.Index.Resolve(entry);
            if (!resolved.IsOK() || resolved.Value!.Kind != ProjektZeh.Packages.PackageIndexKind.File || !resolved.Value.Executable)
            {
                return "Starteintrag " + entry + " ist keine ausfuehrbare Paketdatei.";
            }

            string path = resolved.Value.Path;
            ProjektZeh.Packages.PackageIndexLease owned = lease;

            // Hier auf der Hauptschleife, damit zwischen Prüfung und Einhängen (im Startthread) kein disk unmount liegt. Ohne /data
            // fehlen dem Lauf Paketdateien und /save; er startet dann nicht (auch nicht ohne Home).
            if (!TryHoldData())
            {
                Serial("LINUXRUN REFUSED data");
                return "/data wird gerade ausgehaengt oder gesperrt; spaeter erneut starten.";
            }

            HomeGrant? home = PrepareHome(lease, "/" + path, caller, out string? notice); // N7-home: hier auf der Hauptschleife, nicht im Startthread

            // Auch der /save-Pfad des Aufrufers hier auf der Hauptschleife: Konto und Einhängezustand ändern sich nur dort. Im Lambda
            // liefe PrepareSave erst im Thread des Laufs, und eine Ausnahme dort ließe busy und die Bindung belegt.
            SavePlan? save = PrepareSave(owned, "/" + path, caller);
            // Vor dem Start: danach gehört die Lease dem Lauf, und er belegt schon Speicher.
            notice = JoinNotices(MemoryNotice(owned, "/" + path), notice);
            new Thread(() => LoadAndRun(owned, path, windows, home, save, packages)).Start();
            started = true;
            // Das Programm läuft ohne Home trotzdem; ein Text lässt das Menü offen und zeigt ihn in der Statuszeile (Befund 24).
            return notice;
        }
        finally
        {
            if (!started)
            {
                lease?.Dispose();
                FreeBusy();
            }
        }
    }

    /// <summary>Pfad aus <c>entry</c> des Pakets im gebundenen Index; null ohne Paket oder Starteintrag.</summary>
    private static string? EntryOf(ProjektZeh.Packages.PackageIndex2 index, string packageId)
    {
        foreach (ProjektZeh.Packages.ActivePackage2 package in index.Packages)
        {
            if (package.Manifest.Id == packageId)
            {
                // entry steht im Manifest ohne führenden Schrägstrich wie die Dateipfade; der Index löst Pfade ab "/" auf.
                return package.Manifest.Entry is string entry ? "/" + entry.TrimStart('/') : null;
            }
        }

        return null;
    }

    /// <summary>
    /// N3-F: Thread eines Menüstarts. Besitzt <paramref name="lease"/> und den Platz in <c>busy</c>; beides gibt bei einem Fehler vor dem Start
    /// dieser Thread frei, nach dem Start der Lauf selbst (<see cref="Body"/>).
    /// </summary>
    private static void LoadAndRun(ProjektZeh.Packages.PackageIndexLease lease, string path, IZehosWindowHost windows, HomeGrant? home,
        SavePlan? save, ProjektZeh.Packages.PackageService2 packages)
    {
        bool running = false;
        try
        {
            // Review 862 Punkt 23: Alte Versionen nach einem Upgrade (bei Ladybird mehrere hundert MiB) hier entfernen, nicht auf dem
            // Desktopthread. Die eigene Bindung haelt den aktuellen Stand; ein Fehler laesst sie liegen und haelt den Start nicht auf.
            TryCollectUnused(packages);
            var packageRoot = new PackageRootStore(lease.Index, new MemoryFileStore());
            ResultObject<byte[]> elf = ReadPackageFile(packageRoot, path);
            if (!elf.IsOK())
            {
                Serial("LINUXRUN FAILED " + elf.Status.Message);
                return;
            }

            string exe = "/" + path;
            string[] argv = [exe];
            string[] envp = [.. Environment];
            ILinuxFileStore store = MountHome(packageRoot, home, ref envp);
            if (home != null && ReferenceEquals(store, packageRoot))
            {
                home = null; // Home fiel beim Einhängen weg; /data bleibt gehalten, die Paketdateien liegen dort
            }

            ReserveKernelPages();
            if (!Prepare(elf.Value!, argv, envp, null, store, out UserImage? image, out string why))
            {
                Serial("LINUXRUN FAILED " + why);
                return;
            }

            var run = new Running(new TerminalDescriptor(new SerialOutput()) { Mirror = MirrorOut })
            {
                Store = store,
                Lease = lease,
                Home = home,
                SavePlan = save,
                Envp = envp,
                ExePath = exe,
                StartPath = exe,
                Hub = new ZehosDeviceHub(windows),
                Owners = 1,
            };
            Running target = run;
            run.Hub.WindowClosed = device => StartCloseDeadline(target, device);
            Serial("LINUXRUN BEGIN " + argv[0]);
            // Review #862 P2-11: erst nach erfolgreichem Start des Watchdogs gehört die Freigabe Body; scheitert Start, räumt finally auf.
            new Thread(() => StartDeadline(target)).Start();
            running = true;
            Body(target, image!, elf.Value!);
        }
        catch (Exception exception)
        {
            if (running)
            {
                throw;
            }

            Serial("LINUXRUN FAILED " + exception.GetType().Name + ": " + exception.Message);
        }
        finally
        {
            if (!running)
            {
                lease.Dispose();
                FreeBusy();
            }
        }
    }

    /// <summary>Ausgabe eines Laufs ohne Terminal: Zeilen ins serielle Protokoll (die Rohbytes spiegelt Mirror schon).</summary>
    private sealed class SerialOutput : ITextOutput
    {
        public void WriteLine(string text)
        {
        }

        public void Clear()
        {
        }
    }

    /// <summary>
    /// N3-F: Der Benutzer hat ein Fenster geschlossen (Desktopthread). Ein eigener Kernelthread wartet <see cref="WindowCloseGraceMs"/>; ist der
    /// Lauf dann nicht zu Ende und hält noch ein Prozess das Gerät (auch ein Kind, das den fd über fork, dup oder SCM_RIGHTS teilt) oder lebt
    /// der Öffner noch, bekommen alle Prozesse des Laufs SIGTERM und nach <see cref="WindowKillGraceMs"/> SIGKILL. Sonst blieben
    /// Hilfsprozesse (Ladybird-Dienste) ohne Fenster zurück.
    /// </summary>
    private static void StartCloseDeadline(Running run, LinuxZehosDevice device)
    {
        Serial("LINUXRUN WINDOW CLOSED pid=" + device.OwnerPid);
        new Thread(() => CloseDeadline(run, device)).Start();
    }

    private static void CloseDeadline(Running run, LinuxZehosDevice device)
    {
        if (WaitFinished(run, WindowCloseGraceMs) || Volatile.Read(ref run.Process) is not LinuxUserProcess first
            || (!device.Held && !first.IsLiveInRun(device.OwnerPid)))
        {
            return;
        }

        Serial("LINUXRUN WINDOW SIGTERM " + first.SignalWholeRun(SigTerm));
        if (WaitFinished(run, WindowKillGraceMs) || Volatile.Read(ref run.Process) is not LinuxUserProcess still)
        {
            return;
        }

        Serial("LINUXRUN WINDOW SIGKILL " + still.SignalWholeRun(SigKill));
    }

    /// <summary>
    /// Lars-Review #862 P7: Ein Menülauf, der nach <see cref="LinuxStartDeadline.WindowMs"/> noch kein Fenster angelegt hat und nicht zu
    /// Ende ist, wird wie beim Zeitlimit abgebrochen; sonst hielte ein Hänger vor dem ersten Fenster <c>busy</c> bis zum Neustart.
    /// </summary>
    private static void StartDeadline(Running run)
    {
        ZehosDeviceHub hub = run.Hub!;
        if (LinuxStartDeadline.Expired(() => run.Finished, () => hub.WindowCreated, LinuxStartDeadline.WindowMs, SleepSlice, Thread.Sleep))
        {
            Serial("LINUXRUN START DEADLINE no window");
            Abort(run, Killed);
        }
    }

    /// <summary>Wartet in Scheiben bis zum Ende des Laufs; true, wenn er innerhalb von <paramref name="ms"/> endete.</summary>
    private static bool WaitFinished(Running run, int ms)
    {
        for (int waited = 0; waited < ms; waited += SleepSlice)
        {
            if (run.Finished)
            {
                return true;
            }

            Thread.Sleep(SleepSlice);
        }

        return run.Finished;
    }

    /// <summary>Lässt das Programm den Ring 3 verlassen (Zeitlimit oder Strg+C); Schlafen und Lesen im Kernel enden mit der nächsten Scheibe.</summary>
    private static void Abort(Running run, ulong result)
    {
        run.Cancelled = true;
        Interlocked.MemoryBarrier();
        SchedulerThread? target = Volatile.Read(ref run.Thread);
        if (target != null)
        {
            UserMode.RequestLeave(target, result);
        }

        LeaveAll(run, null, result);
    }

    /// <summary>
    /// Alle Kernelthreads des Programms außer <paramref name="except"/> verlassen den Ring 3 (exit_group, Absturz eines Threads,
    /// Abbruch). Wartende in futex kehren zurück, ein Lesen auf fd 0 bekommt Dateiende; ein Thread, der noch nicht im Ring 3
    /// ist, sieht <see cref="Running.Cancelled"/> und betritt ihn nicht.
    /// </summary>
    private static void LeaveAll(Running run, Bridge? except, ulong result)
    {
        run.Cancelled = true;
        Interlocked.MemoryBarrier();
        foreach (Bridge? b in run.Threads)
        {
            SchedulerThread? sched = b == null || b == except ? null : Volatile.Read(ref b.Sched);
            if (sched != null)
            {
                UserMode.RequestLeave(sched, result);
            }
        }

        // Alle Prozesse des Laufs (V15): Kinder enden mit dem ersten Prozess.
        run.Process?.Futexes.Abort();
        for (int i = 0; i < run.Threads.Length; i++)
        {
            Volatile.Read(ref run.Threads[i])?.Process.Futexes.Abort();
        }

        if (Volatile.Read(ref run.KernelThreads) > 1)
        {
            run.Session?.EndInput();
        }
    }

    /// <summary>
    /// V15: Nur die Threads von <paramref name="process"/> verlassen den Ring 3 (exit_group oder Absturz in einem Kindprozess); für den
    /// ersten Prozess des Laufs wie <see cref="LeaveAll"/>.
    /// </summary>
    private static void LeaveProcess(Running run, LinuxUserProcess process, Bridge? except, ulong result)
    {
        if (ReferenceEquals(process, run.Process))
        {
            LeaveAll(run, except, result);
            return;
        }

        foreach (Bridge? b in run.Threads)
        {
            SchedulerThread? sched = b == null || b == except || !ReferenceEquals(b.Process, process) ? null : Volatile.Read(ref b.Sched);
            if (sched != null)
            {
                UserMode.RequestLeave(sched, result);
            }
        }

        process.Futexes.Abort();
    }

    /// <summary>Ende eines Vordergrundprogramms: letzte Zeile, Statuszeile für die Shell, Spiegel ins serielle Protokoll.</summary>
    private static void Report(Running run)
    {
        run.Terminal.Flush();
        Outcome outcome = Describe(run, false);
        Serial("LINUXRUN END " + (outcome.Ran ? outcome.Status : "notrun " + outcome.Detail));
        run.Session!.Finish(outcome.Ran
            ? "[" + outcome.Status + (outcome.Detail.Length > 0 ? ", " + outcome.Detail : string.Empty) + "]"
            : "run: " + outcome.Detail);
    }

    /// <summary>Initialisiert den Ring 3 und lädt das Abbild (Kernelseite, noch ohne Programmthread).</summary>
    /// <param name="store">Prozesswurzel als Speicher (etwa die gebundene Paketwurzel von <c>run --pkg</c>); geht vor <paramref name="root"/>.</param>
    private static bool Prepare(byte[] elf, string[] argv, string[] envp, string? root, ILinuxFileStore? store, out UserImage? image, out string why)
    {
        image = null;
        if (!Initialize(out why))
        {
            return false;
        }

        try
        {
            // AT_RANDOM ist die Stack-Kanarie von musl: nur aus der Hardware, ohne Ersatz (V1-Review P3 (2)).
            byte[] random = new byte[16];
            CosmosSaltSource.Fill(random);
            // N3-E: Mit einem Speicher kommt der Interpreter aus demselben Dateisystem, das der Prozess danach bekommt (bei run --pkg der
            // gebundene Indexstand, Links und Inhaltspruefung inklusive); ohne gab es fuer dynamische Paketprogramme keinen Leser (ENOENT).
            uint hwCap = (uint)X86Base.CpuId(1, 0).Edx;
            ElfLoadOptions options = store != null
                ? LinuxInterpreterFile.LoadOptions(store, random, hwCap)
                : new ElfLoadOptions
                {
                    Random = random,
                    HwCap = hwCap,
                    ReadInterpreter = root == null ? null : (string path, out byte[] content) => ReadFromRoot(root, path, out content),
                };
            image = ElfLoader.Load(elf, argv, envp, options);
            return true;
        }
        catch (ElfLoadException exception)
        {
            why = exception.Message;
        }
        catch (HardwareRandomUnavailableException exception)
        {
            why = "kein Hardwarezufall für AT_RANDOM: " + exception.Message;
        }

        return false;
    }

    /// <summary>
    /// V25: liest den Interpreter des ersten Programms aus der Prozesswurzel (Kernelpfad). Das Dateisystem des Prozesses gibt es zu
    /// diesem Zeitpunkt noch nicht; deshalb direkt über die Datenplatte. Grenze: Verweise der Prozesswurzel (CosmosLinuxDiskLinks) folgt
    /// das nicht; Alpines ld-musl-x86_64.so.1 ist eine gewöhnliche Datei. Spätere execve lesen über das Dateisystem des Prozesses.
    /// </summary>
    private static long ReadFromRoot(string root, string path, out byte[] content)
    {
        content = [];
        const long ENOENT = 2, EACCES = 13, ENOMEM = 12;
        // Je Komponente: ".." aus der Wurzel heraus ist nie erlaubt, auch nicht mitten im Pfad (/lib/../../x) oder hinter "//".
        foreach (string part in path.Split('/'))
        {
            if (part == "..")
            {
                return -EACCES;
            }
        }

        string full = root + path;
        bool tooLarge = false;
        byte[]? bytes = StorageLock.Run(() =>
        {
            if (!File.Exists(full))
            {
                return null;
            }

            if (new FileInfo(full).Length > LinuxUserProcess.MaxExecFileSize)
            {
                tooLarge = true;
                return [];
            }

            return File.ReadAllBytes(full);
        });
        if (bytes == null)
        {
            return -ENOENT;
        }

        if (tooLarge)
        {
            return -ENOMEM; // wie ReadExecutable bei Größe über MaxExecFileSize
        }

        // Eine leere Datei ist kein ELF-Abbild: der Lader meldet ENOEXEC (wie Linux), nicht ENOMEM.
        content = bytes;
        return 0;
    }

    /// <summary>#966: Warnung, wenn der freie Speicher ohne die Kernel-Reserve unter <c>memory-mib</c> des Pakets liegt; Hauptschleife, vor dem Start.</summary>
    private static string? MemoryNotice(ProjektZeh.Packages.PackageIndexLease lease, string exePath)
    {
        ulong free = UserPageTable.FreePages, reserved = KernelReservePages;
        return LinuxMemoryNotice.Low((free > reserved ? free - reserved : 0) * AddressSpaceMap.PageSize >> 20, PackageOf(exePath, lease)?.MemoryMiB);
    }

    private static ulong KernelReservePages => Math.Clamp(UserPageTable.TotalPages / 8, ReserveMinPages, ReserveMaxPages);

    // Kinder erben den Wert (fork, vfork, execve).
    private static ulong ProcessMaxBytes =>
        LinuxRunLimits.ProcessMaxBytes(UserPageTable.TotalPages * AddressSpaceMap.PageSize, KernelReservePages * AddressSpaceMap.PageSize);

    private static string? JoinNotices(string? first, string? second) => first == null ? second : second == null ? first : first + " " + second;

    /// <summary>Setzt die Kernel-Reserve (<see cref="ReserveMinPages"/>) beim ersten Programm; Threadkontext, vor jedem Prozess.</summary>
    private static void ReserveKernelPages()
    {
        if (UserPageTable.ReservedPages != 0)
        {
            return;
        }

        ulong pages = KernelReservePages;
        UserPageTable.ReservedPages = pages;
        Serial("[linux-run] Kernel-Reserve " + (pages * AddressSpaceMap.PageSize >> 20).ToString() + " MiB, frei "
            + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20).ToString() + " von "
            + (UserPageTable.TotalPages * AddressSpaceMap.PageSize >> 20).ToString() + " MiB, Grenze je Prozess " + (ProcessMaxBytes >> 20).ToString() + " MiB");
    }

    /// <summary>Entfernt freigewordene Paketversionen. Ein Fehler oder eine Ausnahme laesst sie liegen und wird nur protokolliert: Der Start (auch im finally) darf daran nicht scheitern. Bekannte Grenze: Die Bereinigung ist nicht unterbrechbar; ein Strg+C waehrend sie laeuft, wird erst danach sichtbar (Pruefung von <c>Cancelled</c> nach dem Lesen).</summary>
    private static void TryCollectUnused(ProjektZeh.Packages.PackageService2 packages)
    {
        try
        {
            ResultErr collected = packages.CollectUnused();
            if (!collected.IsOK()) Serial("LINUXRUN COLLECT " + collected.Message);
        }
        catch (Exception exception)
        {
            Serial("LINUXRUN COLLECT EXCEPTION " + exception.Message);
        }
    }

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

#if ZEHOS_LINUX_KILL_PROBE
    /// <summary>
    /// N6-G Gastprobe (nur Testbau <c>-p:ZehOSLinuxKillProbe=true</c>): <c>lbprobe ps</c> listet die lebenden Prozesse des laufenden Laufs,
    /// <c>lbprobe kill &lt;name&gt;</c> schickt SIGKILL an jeden, dessen Programmdatei so heißt (Ladybird-Dienst). Die Zeilen gehen auch an die
    /// serielle Schnittstelle, die Gastprobe wertet sie dort aus. Läuft im Shellthread; das Signal geht wie kill(2) über den Prozessbaum.
    /// </summary>
    internal static ResultErr Probe(string[] words, ITextOutput output)
    {
        bool kill = words.Length == 2 && words[0] == "kill";
        bool pss = words.Length == 1 && words[0] == "pss";
        if (!kill && !pss && !(words.Length == 1 && words[0] == "ps"))
        {
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: lbprobe ps | lbprobe pss | lbprobe kill <name>");
        }

        if (Volatile.Read(ref current) is not Running run || Volatile.Read(ref run.Process) is not LinuxUserProcess first)
        {
            // N6-H2: freie Frames auch ohne Lauf, als Ausgangswert für den Frame-Verbrauch des nächsten Laufs.
            Serial("LBPROBE NORUN" + FreeFrames());
            return ResultErr.CreateFailure(ResultCode.Failure, "lbprobe: kein Linux-Lauf aktiv");
        }

        var live = new System.Collections.Generic.List<(int Pid, string? Exe)>();
        first.ListLiveInRun(live);
        if (pss)
        {
            return ProbePss(first, live, output);
        }

        if (!kill)
        {
            foreach ((int pid, string? exe) in live)
            {
                string line = "LBPROBE PS pid=" + pid.ToString() + " exe=" + (exe ?? "?");
                Serial(line);
                output.WriteLine(line);
            }

            Serial("LBPROBE PS END n=" + live.Count.ToString());
            output.WriteLine("LBPROBE PS END n=" + live.Count.ToString());
            return ResultErr.CreateSuccess();
        }

        string killed = string.Empty;
        int count = 0;
        foreach ((int pid, string? exe) in live)
        {
            if (exe == null || !(exe == words[1] || exe.EndsWith("/" + words[1], StringComparison.Ordinal)))
            {
                continue;
            }

            long result = first.KillProcess(pid, 9);
            killed += " " + pid.ToString() + "=" + result.ToString();
            count++;
        }

        string done = "LBPROBE KILL " + words[1] + " n=" + count.ToString() + killed;
        Serial(done);
        output.WriteLine(done);
        return count > 0 ? ResultErr.CreateSuccess() : ResultErr.CreateFailure(ResultCode.NotFound, "lbprobe: kein Prozess " + words[1]);
    }

    /// <summary>
    /// N6-H2 Messung: je lebendem Prozess des Laufs Rss und die Pss-Zeilen aus demselben Text wie <c>/proc/&lt;pid&gt;/smaps_rollup</c>
    /// (N6-H1). Ein Leseprogramm bräuchte einen Platz im Prozessbaum des Laufs, weil /proc nur den eigenen Lauf zeigt. Die Werte sind
    /// nacheinander genommene Momentwerte, keine gemeinsame Aufnahme; die Summe bildet der Host.
    /// </summary>
    private static ResultErr ProbePss(LinuxUserProcess first, System.Collections.Generic.List<(int Pid, string? Exe)> live, ITextOutput output)
    {
        int count = 0;
        foreach ((int pid, string? exe) in live)
        {
            LinuxProcSnapshot? snapshot = first.ProcSnapshot(pid, usage: true);
            string? rollup = snapshot == null ? null : LinuxProcFiles.SmapsRollup(snapshot);
            if (rollup == null)
            {
                // Zwischen Liste und Aufnahme beendet: zählt nicht mit, die Zeile macht das sichtbar.
                Serial("LBPROBE PSS pid=" + pid.ToString() + " weg");
                continue;
            }

            var line = new StringBuilder("LBPROBE PSS pid=").Append(pid).Append(" exe=").Append(exe ?? "?");
            foreach (string row in rollup.Split('\n'))
            {
                int colon = row.IndexOf(':');
                if (colon <= 0 || !row.EndsWith(" kB", StringComparison.Ordinal))
                {
                    continue;
                }

                string name = row[..colon];
                if (name == "Rss" || name.StartsWith("Pss", StringComparison.Ordinal))
                {
                    line.Append(' ').Append(name).Append('=').Append(row[(colon + 1)..^3].Trim());
                }
            }

            Serial(line.ToString());
            output.WriteLine(line.ToString());
            count++;
        }

        string end = "LBPROBE PSS END n=" + count.ToString() + FreeFrames();
        Serial(end);
        output.WriteLine(end);
        return ResultErr.CreateSuccess();
    }

    // Freie und gesamte Benutzerframes (wie die Zeile "Kernel-Reserve ... frei"); PSS enthält Seitentabellen und Kernelpuffer nicht.
    private static string FreeFrames() =>
        " frei_mib=" + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20).ToString() + " gesamt_mib="
        + (UserPageTable.TotalPages * AddressSpaceMap.PageSize >> 20).ToString();
#endif

    /// <summary>Lädt und startet das Programm und wartet auf sein Ende, höchstens <paramref name="timeoutSeconds"/> Sekunden.</summary>
    /// <param name="root">Prozesswurzel (Kernelpfad, wird bei Bedarf angelegt) oder null für ein leeres Dateisystem im Arbeitsspeicher.</param>
    /// <param name="cwd">Arbeitsverzeichnis im Prozess (absolut, wird angelegt) oder null für "/".</param>
    public static Outcome Run(byte[] elf, string[] argv, string[] envp, ITextOutput output, int timeoutSeconds, ByteSink? mirror = null,
        string? root = null, string? cwd = null, string? exePath = null, ILinuxFileStore? store = null, IDisposable? lease = null,
        HomeGrant? home = null, SavePlan? save = null)
    {
        // Run übernimmt die Bindung immer, auch wenn schon ein Programm läuft (Review B2, P2): Der Aufrufer hat sie abgegeben.
        if (!LinuxRunGate.TryEnter(ref busy, lease))
        {
            return new Outcome(false, string.Empty, "es läuft schon ein Programm");
        }

        Running? run = null;
        try
        {
            if (LinuxDataHold.Needed(root != null, lease != null) && !TryHoldData())
            {
                return new Outcome(false, string.Empty, "/data wird gerade ausgehaengt oder gesperrt");
            }

            ReserveKernelPages();
            if (!Prepare(elf, argv, envp, root, store, out UserImage? image, out string why))
            {
                return new Outcome(false, string.Empty, why);
            }

            var started = new Running(new TerminalDescriptor(output) { Mirror = mirror }) { Root = root, Store = store, Lease = lease, Home = home, SavePlan = save, Envp = envp, StartCwd = cwd, ExePath = exePath, StartPath = StartPathOf(argv, cwd, exePath) };
            var thread = new Thread(() => Body(started, image!, elf));
            thread.Start();
            run = started;
            bool timedOut = false;
            if (!thread.Join(timeoutSeconds * 1000))
            {
                timedOut = true;
                Abort(run, Killed);

                // Mit Frist (V3-Review P2): hängt das Programm im Kernel an einer Stelle ohne Abbruchprüfung, kehrt wenigstens die
                // Shell zurück. Das Terminal nimmt danach nichts mehr an, der Thread räumt beim Ende selbst auf.
                if (!thread.Join(LeaveGraceMs))
                {
                    run.Terminal.Close();
                    return new Outcome(true, "signal 9", "Zeitlimit; das Programm endet nicht, run bleibt bis zu seinem Ende gesperrt");
                }
            }

            run.Terminal.Flush();
            return Describe(run, timedOut);
        }
        finally
        {
            Release(run);

            // Ohne Lauf (Prepare gescheitert, schon belegt) gibt niemand sonst die Bindung frei.
            if (run == null)
            {
                lease?.Dispose();
            }
        }
    }

    /// <summary>Gibt <see cref="busy"/> frei, wenn der andere Beteiligte schon fertig ist (oder es keinen Programmthread gab).</summary>
    private static void Release(Running? run)
    {
        if (run == null || Interlocked.Decrement(ref run.Owners) == 0)
        {
            // N5-A-Review P3(b): Verbindungen, die keine fd-Tabelle geschlossen hat, schließt das Laufende beim Connector. Eine Zahl über 0 ist
            // ein Leck im Schließweg; die Zeile macht es im Gast sichtbar.
            int leaked = run?.Process?.UnixNames.Net?.CloseAll() ?? 0;
            if (leaked > 0)
            {
                Serial("LINUXRUN NET CLOSEALL " + leaked);
            }

            if (run?.Home is { } finished)
            {
                Volatile.Write(ref finishedHome, finished); // die Hauptschleife ordnet die neuen Einträge zu (PollFinishedHome)
            }

            // Erst nach dem Ende aller Threads und Destroy: kein Prozess des Laufs liest danach noch Paketdateien dieses Stands.
            try
            {
                run?.Save?.CloseAll(); // N5-B: noch offene /save-Dateien zurueckschreiben, Puffer freigeben
            }
            finally
            {
                // Auch wenn das Zurueckschreiben wirft, darf busy nicht stehen bleiben.
                run?.Lease?.Dispose();
                FreeBusy();
            }
        }
    }

    private static Outcome Describe(Running run, bool timedOut)
    {
        if (!run.Started)
        {
            return new Outcome(false, string.Empty, run.Error ?? "nicht gestartet");
        }

        if (run.Process?.TerminatedBySignal is int signal)
        {
            return new Outcome(true, "signal " + signal, "tgkill");
        }

        if (run.Process?.ExitCode is int code)
        {
            return new Outcome(true, "exit " + code, string.Empty);
        }

        if (run.Fault)
        {
            return new Outcome(true, "signal " + run.FaultSignal, "Ausnahme " + run.FaultVector + " Fehlercode 0x" + run.FaultError.ToString("X")
                + " Adresse 0x" + run.FaultAddress.ToString("X") + " RIP 0x" + run.FaultRip.ToString("X")
                + (run.Error != null ? " " + run.Error : string.Empty));
        }

        if (run.Result == Interrupted)
        {
            return new Outcome(true, "signal 2", "abgebrochen (Strg+C)");
        }

        if (timedOut || run.Result == Killed)
        {
            return new Outcome(true, "signal 9", timedOut ? "Zeitlimit" : "abgebrochen: " + run.Error);
        }

        string reason = run.Result == UserMode.InvalidReturn ? "ungültige Register für die Rückkehr in den Ring 3"
            : run.Result == UserMode.EnterRefused ? "Ring 3 abgelehnt" : "Ende ohne exit (0x" + run.Result.ToString("X") + ")";
        return new Outcome(true, "signal 11", reason);
    }

    /// <summary>Signal, das Linux für die Ausnahme schickte (Status wie bei run-linux.py); Tabelle seit V24 in <see cref="LinuxFault"/>.</summary>
    private static int SignalOf(ulong vector) => LinuxFault.SignalOf(vector);

    private static void Body(Running run, UserImage image, byte[] elf)
    {
        try
        {
            Execute(run, image, elf);
        }
        finally
        {
            if (run.Session != null)
            {
                try
                {
                    Report(run);
                }
                catch (Exception exception)
                {
                    // Ohne Statuszeile bliebe das Terminal beim Programm; dann wenigstens den Fehler melden.
                    run.Session.Finish("run: " + exception.GetType().Name + ": " + exception.Message);
                }
            }

            if (run.Session == null && run.Hub != null)
            {
                // N3-F: Start aus dem Desktop ohne Terminalsitzung; das Ende steht nur im seriellen Protokoll.
                Outcome outcome = Describe(run, false);
                Serial("LINUXRUN END " + (outcome.Ran ? outcome.Status : "notrun " + outcome.Detail));
            }

            run.Finished = true;

            // Zuletzt: danach darf ein neues run beginnen.
            Release(run);
        }
    }

    /// <summary>Freigegebenes Home eines Paketlaufs (<see cref="PrepareHome"/>): Konto und die einzuhängenden Ordner.</summary>
    internal sealed class HomeGrant
    {
        public required LinuxHomeAccount Account { get; init; }

        public required LinuxHomeFolder[] Folders { get; init; }
    }

    /// <summary>
    /// N7-home: Home für den Start von <paramref name="exePath"/>, wenn dessen Paket <c>capability=files</c> trägt und der Kernel ein Konto
    /// der Sitzung <paramref name="caller"/> freigibt (<see cref="LinuxHome.Prepare"/>: angemeldet, /data eingebunden, Ordner angelegt und wie eine Prozesswurzel geprüft).
    /// Auf der Hauptschleife vor dem Start aufrufen. Ohne Freigabe null und, nur bei Paketen mit der Fähigkeit, eine Zeile mit dem Grund
    /// (seriell) und <paramref name="notice"/> für den Benutzer (Review #862, Befund 24); sonst ist <paramref name="notice"/> null.
    /// Ein Fehler erst beim Einhängen (<see cref="MountHome"/>, im Thread des Laufs) bleibt bei der seriellen Zeile.
    /// </summary>
    private static HomeGrant? PrepareHome(ProjektZeh.Packages.PackageIndexLease lease, string exePath, UserSession? caller, out string? notice)
    {
        notice = null;
        ProjektZeh.Packages.PackageManifest2? manifest = PackageOf(exePath, lease);
        if (manifest == null || !manifest.AllowsFiles)
        {
            return null;
        }

        LinuxHomeFolder[] folders = LinuxHome.Folders(manifest.Id);
        if (LinuxHome.Prepare is not { } prepare)
        {
            Serial("LINUXRUN HOME off: kein Kontodienst");
            notice = LinuxHome.RefusedNotice("kein Kontodienst");
            return null;
        }

        string[] names = new string[folders.Length];
        for (int i = 0; i < folders.Length; i++)
        {
            names[i] = folders[i].Name;
        }

        if (caller == null)
        {
            Serial("LINUXRUN HOME off: keine Sitzung des Aufrufers");
            notice = LinuxHome.RefusedNotice("keine Sitzung des Aufrufers");
            return null;
        }

        ResultObject<LinuxHomeAccount> account = prepare(caller, names);
        if (!account.IsOK())
        {
            Serial("LINUXRUN HOME off: " + account.Status.Message);
            notice = LinuxHome.RefusedNotice(account.Status.Message);
            return null;
        }

        return new HomeGrant { Account = account.Value!, Folders = folders };
    }

    /// <summary>
    /// N7-home: hängt die Ordner von <paramref name="home"/> unter <c>/home/&lt;name&gt;</c> in <paramref name="root"/> ein (je ein
    /// <see cref="DirectoryFileStore"/> mit eigenem Kontingent) und setzt <c>HOME</c> in <paramref name="envp"/>. <c>/home/&lt;name&gt;</c>
    /// selbst liegt im Arbeitsspeicher. Scheitert ein Schritt, bleibt alles wie ohne Home (<c>HOME=/</c>, keine Einhängung) und eine Zeile
    /// nennt den Grund: Ein halbes Home wäre schlimmer als keins.
    /// </summary>
    private static ILinuxFileStore MountHome(PackageRootStore root, HomeGrant? home, ref string[] envp)
    {
        if (home == null)
        {
            return root;
        }

        LinuxHomeAccount account = home.Account;
        if (!LinuxHome.WithHome(envp, account.Name, out string[] withHome))
        {
            Serial("LINUXRUN HOME off: HOME selbst gesetzt");
            return root;
        }

        string relative = LinuxHome.RelativeHome(account.Name);
        foreach (string directory in new[] { "home", relative })
        {
            long made = root.CreateDirectory(directory, 0x1ED);
            if (made < 0 && made != -LinuxErrno.EEXIST)
            {
                Serial("LINUXRUN HOME off: /" + directory + " errno " + (-made));
                return root;
            }
        }

        ILinuxFileStore store = root;
        foreach (LinuxHomeFolder folder in home.Folders)
        {
            string disk = account.Directory + "/" + folder.Name;
            ResultObject<DirectoryFileStore> opened = DirectoryFileStore.Open(disk, new CosmosLinuxDiskLinks(disk), account.Comparison,
                DirectoryFileStore.DefaultMaxFileBytes, folder.QuotaBytes);
            if (!opened.IsOK())
            {
                Serial("LINUXRUN HOME off: " + disk + ": " + opened.Status.Message);
                return root;
            }

            if (LinuxHome.AdoptsEntries(folder.Name))
            {
                // Befund 6 (Nachreview): jeder Namenswechsel nimmt die Freigabe sofort zurück (vorgemerkt, bis der Kernel sie verarbeitet).
                opened.Value!.NameChanged = name => LinuxHome.Revoke?.Invoke(disk, name);
            }

            store = new MountPointStore(store, relative + "/" + folder.Name, opened.Value!);
        }

        envp = withHome;
        Serial("LINUXRUN HOME /" + relative);
        return store;
    }

    /// <summary>
    /// N5-B: Mit <c>capability=storage</c> des Pakets der Programmdatei, angemeldetem Konto und eingebundenem /data hängt der Lauf
    /// <c>/save</c> auf den App-Ordner der Paket-ID ein (derselbe wie bei Wasm); sonst bleibt die Wurzel ohne /save (-ENOENT).
    /// </summary>
    private static ILinuxFileStore MountSave(Running run)
    {
        var store = run.Store!;
        if (run.SavePlan is not { } plan || ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRootAt is not { } create ||
            create(plan.PackageId, plan.Path) is not { } root)
        {
            return store;
        }

        var backend = new AppSaveStore(root, () => AppStorageGate.IsBlocked || ProjektZeh.Storage.AppSave.AppSaveEnvironment.WritesBlocked(),
            ProjektZeh.Storage.AppSave.AppSaveEnvironment.PathGuard, ProjektZeh.Storage.AppSave.AppSaveEnvironment.DiskSpace,
            disk: operation => AppStorageGate.Run(operation, AppSaveErrno.Busy),
            comparison: ProjektZeh.Storage.AppSave.AppSaveEnvironment.Comparison);
        var save = new SaveFileStore(backend, ProjektZeh.Storage.AppSave.AppSaveEnvironment.Comparison);
        run.Save = save;
        Serial("LINUXRUN SAVE " + plan.PackageId);
        return new SaveMountStore(store, save);
    }

    /// <summary>Paket-ID und Ordnerpfad von <c>/save</c>, berechnet für das Konto des Aufrufers (<see cref="PrepareSave"/>).</summary>
    internal sealed record SavePlan(string PackageId, string Path);

    /// <summary>
    /// Astra-Review #862, Befund 1: Ordner von <c>/save</c> für die Sitzung des Aufrufers, wenn das Paket der Datei <paramref name="exePath"/>
    /// <c>capability=storage</c> trägt; sonst null. Auf der Hauptschleife vor dem Start rufen: Der Pfad hängt vom angemeldeten Konto ab,
    /// und das ändert sich nur dort (Login, Logout); der Thread des Laufs legt den Ordner nur noch an.
    /// </summary>
    private static SavePlan? PrepareSave(ProjektZeh.Packages.PackageIndexLease lease, string exePath, UserSession? caller)
    {
        string? id = SaveMountStore.StoragePackageOf(lease.Index, exePath);
        if (id == null || caller == null || ProjektZeh.Storage.AppSave.AppSaveEnvironment.RootPathFor is not { } pathFor)
        {
            return null;
        }

        return pathFor(caller, id) is { } path ? new SavePlan(id, path) : null;
    }

    /// <summary>
    /// N5-A: Paket der gestarteten Datei (run --pkg, Start aus dem Menü) oder null für einen Lauf von der Datenplatte. Liest den Indexstand der
    /// Bindung des Laufs, also dasselbe Manifest, aus dem die Datei geladen wurde.
    /// </summary>
    internal static ProjektZeh.Packages.PackageManifest2? PackageOf(string? exePath, IDisposable? lease)
    {
        if (exePath == null || lease is not ProjektZeh.Packages.PackageIndexLease bound)
        {
            return null;
        }

        var entry = bound.Index.Resolve(exePath);
        if (!entry.IsOK() || entry.Value!.PackageId == null)
        {
            return null;
        }

        foreach (ProjektZeh.Packages.ActivePackage2 package in bound.Index.Packages)
        {
            if (package.Manifest.Id == entry.Value.PackageId)
            {
                return package.Manifest;
            }
        }

        return null;
    }

    /// <summary>
    /// N5-A: Netz eines Paketlaufs. TCP nach außen nur mit capability=net (sonst -EACCES), DNS über den Dienst unter 127.0.0.53 und
    /// <c>/etc/resolv.conf</c> im Arbeitsspeicher der Wurzel. Läufe von der Datenplatte haben kein Manifest und bleiben bei Loopback (V27).
    /// </summary>
    private static void AttachNetwork(Running run, LinuxUserProcess process)
    {
        if (run.Lease == null)
        {
            return;
        }

        bool allowed = PackageOf(run.ExePath, run.Lease)?.AllowsNetwork == true;
        var connector = new ProjektZeh.Network.CosmosAppNetworkConnector(LinuxInetNet.NewQuota());
        process.UnixNames.Net = new LinuxInetNet(connector, allowed, new LinuxDnsService(ResolveForLinux, allowed));

        // Liefert das Paket selbst /etc/resolv.conf, gilt dessen Datei (schreibgeschützt); dann nur eine Warnung.
        ILinuxFile? file = null;
        long r = process.FileSystem.Mkdir("/etc", 0x1ED);
        if (r >= 0 || r == -LinuxErrno.EEXIST)
        {
            r = process.FileSystem.Open("/etc/resolv.conf", LinuxFileSystem.OWrOnly | LinuxFileSystem.OCreat | LinuxFileSystem.OTrunc, 0x1A4, out file);
        }

        if (r >= 0 && file != null)
        {
            r = file.Write(Encoding.ASCII.GetBytes("nameserver 127.0.0.53\n"));
            file.Close();
        }

        if (r < 0)
        {
            run.Terminal.Write(Encoding.UTF8.GetBytes("run: Warnung: /etc/resolv.conf nicht angelegt (errno " + (-r) + ")\n"));
        }
    }

    /// <summary>
    /// N5-A: Name zu IPv4 (Rechnerreihenfolge) für den DNS-Dienst, im Worker des Dienstes. Wie der Connector unter CosmosNetworkService.Gate, das
    /// Kernel-DNS hält dort seinen Client; die Frist setzt Resolve selbst.
    /// </summary>
    private static uint ResolveForLinux(string name)
    {
        while (!Monitor.TryEnter(ProjektZeh.Network.CosmosNetworkService.Gate, 50))
        {
        }

        string text;
        try
        {
            ProjektZeh.Network.CosmosNetworkService.EnsureAddress();
            text = ProjektZeh.Network.CosmosNetworkService.Resolve(name, CancellationToken.None).ToString()!;
        }
        finally
        {
            Monitor.Exit(ProjektZeh.Network.CosmosNetworkService.Gate);
        }

        byte[] b = ProjektZeh.Network.Ipv4Configuration.ParseAddress(text);
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    private static void Execute(Running run, UserImage image, byte[] elf)
    {
        Volatile.Write(ref run.Thread, FaultIsolation.CurrentSchedulerThread());
        ILinuxFileSystem? fileSystem = null;
        if (run.Store != null)
        {
            fileSystem = new LinuxFileSystem(MountSave(run), run.Terminal, uid: (uint)image.Uid, gid: (uint)image.Gid);
        }
        else if (run.Root != null)
        {
            // Datenplatte FAT: Namen ohne Groß-/Kleinschreibung. Fehlt die Wurzel oder lässt sie sich nicht anlegen, startet das
            // Programm nicht, statt still ohne Dateien zu laufen.
            ResultObject<DirectoryFileStore> store = DirectoryFileStore.Open(run.Root, new CosmosLinuxDiskLinks(run.Root), StringComparison.OrdinalIgnoreCase);
            if (!store.IsOK())
            {
                run.Error = "Prozesswurzel " + run.Root + ": " + store.Status.Message;
                return;
            }

            // V34: Eigentümer der Dateien = Benutzer des Prozesses (AT_UID/getuid); sonst meldet stat 0, und Ladybird lehnt sein Crash-Verzeichnis ab.
            // V40: Lese-Cache für Dateiseiten aller Prozesse des Laufs (Ladybird startet WebContent dreimal aus derselben 175-MB-Datei).
            fileSystem = new LinuxFileSystem(store.Value!, run.Terminal, uid: (uint)image.Uid, gid: (uint)image.Gid, readCacheBytes: LinuxReadCache.DefaultMaxBytes);
        }

        UserPageTable? table = UserPageTable.TryCreate();
        if (table == null)
        {
            run.Error = "keine Seitentabelle (kein Speicher)";
            return;
        }

        var process = new LinuxUserProcess(new CosmosUserPages(table), run.Terminal, Pid, ProcessMaxBytes, Host, fileSystem)
        {
            ExePath = run.ExePath,
            StartPath = run.StartPath,
            HwCap = (uint)X86Base.CpuId(1, 0).Edx,
        };
        AttachNetwork(run, process); // N5-A: vor dem ersten Linux-Aufruf, alle Prozesse des Laufs teilen UnixNames
        Wire(run, table, process);

        // V10: exit_group (oder das Ende des letzten Threads) beendet alle Threads; exit nur den aufrufenden.
        process.OnExit = code =>
        {
            UserMode.LeaveCurrent((ulong)code);
            LeaveAll(run, CurrentBridge(run), (ulong)code);
        };

        // V15 kill aus einem Kindprozess: Der aufrufende Thread gehört nicht zu diesem Prozess und bleibt im Ring 3, bis der Lauf ihn beendet.
        process.OnKilled = code => LeaveAll(run, CurrentBridge(run), (ulong)code);
        var main = new Bridge { Linux = process.MainThread, Process = process, Sched = FaultIsolation.CurrentSchedulerThread() };
        BindCpuTime(main);
        run.Threads[0] = main;
        run.ThreadsUsed = 1;
        run.KernelThreads = 1;
        run.Process = process;
        if (run.Hub != null && process.FileSystem is LinuxFileSystem withDevice)
        {
            // Alle Prozesse des Laufs teilen dieses Dateisystem (fork, spawn): ein Hub, eine Fenstergrenze je Prozess.
            withDevice.ZehosHub = run.Hub;
        }

        if (Audio != null && process.FileSystem is LinuxFileSystem withAudio)
        {
            // AUD-3: /dev/dsp für Shell- und Menüläufe; die Ströme tragen die Paket-id (sonst den Programmnamen).
            withAudio.AudioOwner = PackageOf(run.ExePath, run.Lease)?.Id ?? System.IO.Path.GetFileName(run.ExePath ?? "linux");
            withAudio.Audio = Audio;
        }

        // V37: Standardordner der Umgebung (TMPDIR, XDG_*) beschreibbar anlegen; ein vorhandener Ordner bleibt, wie er ist.
        foreach ((string path, uint mode) in LinuxRunEnvironment.DirectoriesFor(run.Envp))
        {
            long made = process.FileSystem.Mkdir(path, mode);
            if (made < 0 && made != -LinuxErrno.EEXIST)
            {
                // Nur Warnung: Ein Programm kommt oft ohne /tmp oder /.cache aus (etwa schreibgeschützte Wurzel); ein Abbruch wäre schlimmer.
                byte[] warning = Encoding.UTF8.GetBytes("run: Warnung: Ordner " + path + " nicht angelegt (errno " + (-made) + ")\n");
                run.Terminal.Write(warning);
            }
        }

        if (run.StartCwd != null)
        {
            // Wie run-linux.py, das in einem Unterordner startet: "/" zeigte sonst /dev und getcwd hätte keinen Ordnernamen.
            long made = process.FileSystem.Mkdir(run.StartCwd, 0x1ED);
            if (made < 0 && made != -LinuxErrno.EEXIST)
            {
                run.Error = "Arbeitsverzeichnis " + run.StartCwd + ": errno " + (-made);
                return;
            }

            process.Cwd = run.StartCwd;
        }

        bool bound = false;
        try
        {
            // N4-S2: Seit dem Cosmos-Patch tlb-shootdown (N4-S1) wirken Unmap und Protect auf allen CPUs, bevor ein Frame frei wird;
            // die Threads eines Programms laufen deshalb auf der ganzen Menge (Vorgabe seit Tor N4-Z). Mit zehos.linuxsmp=0 wie vor N4
            // alle Threads auf einer CPU. Kindthreads erben die Menge ihres Erzeugers.
            // Versuch #1173: auf zwei CPUs darf der Lauf zusaetzlich auf CPU 0; Kindthreads und fork erben die Menge.
            if (CosmosBootOptions.ProgramCpus != CosmosBootOptions.WorkerCpus)
            {
                Cosmos.Kernel.System.Threading.ThreadAffinity.Current = CosmosBootOptions.ProgramCpus;
            }

            var cpus = Cosmos.Kernel.System.Threading.ThreadAffinity.Current;
            bool linuxSmp = CosmosBootOptions.Current.LinuxSmp;
#if ZEHOS_LINUX_RUN_SMP
            // N4-S5: Testbau -p:ZehOSLinuxRunSmp=true wirkt wie zehos.linuxsmp=1 (Gastsatz n4smp, test-linux-all.py --linuxsmp 1).
            linuxSmp = true;
#elif ZEHOS_LINUX_RUN_NO_SMP
            // N4-Z: Testbau -p:ZehOSLinuxRunSmp=false wirkt wie zehos.linuxsmp=0 (test-linux-all.py --linuxsmp 0, Gegenstueck zur Vorgabe).
            linuxSmp = false;
#endif
            if (cpus.Count > 1 && !linuxSmp)
            {
                cpus = Cosmos.Kernel.System.Threading.CpuSet.Single(cpus.First);
                Cosmos.Kernel.System.Threading.ThreadAffinity.Current = cpus;
            }

            run.Cpus = cpus;

            ResultErr loaded = process.Load(image, elf);
            if (!loaded.IsOK())
            {
                run.Error = loaded.Message;
                return;
            }

            table.BindToCurrentThread();
            bound = true;
            Volatile.Write(ref current, run);

            // Gegenstück zur Sperre in Run: Thread schreiben, dann Cancelled lesen. Sah Run den Thread noch nicht, sieht dieser
            // Thread hier das Zeitlimit und betritt den Ring 3 nicht.
            Interlocked.MemoryBarrier();
            if (run.Cancelled)
            {
                run.Error = "abgebrochen vor dem Start";
                return;
            }

            run.Started = true;
            run.Result = UserMode.Enter(image.Entry, image.StackPointer);
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
        }
        finally
        {
            // V19: execve ohne vfork hat den Prozess ersetzt (run.Process und der Hauptthread zeigen auf das neue Abbild).
            process = main.Process;
            PassOnSignals(run, process);

            // Erst wenn kein anderer Thread mehr im Ring 3 oder im Kernel auf dem Adressraum arbeitet, darf er weg.
            WaitForThreads(run, process, main);
            Volatile.Write(ref current, null);
            if (bound)
            {
                UserPageTable.UnbindCurrentThread();
            }

            process.Destroy();
        }
    }

    /// <summary>
    /// Der Hauptthread hat den Ring 3 verlassen. Mit exit (pthread_exit in main) laufen die anderen weiter, bis der letzte endet;
    /// sonst (exit_group, Absturz, Abbruch, Fehler) beendet er sie. Gewartet wird in Scheiben, der Abbruch wird je Scheibe erneuert.
    /// </summary>
    private static void WaitForThreads(Running run, LinuxUserProcess process, Bridge main)
    {
        while (Volatile.Read(ref run.KernelThreads) > 1)
        {
            if (process.ExitCode.HasValue || run.Cancelled || !main.Linux.Exited)
            {
                LeaveAll(run, main, Killed);
            }

            Thread.Sleep(SleepSlice);
        }

        process.ThreadGone(main.Linux);
    }

    /// <summary>clone im Kernel: ein Kernelthread für den neuen Linux-Thread, mit den Registern des aufrufenden Threads.</summary>
    private static bool StartChild(Running run, UserPageTable table, LinuxUserProcess process, LinuxThread child)
    {
        Bridge? parent = CurrentBridge(run);
        if (parent == null || parent.Frame == null || parent.Frame->Rip < 2)
        {
            return false;
        }

        var b = new Bridge { Linux = child, Process = process, Start = *parent.Frame, Pending = true, EntryRip = parent.Frame->Rip - 2 };
        b.Start.Rax = 0;
        if (child.StackPointer != 0)
        {
            b.Start.Rsp = child.StackPointer;
        }

        // #967: Zwischen beiden Prüfungen kann ein anderer Thread den eben frei gewordenen Speicher nehmen; dann noch einmal Platz machen.
        bool taken = false;
        for (int i = 0; i < 3 && !taken && process.ReclaimForThread(KernelStackFits); i++)
        {
            taken = TakeSlot(run, b);
        }

        if (!taken)
        {
            return false;
        }

        child.Host = b;
        try
        {
            new Thread(() => ChildBody(run, table, process, b)).Start();
            return true;
        }
        catch (Exception)
        {
            ReleaseSlot(run, b);
            return false;
        }
    }

    /// <summary>Trägt den Thread in <see cref="Running.Threads"/> ein (alle Prozesse des Laufs zusammen); false, wenn voll oder abgebrochen.</summary>
    /// <summary>
    /// V43b (laser risk1 P2): Seiten des Kernelstapels eines neuen Threads (<see cref="Cosmos.Kernel.Core.Scheduler.SchedulerThread.DefaultStackSize"/>,
    /// 256 KiB). Er kommt nicht über <see cref="UserPageTable.AllocateFrame"/> und darf die Reserve deshalb nehmen; 256 Threads wären 64 MiB.
    /// </summary>
    private const ulong KernelStackPages = (ulong)Cosmos.Kernel.Core.Scheduler.SchedulerThread.DefaultStackSize / AddressSpaceMap.PageSize;

    /// <summary>
    /// Belegt einen Platz für einen neuen Thread oder Prozess; false (clone, fork, posix_spawn melden EAGAIN), wenn keiner frei ist oder sein
    /// Kernelstapel in die Kernel-Reserve griffe (V43b). Die freien Seiten sind ein Schnappschuss ohne Sperre und zählen keine
    /// zusammenhängenden Läufe; die Prüfung hält die Reserve nur von vielen Threads frei, sie garantiert sie nicht.
    /// </summary>
    private static bool TakeSlot(Running run, Bridge b)
    {
        if (!KernelStackFits())
        {
            return false;
        }

        lock (run.Threads)
        {
            int slot = run.Cancelled ? -1 : LinuxRunLimits.TryTake(run.Threads, b);
            if (slot < 0)
            {
                return false;
            }

            b.Slot = slot;
            if (slot >= run.ThreadsUsed)
            {
                Volatile.Write(ref run.ThreadsUsed, slot + 1);
            }
            Interlocked.Increment(ref run.KernelThreads);
            return true;
        }
    }

    private static bool KernelStackFits() => FreeAboveReserve(KernelStackPages);

    /// <summary>#967: 1 MiB über der Reserve für die Seiten, in die ein Aufruf schreibt; die meisten brauchen höchstens ein paar.</summary>
    private const ulong CallPages = (1UL << 20) / AddressSpaceMap.PageSize;

    private static bool CallFits() => FreeAboveReserve(CallPages);

    private static bool FreeAboveReserve(ulong pages)
    {
        ulong reserved = UserPageTable.ReservedPages;
        return reserved == 0 || UserPageTable.FreePages >= reserved + pages;
    }

    private static void ReleaseSlot(Running run, Bridge b)
    {
        lock (run.Threads)
        {
            if (run.Threads[b.Slot] == b)
            {
                Volatile.Write(ref run.Threads[b.Slot], null);
                Interlocked.Decrement(ref run.KernelThreads);
            }
        }
    }

    /// <summary>
    /// V29c: CPU-Zeit des Linux-Threads aus <c>SchedulerThread.TotalRuntime</c> des Kernelthreads, gezählt ab dem Zeitpunkt der Zuordnung
    /// (der Kernelthread gehörte zuvor womöglich einer anderen Aufgabe). Die Laufzeit zählt der Zeitgeber je Tick (OnTick), nicht je Befehl.
    /// </summary>
    private static void BindCpuTime(Bridge b)
    {
        VpBind(b);
        ProjektZeh.Graphics.VideoProbe.Threads = VpThreads;
    }

    private static string VpThreads(long us)
    {
        var t = new System.Text.StringBuilder("VIDEOCPU");
        if (Volatile.Read(ref current) is not Running run) return t.ToString();
        foreach (Bridge? b in run.Threads)
        {
            if (b == null) continue;
            long cpu = b.Linux.CpuNanos, d = cpu - b.Linux.VpLast;
            b.Linux.VpLast = cpu;
            long pm = d / us;
            if (pm < 15) continue;
            string e = b.Process.ExePath ?? "?"; int i = e.LastIndexOf('/');
            t.Append(" | ").Append(i < 0 ? e : e.Substring(i + 1)).Append('/').Append(b.Linux.VpName).Append('#').Append(b.Linux.Tid).Append(' ').Append(pm / 10).Append('%');
        }
        return t.Append('\n').Append(ProjektZeh.Scheduling.CosmosClassScheduler.MeasureLine(us)).ToString();
    }

    private static void VpBind(Bridge b)
    {
        SchedulerThread? sched = Volatile.Read(ref b.Sched);
        if (sched == null)
        {
            return;
        }

        ulong start = sched.TotalRuntime;
        b.Linux.CpuNanosSource = () => (long)(sched.TotalRuntime - start);
    }

    private static void ChildBody(Running run, UserPageTable table, LinuxUserProcess process, Bridge b)
    {
        bool bound = false;
        try
        {
            Volatile.Write(ref b.Sched, FaultIsolation.CurrentSchedulerThread());
            BindCpuTime(b);
            table.BindToCurrentThread();
            bound = true;
            UserMode.SetFsBase(b.Linux.FsBase);

            // Wie im Hauptthread: Sched schreiben, dann Cancelled lesen; LeaveAll schreibt Cancelled, dann liest es Sched.
            Interlocked.MemoryBarrier();
            if (run.Cancelled || process.ExitCode.HasValue)
            {
                return;
            }

            UserMode.Enter(b.EntryRip, b.Start.Rsp);
            if (b.Fault && !ReferenceEquals(process, run.Process))
            {
                ReportFault(process, b);
                process.RecordFault(b.FaultSignal);
            }


            // Weder exit noch exit_group: Absturz oder ungültige Register. Linux beendet dann den ganzen Prozess.
            if (!b.Linux.Exited && !process.ExitCode.HasValue)
            {
                LeaveProcess(run, process, b, Killed);
            }
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
            LeaveProcess(run, process, b, Killed);
        }
        finally
        {
            if (bound)
            {
                UserPageTable.UnbindCurrentThread();
            }

            process.ThreadGone(b.Linux);
            PassOnSignals(run, process);
            ReleaseSlot(run, b);
        }
    }

    private static bool Initialize(out string why)
    {
        why = string.Empty;
        if (initialized)
        {
            return true;
        }

        if (!UserPageTable.ShareKernelHalf())
        {
            why = "keine Benutzerseitentabellen (ShareKernelHalf braucht EFER.NXE)";
            return false;
        }

        // AddressSpace.HhdmOffset ist intern; der Heap liegt im HHDM (wie N1-A6 den Versatz bestimmt).
        void* probe = NativeMemory.Alloc(64);
        hhdm = (ulong)probe - ToPhysical(null, (ulong)probe);
        NativeMemory.Free(probe);
        UserMode.SyscallHandler = &OnSyscall;
        UserMode.FaultHandler = &OnFault;
        UserMode.ReturnHandler = &OnReturnWork; // N4 IRQ-Signal, Cosmos-Patch user-return-work
        if (!UserMode.Initialize())
        {
            why = "Ring 3 auf dieser CPU nicht verfügbar";
            return false;
        }

        initialized = true;
        return true;
    }

    private static Running? Current()
    {
        Running? run = Volatile.Read(ref current);
        return run != null && CurrentBridge(run) != null ? run : null;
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

    // ---- Handler: auf dem Kernelstack des Programmthreads, Interrupts an, keine Ausnahme darf hinaus ----

    [UnmanagedCallersOnly]
    // Diagnose #1173, nie mergen: Cosmos schreibt STAR[63:48] ohne RPL 3; AMD liefert nach sysretq SS=0x40, und der naechste Interrupt aus
    // Ring 3 faellt durch UserMode.Prepare. Ungleiches RCX nimmt den iretq-Rueckweg mit dem ganzen Rahmen (RCX ist nach syscall ohnehin zerstoert).
    private static void OnSyscall(UserFrame* frame)
    {
        OnSyscallCore(frame);
        if (frame->Rcx == frame->Rip) frame->Rcx = 0;
    }

    private static void OnSyscallCore(UserFrame* frame)
    {
        Running? run = Volatile.Read(ref current);
        Bridge? me = run == null ? null : CurrentBridge(run);
        if (run == null || me == null)
        {
            frame->Rax = unchecked((ulong)-LinuxSyscalls.ENOSYS);
            return;
        }

        // Erster Aufruf eines Kindthreads: Register aus clone übernehmen, nichts verteilen (siehe Bridge.Pending).
        if (me.Pending)
        {
            me.Pending = false;
            *frame = me.Start;
            if (me.StartFpu != null)
            {
                me.StartFpu.CopyTo(new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize));
                me.StartFpu = null;
            }

            return;
        }

        me.Frame = frame;
        try
        {
#if ZEHOS_LINUX_RUN_PROBE
            if (!me.StackCanary)
            {
                me.StackCanary = CosmosKernelStackCanary.Arm(me.Sched, out int canaryReason, out nuint canarySp);
                if (!me.StackCanary && !me.StackCanaryReported)
                {
                    // Review F1 P3: nicht still ohne Prüfung weiterlaufen. Systemaufruf, kein Interruptkontext: Protokoll erlaubt.
                    me.StackCanaryReported = true;
                    Interlocked.Increment(ref CosmosKernelStackCanary.Failed);
                    Serial("LINUX_RUN canary-unarmed reason=" + canaryReason + " sp=0x" + ((ulong)canarySp).ToString("x")
                        + " base=0x" + (me.Sched?.StackBase ?? 0).ToString("x") + " size=0x" + (me.Sched?.StackSize ?? 0).ToString("x"));
                }
            }

#endif
            if (me.FaultReportPending)
            {
                me.FaultReportPending = false;
                ReportFault(me.Process, me, handled: true);
            }

            // V18 rt_sigreturn: Register aus dem Signalrahmen statt eines Ergebnisses; danach können weitere Signale warten.
            if (frame->Rax == LinuxSignalFrame.RtSigreturn)
            {
                SignalReturn(me, frame);
                return;
            }

            // Dieselbe Registerzuordnung wie in den Hosttests (LinuxUserRegs.ToSyscallArgs); AfterSyscall liest daraus die Flags
            // für SIGPIPE und den Neustart. Kopie, weil Dispatch die Argumente ändern darf.
            SyscallArgs call = ToRegs(frame).ToSyscallArgs();
            var args = call;
            me.Process.WaitForOomVictim(call.Number); // #967
            if (!CallFits())
            {
                me.Process.MakeRoomForCall(call.Number, CallFits);
            }

            long takenBefore = me.Process.SignalsTaken;
            long result = LinuxSyscalls.Dispatch(ref args, me.Process);
#if ZEHOS_LINUX_RUN_PROBE
            if (me.StackCanary && !CosmosKernelStackCanary.Intact(me.Sched!))
            {
                throw new InvalidOperationException("Kernelstapel übergelaufen (Probe)"); // beendet den Lauf, nicht den Kernel
            }

#endif
            if (me.Resume)
            {
                ResumeParent(me, frame);
                call.Number = -1; // der Aufruf gehörte dem vfork-Kind; der Elternthread hat nichts neu zu starten
            }
            else
            {
                frame->Rax = unchecked((ulong)result);
            }

            DeliverSignals(me, frame, call, result, takenBefore);
        }
        catch (Exception exception)
        {
            // Ein Fehler der Brücke beendet das Programm, nicht den Kernel.
            run.Error = "Aufruf " + frame->Rax + ": " + exception.GetType().Name + ": " + exception.Message;
            UserMode.LeaveCurrent(Killed);
            LeaveAll(run, me, Killed);
        }
        finally
        {
            me.Frame = null;
        }
    }

    /// <summary>
    /// N4 IRQ-Signal: Rückkehr in den Ring 3 nach <see cref="UserMode.RequestWork"/> (Cosmos-Patch user-return-work), auch aus einem Interrupt.
    /// Läuft wie <see cref="OnSyscall"/> auf dem Kernelstack des Threads mit offenen Interrupts; der Frame trägt alle Register des Programms,
    /// das fxsave-Abbild liegt darunter. Stellt die anhängigen Signale zu wie nach rt_sigreturn: kein Aufruf, also kein Neustart und kein EINTR.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void OnReturnWork(UserFrame* frame)
    {
        Running? run = Volatile.Read(ref current);
        Bridge? me = run == null ? null : CurrentBridge(run);

        // Ein Kindthread vor seinem ersten Aufruf steht mit genullten Registern auf dem syscall des Elternthreads (Bridge.Pending): kein
        // Signalrahmen dort, das Signal bleibt anhängig bis zum nächsten Rücksprung. Beim Abbruch verlässt der Thread den Ring 3 ohnehin.
        if (run == null || me == null || me.Pending || run.Cancelled)
        {
            return;
        }

        me.Frame = frame;
        try
        {
            DeliverSignals(me, frame, new SyscallArgs { Number = -1 }, 0, 0);
        }
        catch (Exception exception)
        {
            // Wie im Aufruf: Ein Fehler der Brücke beendet das Programm, nicht den Kernel.
            run.Error = "Signalzustellung: " + exception.GetType().Name + ": " + exception.Message;
            UserMode.LeaveCurrent(Killed);
            LeaveAll(run, me, Killed);
        }
        finally
        {
            me.Frame = null;
        }
    }

    /// <summary>
    /// N4 IRQ-Signal, nach <see cref="UserMode.Enter"/>: Cosmos löscht den Merker von <see cref="UserMode.RequestWork"/> beim Ende von Enter
    /// (user-return-work ab 2ecd10951). Eine Anfrage zwischen der letzten Rückkehr dieses Threads und diesem Löschen ist damit weg, und hatte
    /// <see cref="RequestSignalWork"/> einen anderen Thread des Prozesses ausgelassen (Kernelthread noch ohne <see cref="Bridge.Sched"/>), nimmt
    /// niemand das Signal an den Prozess, bis ein anderer Thread einen Aufruf macht. Jeder Kernelthread betritt den Ring 3 nur einmal (Haupt-,
    /// Kind- und Prozessthread), ein späteres Enter gibt es nicht; deshalb stößt der Thread hier die übrigen an, solange der Prozess lebt und
    /// etwas anhängt. An diesen Thread gerichtete Signale (tgkill) verfallen mit ihm wie bei Linux. Ein Anstoß zu viel kostet nur einen leeren
    /// Durchlauf von <see cref="OnReturnWork"/>.
    /// </summary>
    private static void PassOnSignals(Running run, LinuxUserProcess process)
    {
        if (process.ExitCode.HasValue || process.PendingSignals == 0)
        {
            return;
        }

        RequestSignalWork(run, process, null);
    }

    /// <summary>
    /// N4 IRQ-Signal (<see cref="LinuxUserProcess.OnSignalPending"/>): Die Kernelthreads von <paramref name="process"/> (oder nur der von
    /// <paramref name="target"/>) stellen vor ihrer nächsten Rückkehr in den Ring 3 zu; <see cref="UserMode.RequestWork"/> stößt ihre CPU an,
    /// wenn der Merker neu ist. Wer zuerst zurückkehrt, nimmt das Signal, die anderen finden nichts (Maske und Anhängiges stehen im Prozess).
    /// Der aufrufende Thread nicht: Er stellt nach seinem Aufruf ohnehin zu. Ohne Sperre und ohne Allokation, wie <see cref="CurrentBridge"/>.
    /// </summary>
    private static void RequestSignalWork(Running run, LinuxUserProcess process, LinuxThread? target)
    {
        SchedulerThread? me = FaultIsolation.CurrentSchedulerThread();
        Bridge?[] threads = run.Threads;
        int used = Math.Min(Volatile.Read(ref run.ThreadsUsed), threads.Length);
        for (int i = 0; i < used; i++)
        {
            Bridge? b = Volatile.Read(ref threads[i]);
            if (b == null || !ReferenceEquals(b.Process, process) || (target != null && !ReferenceEquals(b.Linux, target)))
            {
                continue;
            }

            SchedulerThread? sched = Volatile.Read(ref b.Sched);
            if (sched != null && !ReferenceEquals(sched, me))
            {
                UserMode.RequestWork(sched);
            }
        }
    }

    /// <summary>
    /// V18: Vor dem Rücksprung die wartenden Signale mit Handler anspringen (Rahmen auf dem Benutzerstapel, LinuxSignals.cs). Das
    /// fxsave-Abbild des Threads liegt direkt unter dem Rahmen (UserMode.s: <c>sub rsp, FPU_SIZE; fxsave64 [rsp]</c>, frame = rsp davor),
    /// fxrstor64 lädt es beim Rücksprung. Endet der Prozess dabei (SIGSEGV), verlässt der Thread den Ring 3 über OnExit.
    /// </summary>
    private static void DeliverSignals(Bridge me, UserFrame* frame, in SyscallArgs call, long result, long takenBefore)
    {
        LinuxUserProcess process = me.Process;
        if (!process.SignalWaiting && result != -LinuxSignalFrame.EPIPE && result != -LinuxSyscalls.EINTR)
        {
            return; // der häufige Fall ohne Kopien
        }

        LinuxUserRegs regs = ToRegs(frame);
        LinuxSignalFrame.AfterSyscall(process, ref regs, new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize),
            call, result, takenBefore);
        FromRegs(frame, regs);
    }

    private static void SignalReturn(Bridge me, UserFrame* frame)
    {
        LinuxUserRegs regs = ToRegs(frame);
        var fpu = new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize);
        if (!LinuxSignalFrame.Return(me.Process, ref regs, fpu))
        {
            me.Process.ForceSegv();
            return;
        }

        if (LinuxSignalFrame.NonCanonicalStack(regs))
        {
            me.Process.ForceBus();
            return;
        }

        // V45: rcx und r11 aus dem Rahmen gelten; trägt er sie nicht als RIP und RFLAGS (Rahmen einer Ausnahme, V24), kehrt
        // UserMode.s per iretq zurück statt per sysretq (Cosmos-Patch sigreturn-iretq).
        FromRegs(frame, regs);
        DeliverSignals(me, frame, new SyscallArgs { Number = -1 }, 0, 0);
    }

    private static LinuxUserRegs ToRegs(UserFrame* f) => new()
    {
        R8 = f->R8, R9 = f->R9, R10 = f->R10, R11 = f->R11, R12 = f->R12, R13 = f->R13, R14 = f->R14, R15 = f->R15,
        Rdi = f->Rdi, Rsi = f->Rsi, Rbp = f->Rbp, Rbx = f->Rbx, Rdx = f->Rdx, Rax = f->Rax, Rcx = f->Rcx,
        Rsp = f->Rsp, Rip = f->Rip, Rflags = f->Rflags,
    };

    // CS und SS bleiben die des Kernels; UserMode.Prepare prüft RIP, RSP und RFLAGS vor dem Rücksprung (ungültig: der Thread endet).
    private static void FromRegs(UserFrame* f, in LinuxUserRegs r)
    {
        f->R8 = r.R8;
        f->R9 = r.R9;
        f->R10 = r.R10;
        f->R11 = r.R11;
        f->R12 = r.R12;
        f->R13 = r.R13;
        f->R14 = r.R14;
        f->R15 = r.R15;
        f->Rdi = r.Rdi;
        f->Rsi = r.Rsi;
        f->Rbp = r.Rbp;
        f->Rbx = r.Rbx;
        f->Rdx = r.Rdx;
        f->Rax = r.Rax;
        f->Rcx = r.Rcx;
        f->Rsp = r.Rsp;
        f->Rip = r.Rip;
        f->Rflags = r.Rflags;
    }

    /// <summary>
    /// V15: Ende der vfork-Phase (execve oder exit des Kinds). Der Thread läuft als Elternthread weiter: dessen Register aus clone, rax
    /// die PID des Kinds, seine FS-Basis. Das vfork-Objekt gibt nur seine Tabelle ab, Speicher und offene Dateien gehören dem Elternprozess.
    /// </summary>
    private static void ResumeParent(Bridge me, UserFrame* frame)
    {
        LinuxUserProcess child = me.Process;
        me.Resume = false;
        *frame = me.VforkFrame;
        frame->Rax = (ulong)child.Pid;
        me.Process = me.VforkParent!;
        me.Linux = me.VforkThread!;
        me.VforkParent = null;
        me.VforkThread = null;
        UserMode.SetFsBase(me.Linux.FsBase);
        child.Release();
    }

    /// <summary>Hooks eines Prozesses im Kernel (erster Prozess und jedes Abbild nach execve).</summary>
    private static void Wire(Running run, UserPageTable table, LinuxUserProcess process)
    {
        process.OnFsBase = UserMode.SetFsBase;
        process.CurrentThreadSource = () => CurrentBridge(run)?.Linux ?? process.MainThread;
        process.StartThread = child => StartChild(run, table, process, child);
        process.OnThreadExit = (_, code) => UserMode.LeaveCurrent((ulong)code);
        process.OnSignalPending = target => RequestSignalWork(run, process, target);
        process.OnOomVictim = (victim, frames) =>
        {
            ProjektZeh.Processes.LinuxMemoryNotice.ReportEnded();
            Serial("LINUXRUN OOM pid " + victim.Pid + " " + victim.ExePath + " "
                + (frames * (long)AddressSpaceMap.PageSize >> 20) + " MiB privat, angefordert von pid " + process.Pid + " " + process.ExePath + ", frei "
                + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20) + " MiB, Reserve "
                + (UserPageTable.ReservedPages * AddressSpaceMap.PageSize >> 20) + " MiB");
        };
        process.OnMemoryLimit = (frames, files) =>
        {
            ProjektZeh.Processes.LinuxMemoryNotice.ReportEnded();
            Serial("LINUXRUN LIMIT pid " + process.Pid + " " + process.ExePath + " "
                + (frames * (long)AddressSpaceMap.PageSize >> 20) + " MiB privat, " + (files * (long)AddressSpaceMap.PageSize >> 20)
                + " MiB memfd, Grenze " + (process.MaxBytes >> 20) + " MiB je Prozess"
                + ((ulong)(frames + files) * AddressSpaceMap.PageSize < process.MaxBytes ? ", erreicht vom Erzeuger einer fremden memfd" : "") + ", frei "
                + (UserPageTable.FreePages * AddressSpaceMap.PageSize >> 20) + " MiB");
        };
        process.StartVfork = (child, stack) => StartVfork(run, child, stack);
        process.CreatePages = () =>
        {
            UserPageTable? created = UserPageTable.TryCreate();
            return created == null ? null : new CosmosUserPages(created);
        };
        process.StartExec = (next, image) => StartExec(run, next, image);
        process.ReplaceImage = (next, image) => ReplaceImage(run, next, image);
        process.StartFork = (child, stack) => StartFork(run, child, stack);
    }

    /// <summary>
    /// V21 fork: <paramref name="child"/> (Adressraum schon kopiert) auf eigenem Kernelthread mit eigener Seitentabelle. Er betritt den Ring 3
    /// wie ein Thread aus clone am <c>syscall</c> des Elternthreads und übernimmt beim ersten Aufruf dessen Register (rax 0, Stack aus clone)
    /// und FPU-Zustand (<see cref="Bridge.Pending"/>); der Befehl liegt im Kind an derselben Adresse, weil der Code mitkopiert ist.
    /// </summary>
    private static bool StartFork(Running run, LinuxUserProcess child, ulong stack)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.Frame == null || me.VforkParent != null || me.Frame->Rip < 2)
        {
            return false;
        }

        var table = ((CosmosUserPages)child.Pages).Table;
        Wire(run, table, child);
        child.OnExit = code =>
        {
            UserMode.LeaveCurrent((ulong)code);
            LeaveProcess(run, child, CurrentBridge(run), (ulong)code);
        };
        child.OnKilled = code => LeaveProcess(run, child, CurrentBridge(run), (ulong)code);
        var b = new Bridge
        {
            Linux = child.MainThread, Process = child, Start = *me.Frame, Pending = true, EntryRip = me.Frame->Rip - 2,
            StartFpu = new byte[LinuxSignalFrame.FpuSize],
        };
        b.Start.Rax = 0;
        if (stack != 0)
        {
            b.Start.Rsp = stack;
        }

        new ReadOnlySpan<byte>((byte*)me.Frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize).CopyTo(b.StartFpu);
        if (!TakeSlot(run, b))
        {
            return false;
        }

        child.MainThread.Host = b;
        try
        {
            new Thread(() => ProcessBody(run, table, child, b, b.EntryRip, b.Start.Rsp, child.MainThread.FsBase)).Start();
            return true;
        }
        catch (Exception)
        {
            ReleaseSlot(run, b);
            return false;
        }
    }

    /// <summary>
    /// V19 execve ohne vfork: Der aufrufende Thread (der einzige des Prozesses) läuft ab dem Rücksprung als <paramref name="next"/> weiter, auf
    /// dessen Seitentabelle am Einsprung des Abbilds: Register null außer RIP, RSP und RFLAGS (IF), FS-Basis 0, FPU im Grundzustand. Ist der
    /// alte Prozess der erste des Laufs, wird <paramref name="next"/> es (Ende, Status, Abbruch des Laufs). Die alte Tabelle ist danach an
    /// keinen Thread mehr gebunden, ihr Prozess gibt sie frei.
    /// </summary>
    private static bool ReplaceImage(Running run, LinuxUserProcess next, UserImage image)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.Frame == null || me.VforkParent != null)
        {
            return false;
        }

        LinuxUserProcess old = me.Process;
        var table = ((CosmosUserPages)next.Pages).Table;
        Wire(run, table, next);
        if (ReferenceEquals(old, run.Process))
        {
            next.OnExit = code =>
            {
                UserMode.LeaveCurrent((ulong)code);
                LeaveAll(run, CurrentBridge(run), (ulong)code);
            };
            next.OnKilled = code => LeaveAll(run, CurrentBridge(run), (ulong)code);
            Volatile.Write(ref run.Process, next);
        }
        else
        {
            next.OnExit = code =>
            {
                UserMode.LeaveCurrent((ulong)code);
                LeaveProcess(run, next, CurrentBridge(run), (ulong)code);
            };
            next.OnKilled = code => LeaveProcess(run, next, CurrentBridge(run), (ulong)code);
        }

        // Erst die neue Bindung, dann der Wechsel der Brücke: Ein Seitenfehler danach geht an den Prozess, dessen Tabelle geladen ist.
        UserPageTable.UnbindCurrentThread();
        table.BindToCurrentThread();
        me.Process = next;
        me.Linux = next.MainThread;
        UserMode.SetFsBase(0);

        // Nur die Register des Programms; CS, SS und die Felder des Einsprungs bleiben (UserMode.Prepare prüft sie beim Rücksprung).
        UserFrame* f = me.Frame;
        FromRegs(f, new LinuxUserRegs { Rip = image.Entry, Rsp = image.StackPointer, Rflags = 0x202 });

        // fxsave-Abbild unter dem Frame (UserMode.s): FCW 0x37F, MXCSR 0x1F80 wie nach FNINIT/Linux fpu__clear; MXCSR_MASK bleibt.
        var fpu = new Span<byte>((byte*)f - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize);
        fpu[..24].Clear();
        fpu[32..].Clear();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(fpu, 0x37F);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(fpu[24..], 0x1F80);
        return true;
    }

    /// <summary>
    /// V15 vfork: Der aufrufende Thread läuft ab dem Rücksprung als <paramref name="child"/> weiter (rax 0, Stack aus clone). Der
    /// Elternthread ist damit blockiert, wie Linux es für CLONE_VFORK verlangt, ohne einen zweiten Kernelthread auf demselben Speicher.
    /// </summary>
    private static bool StartVfork(Running run, LinuxUserProcess child, ulong stack)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.Frame == null || me.VforkParent != null)
        {
            return false;
        }

        me.VforkFrame = *me.Frame;
        if (stack != 0)
        {
            me.Frame->Rsp = stack;
        }

        child.OnFsBase = UserMode.SetFsBase;
        child.CurrentThreadSource = () => CurrentBridge(run)?.Linux ?? child.MainThread;
        child.OnSignalPending = target => RequestSignalWork(run, child, target);
        child.CreatePages = () =>
        {
            UserPageTable? created = UserPageTable.TryCreate();
            return created == null ? null : new CosmosUserPages(created);
        };
        child.StartExec = (next, image) => StartExec(run, next, image);

        // exit vor execve: kein Verlassen des Ring 3, der Thread kehrt nach dem Aufruf als Elternthread zurück.
        child.OnExit = _ =>
        {
            child.ReportEnd(child.WaitStatusOf(9));
            me.Resume = true;
        };
        me.VforkParent = me.Process;
        me.VforkThread = me.Linux;
        me.Process = child;
        me.Linux = child.MainThread;
        return true;
    }

    /// <summary>
    /// V15 execve im vfork-Kind: das neue Abbild auf eigenem Kernelthread mit eigener Seitentabelle; der aufrufende Thread kehrt nach dem
    /// Aufruf als Elternthread zurück (auch wenn kein Thread startet, dann endet das Kind mit SIGKILL).
    /// </summary>
    private static bool StartExec(Running run, LinuxUserProcess next, UserImage image)
    {
        Bridge? me = CurrentBridge(run);
        if (me == null || me.VforkParent == null)
        {
            return false;
        }

        me.Resume = true;
        var table = ((CosmosUserPages)next.Pages).Table;
        Wire(run, table, next);
        next.OnExit = code =>
        {
            UserMode.LeaveCurrent((ulong)code);
            LeaveProcess(run, next, CurrentBridge(run), (ulong)code);
        };
        next.OnKilled = code => LeaveProcess(run, next, CurrentBridge(run), (ulong)code); // kill aus einem anderen Prozess
        var b = new Bridge { Linux = next.MainThread, Process = next };
        if (!TakeSlot(run, b))
        {
            return false;
        }

        try
        {
            new Thread(() => ProcessBody(run, table, next, b, image.Entry, image.StackPointer, 0)).Start();
            return true;
        }
        catch (Exception)
        {
            ReleaseSlot(run, b);
            return false;
        }
    }

    /// <summary>
    /// Kernelthread eines Prozesses nach execve (am Einsprung des Abbilds) oder fork (V21: am <c>syscall</c> des Elternthreads, siehe
    /// <see cref="StartFork"/>): Ring 3, dann auf die eigenen Threads warten, Ende melden, aufräumen.
    /// </summary>
    private static void ProcessBody(Running run, UserPageTable table, LinuxUserProcess process, Bridge b, ulong entry, ulong stack, ulong fsBase)
    {
        bool bound = false;
        try
        {
            Volatile.Write(ref b.Sched, FaultIsolation.CurrentSchedulerThread());
            BindCpuTime(b);
            table.BindToCurrentThread();
            bound = true;
            UserMode.SetFsBase(fsBase);
            Interlocked.MemoryBarrier();

            // kill vor dem Start (etwa während vfork angekommen): ExitCode steht schon, der Ring 3 bleibt zu.
            if (!run.Cancelled && process.ExitCode == null)
            {
                UserMode.Enter(entry, stack);
                if (b.Fault)
                {
                    ReportFault(b.Process, b);
                    b.Process.RecordFault(b.FaultSignal);
                }
            }
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
        }
        finally
        {
            process = b.Process; // V19: execve ohne vfork ersetzt den Prozess auf diesem Thread
            PassOnSignals(run, process);

            // Wie WaitForThreads, nur für diesen Prozess: erst wenn kein eigener Thread mehr läuft, darf der Adressraum weg.
            while (HasOtherThreads(run, process, b))
            {
                LeaveProcess(run, process, b, Killed);
                Thread.Sleep(SleepSlice);
            }

            process.ThreadGone(b.Linux);
            if (bound)
            {
                UserPageTable.UnbindCurrentThread();
            }

            try
            {
                process.ReleaseMemoryBeforeReport(); // V50: erst der Speicher, dann der Zombie (wie exit_mm vor exit_notify)

                // N4-S2: Seit dem Cosmos-Abschuss sollte die Tabelle kein Aufheben mehr ablehnen; kommt es doch vor, steht es im Protokoll.
                int refused = process.RefusedUnmaps;
                if (refused > 0)
                {
                    Serial("[linux-run] pid " + process.Pid + " Tabelle lehnte Aufheben ab: " + refused + " Seiten");
                }
            }
            catch (Exception exception)
            {
                run.Error ??= exception.GetType().Name + ": " + exception.Message;
            }
            finally
            {
                // V50 P3: Ende melden, Ids und Slot freigeben, auch wenn das Schließen einer Datei geworfen hat.
                try
                {
                    try
                    {
                        process.ReportEnd(process.WaitStatusOf(9));
                    }
                    finally
                    {
                        process.Destroy(); // auch wenn ReportEnd wirft, sonst leaken die Ids
                    }
                }
                finally
                {
                    ReleaseSlot(run, b);
                }
            }

            if (FrameReclaim.ShouldCollectAtExit(UserPageTable.FreePages, UserPageTable.TotalPages, UserPageTable.ReservedPages))
            {
                GC.Collect();
            }
        }
    }

    private static bool HasOtherThreads(Running run, LinuxUserProcess process, Bridge self)
    {
        for (int i = 0; i < run.Threads.Length; i++)
        {
            Bridge? other = Volatile.Read(ref run.Threads[i]);
            if (other != null && other != self && ReferenceEquals(other.Process, process))
            {
                return true;
            }
        }

        return false;
    }

    [UnmanagedCallersOnly]
    private static int OnFault(UserFrame* frame, ulong vector, ulong error, ulong address)
    {
        Running? run = Volatile.Read(ref current);
        Bridge? me = run == null ? null : CurrentBridge(run);
        if (run == null || me == null)
        {
            return 0;
        }

        bool busError = false; // V30-P3: Dateiseite nicht lesbar, Linux schickt SIGBUS statt SIGSEGV
        bool outOfMemory = false; // V43: kein Frame mehr (Kernel-Reserve), Linux beendet mit SIGKILL (OOM-Killer)
        try
        {
            // Im vfork-Kind leitet der Prozess an den Speicher des Elternprozesses weiter (V15).
            if (vector == PageFault && me.Process.HandlePageFault(address, error, out busError, out outOfMemory))
            {
                return 1;
            }
        }
        catch (Exception exception)
        {
            run.Error = exception.GetType().Name + ": " + exception.Message;
        }

        // Abbruch (Zeitlimit, Strg+C) während eines Fehlers: kein Handler mehr und keine Ausnahme melden, der Lauf endet als Abbruch (sonst
        // meldete Describe eine Ausnahme, etwa bei einem Handler, der den Befehl endlos wiederholt).
        // #967: Ebenso in einem Prozess, der schon beendet ist (etwa das Opfer des Speichermangels): sein Status steht fest.
        if (run.Cancelled || (outOfMemory && me.Process.ExitCode != null))
        {
            return 0;
        }

        // V24: Hat der Prozess einen Handler für das Signal, läuft er statt des Prozessendes (Linux force_sig_fault). Nicht im vfork-Kind:
        // Es läuft auf dem Kernelthread und im Speicher des Elternprozesses, ein Handler mit siglongjmp darin bliebe ungeprüft.
        ulong faultRip = frame->Rip; // DeliverFault setzt den Rahmen auf den Handler
        try
        {
            // V43: Ohne Speicher kein Handler: Er bräuchte selbst Seiten (Stack, Absturzbericht), SIGKILL lässt sich nicht abfangen.
            if (!outOfMemory && !me.Process.InVfork && DeliverFault(me, frame, vector, error, address, busError))
            {
                // Nur merken (kein Protokoll im Ausnahmehandler); Fault bleibt false, der Thread läuft im Handler weiter.
                me.FaultVector = vector;
                me.FaultSignal = busError ? LinuxFault.SigBus : SignalOf(vector);
                me.FaultError = error;
                me.FaultAddress = address;
                me.FaultRip = faultRip;
                me.FaultReportPending = true;
                return 1;
            }
        }
        catch (Exception exception)
        {
            run.Error ??= exception.GetType().Name + ": " + exception.Message;
        }

        // V15: Eine Ausnahme in einem Kindprozess (nach execve) beendet nur ihn; sein Thread meldet sie nach dem Verlassen.
        // Im vfork-Kind (vor execve) bricht sie den ganzen Lauf ab: Der Thread trägt die Register des blockierten Elternthreads.
        int signal = outOfMemory ? LinuxFault.SigKill : busError ? LinuxFault.SigBus : SignalOf(vector);
        me.Fault = true;
        me.FaultVector = vector;
        me.FaultSignal = signal;
        me.FaultError = error;
        me.FaultAddress = address;
        me.FaultRip = frame->Rip;
        if (!ReferenceEquals(me.Process, run.Process) && !me.Process.InVfork)
        {
            return 0;
        }

        run.Fault = true;
        run.FaultVector = vector;
        run.FaultSignal = signal;
        run.FaultError = error;
        run.FaultAddress = address;
        run.FaultRip = frame->Rip;
        return 0;
    }

    /// <summary>
    /// V24: Signalrahmen für eine Ausnahme. Das fxsave-Abbild liegt wie beim Aufruf direkt unter dem Frame: Der Interrupt-Stub von Cosmos
    /// sichert es dort (ThreadContext.Fpu vor R15, Interrupts.s fxsave64/fxrstor64), der Frame ist der IRQContext ab R15. Was hier hineinkommt,
    /// lädt der Rücksprung des Stubs, ebenso die geänderten Register (UserModeX64.PrepareReturn prüft sie vorher).
    /// </summary>
    private static bool DeliverFault(Bridge me, UserFrame* frame, ulong vector, ulong error, ulong address, bool busError)
    {
        LinuxUserProcess process = me.Process;
        var fpu = new Span<byte>((byte*)frame - LinuxSignalFrame.FpuSize, LinuxSignalFrame.FpuSize);
        bool mapped = vector == PageFault && process.HasMapping(address);
        LinuxFault fault = LinuxFault.Of(vector, error, address, frame->Rip, mapped, fpu, busError);
        LinuxUserRegs regs = ToRegs(frame);
        if (!LinuxSignalFrame.DeliverFault(process, ref regs, fpu, fault))
        {
            return false;
        }

        FromRegs(frame, regs);
        return true;
    }

    /// <summary>
    /// V38: Eine Ausnahme ohne Handler beendet einen Kindprozess sonst still (nur der Wartestatus des Elternprozesses trägt das Signal).
    /// Eine Zeile ins serielle Protokoll mit Prozess, Thread, Vektor, Fehlercode, Adresse und RIP samt Ort (Bibliothek+Versatz). Läuft im
    /// Threadkontext nach dem Verlassen des Ring 3 (OnFault darf weder allokieren noch protokollieren); der Adressraum lebt noch, denn er
    /// wird erst nach dem letzten Thread des Prozesses freigegeben. Der Hauptprozess des Laufs meldet seine Ausnahme schon über Describe.
    /// </summary>
    private static void ReportFault(LinuxUserProcess process, Bridge b, bool handled = false)
    {
        try
        {
            Serial((handled ? "LINUXRUN FAULT HANDLER pid " : "LINUXRUN FAULT pid ") + process.Pid + " tid " + b.Linux.Tid + " " + process.ExePath + " signal " + b.FaultSignal
                + " Ausnahme " + b.FaultVector + " Fehlercode 0x" + b.FaultError.ToString("x") + " Adresse 0x" + b.FaultAddress.ToString("x")
                + " (" + process.DescribeAddress(b.FaultAddress) + ") RIP 0x" + b.FaultRip.ToString("x") + " (" + process.DescribeAddress(b.FaultRip) + ")");
        }
        catch (Exception)
        {
            // Nur Diagnose: Ein Fehler beim Beschreiben darf das Prozessende nicht verhindern.
        }
    }

    private static readonly CosmosLinuxHost Host = new();

    /// <summary>Zeit, Zufall, Schlafen und Speicher für die Aufrufe aus V2b (clock_gettime, getrandom, poll mit Frist) und V13 (sysinfo).</summary>
    private sealed class CosmosLinuxHost : ILinuxHost, ILinuxSystemInfo, ILinuxCpus
    {
        /// <summary>N4-S2: Größe der Laufmenge (<see cref="Running.Cpus"/>); ohne Lauf des Aufrufers eine CPU.</summary>
        public int CpuCount => Current() is Running run ? Math.Min(run.Cpus.Count, 64) : 1;

        /// <summary>Platz der aktuellen CPU in der Laufmenge, gezählt dicht ab 0; ohne Allokation, ohne Sperre.</summary>
        public int CurrentCpu
        {
            get
            {
                if (Current() is not Running run)
                {
                    return 0;
                }

                // Der Thread kann gleich danach umziehen; getcpu verspricht auch unter Linux nur einen Augenblickswert.
                uint here = Cosmos.Kernel.System.Threading.KernelCpus.Current;
                var cpus = run.Cpus;
                int index = 0;
                for (uint cpu = 0; cpu < here && index < 63; cpu++)
                {
                    if (cpus.Contains(cpu))
                    {
                        index++;
                    }
                }

                return cpus.Contains(here) ? index : 0;
            }
        }

        /// <summary>sysinfo (V13): dieselbe Quelle wie <c>CosmosSystemInfo.MemoryText</c> und die Speicherzeilen der Proben.</summary>
        public bool TryGetMemory(out ulong totalBytes, out ulong freeBytes)
        {
            var memory = CosmosSystemInfo.PhysicalMemory();
            totalBytes = memory.Total;
            freeBytes = memory.Free;
            return true;
        }

        public long RealtimeNanos => (DateTime.UtcNow - DateTime.UnixEpoch).Ticks * 100;

        public long MonotonicNanos
        {
            get
            {
                // Ohne 128-Bit-Arithmetik: ganze Sekunden und Rest getrennt (der Rest mal 10^9 bleibt bei Frequenzen unter 9 GHz in long).
                long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
                long frequency = System.Diagnostics.Stopwatch.Frequency;
                return (ticks / frequency * 1_000_000_000) + (ticks % frequency * 1_000_000_000 / frequency);
            }
        }

        public bool TryFillRandom(Span<byte> dst)
        {
            try
            {
                byte[] bytes = new byte[dst.Length];
                CosmosSaltSource.Fill(bytes);
                bytes.CopyTo(dst);
                return true;
            }
            catch (HardwareRandomUnavailableException)
            {
                return false;
            }
        }

        /// <summary>In Scheiben von <see cref="SleepSlice"/>: ein Abbruch (Zeitlimit) beendet den Schlaf (V3-Review P2).</summary>
        public void SleepNanos(long ns)
        {
            long ms = Math.Max(1, ns / 1_000_000);
            while (ms > 0)
            {
                Running? run = Current();
                if (run == null || run.Cancelled || CurrentBridge(run)?.Process.IsAborted == true)
                {
                    return;
                }

                int step = (int)Math.Min(ms, SleepSlice);
                Thread.Sleep(step);
                ms -= step;
            }
        }
    }

    /// <summary>Seiten über eine <see cref="UserPageTable"/>; Frames liest und schreibt der Kernel über das HHDM.</summary>
    private sealed class CosmosUserPages : IUserPages, IUserPagesQuery, IUserPagesRange, IUserPagesReserve
    {
        /// <summary>Höchstens so viele Tabellen legt ein Abbilden an (PDPT, PD, PT; die PML4 entsteht mit der Tabelle).</summary>
        private const ulong TablesPerMap = 3;

        private readonly UserPageTable _table;

        public CosmosUserPages(UserPageTable table) => _table = table;

        public UserPageTable Table => _table;

        // V47: Sammeln vor ENOMEM geschieht nicht hier (der Aufrufer hält _memGate, _gate oder StorageLock), sondern im Aufrufer ohne Sperre.
        public ulong AllocateFrame() => UserPageTable.AllocateFrame();

        public void FreeFrame(ulong frame) => UserPageTable.FreeFrame(frame);

        public Span<byte> Frame(ulong frame) => new((void*)(frame + hhdm), (int)AddressSpaceMap.PageSize);

        public bool Map(ulong page, ulong frame, MapAccess access) =>
            access != MapAccess.None && _table.TryMap(page, frame, access == MapAccess.ReadWrite, access == MapAccess.ReadExecute);

        // #735 Review P2-1: wie AllocateFrame (Cosmos aKeepFree) die Kernel-Reserve freihalten, hier für die Tabellen eines Abbildens ohne
        // neuen Frame. Schnappschuss ohne Sperre wie TakeSlot: hält die Reserve von vielen Abbildungen frei, garantiert sie nicht.
        public bool TablesMayGrow
        {
            get
            {
                ulong reserved = UserPageTable.ReservedPages;
                return reserved == 0 || UserPageTable.FreePages >= reserved + TablesPerMap;
            }
        }

        public bool Unmap(ulong page) => _table.Unmap(page) != 0 || !_table.TryTranslate(page, false, out _);

        // N4-S2: ein Abschuss für alle Seiten (Cosmos tlb-shootdown). Frame 0 heißt "war nicht abgebildet"; abgelehnt ist eine Seite
        // nur, wenn sie danach noch abgebildet ist (wie Unmap oben).
        public void UnmapRange(ulong start, int count, Span<bool> gone)
        {
            Span<ulong> frames = stackalloc ulong[count];
            _ = _table.UnmapRange(start, count, frames);
            for (int i = 0; i < count; i++)
            {
                gone[i] = frames[i] != 0 || !_table.TryTranslate(start + (ulong)i * AddressSpaceMap.PageSize, false, out _);
            }
        }

        public bool ProtectRange(ulong start, int count, MapAccess access) =>
            access != MapAccess.None && _table.TryProtectRange(start, count, access == MapAccess.ReadWrite, access == MapAccess.ReadExecute);

        public bool MapsTo(ulong page, ulong frame, bool write) =>
            _table.TryTranslate(page, write, out ulong physical) && (physical & ~(AddressSpaceMap.PageSize - 1)) == frame;

        public void DestroyTable() => _table.Dispose();
    }
}
#endif
