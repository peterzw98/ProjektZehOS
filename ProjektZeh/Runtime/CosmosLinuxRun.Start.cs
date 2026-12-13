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

// L0: Teil von CosmosLinuxRun (Start eines Laufs: run, Paketstart, Startmenue, Vorbereiten und Ausfuehren). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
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

    /// <summary>V26: argv[0] als Pfad im Prozess (relativ zum Start-Arbeitsverzeichnis); null ohne Programmpfad in der Wurzel.</summary>
    private static string? StartPathOf(string[] argv, string? cwd, string? exePath)
    {
        if (exePath == null || argv.Length == 0 || argv[0].Length == 0)
        {
            return null;
        }

        return LinuxPath.Normalize(argv[0][0] == '/' ? argv[0] : (cwd ?? "/") + "/" + argv[0]);
    }

    /// <summary>
    /// Startet das Programm als Vordergrundprogramm der Shell und kehrt sofort zurück. Das Ende meldet der Programmthread selbst
    /// (Statuszeile in der Sitzung, LINUXRUN END im seriellen Protokoll).
    /// </summary>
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

        if (!runs.TryEnter(null))
        {
            Serial("LINUXRUN REFUSED busy");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: " + BusyText("es läuft schon ein Programm"));
        }

        // L1b: Besitzer der /data-Lease dieses Starts (der Running entsteht erst spaeter); FreeRun gibt nur seine frei.
        object dataOwner = new();
        Running? run = null;
        bool started = false;
        try
        {
            if (LinuxDataHold.Needed(root != null, lease != null) && !TryHoldData(dataOwner))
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
                DataOwner = dataOwner,

                // Nur der Programmthread gibt den Laufplatz frei; die Shell wartet nicht auf ihn.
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
            // Ohne Programmthread gibt es niemanden, der den Laufplatz später freigibt.
            if (!started)
            {
                FreeRun(dataOwner);
            }
        }
    }

    /// <summary>
    /// Review 862 Punkt 16: wie <see cref="StartForeground"/> für ein Paketprogramm, aber ohne das Programm zu lesen. Auf dem Aufrufer
    /// (Shell) laufen nur die Abweisungen und das Anhängen der Sitzung; <see cref="LoadPackageAndRun"/> liest die Paketdatei
    /// (Manifestprüfung), hängt das Home ein, lädt und führt aus. Gelingt der Start, gehören <paramref name="lease"/> und der Platz im Register
    /// dem Thread; ein Fehler beim Laden meldet er als Statuszeile der Sitzung (<c>run --pkg: …</c>) und im seriellen Protokoll.
    /// </summary>
    private static ResultErr StartPackageForeground(ProjektZeh.Packages.PackageIndexLease lease, string path, string[] argv, string[] envp,
        HomeGrant? home, SavePlan? save, ShellService shell, ProjektZeh.Packages.PackageService2 packages, string? homeNotice)
    {
        if (shell.HasForeground)
        {
            Serial("LINUXRUN REFUSED session");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: in dieser Sitzung läuft schon ein Programm");
        }

        if (!runs.TryEnter(null))
        {
            Serial("LINUXRUN REFUSED busy");
            return ResultErr.CreateFailure(ResultCode.Failure, "run: " + BusyText("es läuft schon ein Programm"));
        }

        // L1b: Besitzer der /data-Lease dieses Starts (der Running entsteht erst spaeter); FreeRun gibt nur seine frei.
        object dataOwner = new();
        bool started = false;
        try
        {
            // Die Bindung gehört dem Aufrufer, solange der Start scheitert (RunPackage gibt sie dann frei).
            if (!TryHoldData(dataOwner))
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
                DataOwner = dataOwner,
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
                FreeRun(dataOwner);
            }
        }
    }

    /// <summary>Thread von <see cref="StartPackageForeground"/>: Lesen, Home, Laden, Lauf. Besitzt Bindung und den Laufplatz bis zum Start von <see cref="Body"/>.</summary>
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
                // Reihenfolge wie Body: Release (Laufplatz) zuletzt, und auch wenn Dispose wirft.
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
                        FreeRun(run.DataOwner);
                    }
                }
            }
        }
    }

    /// <summary>
    /// N3-F: startet die native App eines Pakets v2 aus dem Startmenü (<c>entry</c> des aktiven, geprüften Bestands) mit demselben Weg wie
    /// <c>run --pkg</c>, aber ohne Terminal: Ausgaben gehen ins serielle Protokoll, Fenster über <paramref name="windows"/> (<c>/dev/zehos</c>).
    /// Auf dem Desktopthread laufen nur die kurzen Prüfungen (belegt, Index, Starteintrag); Aufräumen alter Versionen, Lesen und Laden des ELF
    /// (bei Ladybird viele MiB) macht der Thread des Laufs, damit der Desktop nicht steht. Liefert null oder eine Fehlermeldung für die Statuszeile des Menüs; Fehler
    /// beim Laden meldet der Lauf nur seriell (<c>LINUXRUN FAILED</c>). Es läuft höchstens ein Programm zugleich (wie <c>run</c>).
    /// </summary>
    public static string? StartFromMenu(ProjektZeh.Packages.PackageService2 packages, string packageId, IZehosWindowHost windows, UserSession caller)
    {
        if (!runs.TryEnter(null))
        {
            Serial("LINUXRUN REFUSED busy");
            return BusyText("Es laeuft schon ein Programm; zuerst beenden.");
        }

        // L1b: Besitzer der /data-Lease dieses Starts (der Running entsteht erst spaeter); FreeRun gibt nur seine frei.
        object dataOwner = new();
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
            if (!TryHoldData(dataOwner))
            {
                Serial("LINUXRUN REFUSED data");
                return "/data wird gerade ausgehaengt oder gesperrt; spaeter erneut starten.";
            }

            HomeGrant? home = PrepareHome(lease, "/" + path, caller, out string? notice); // N7-home: hier auf der Hauptschleife, nicht im Startthread

            // Auch der /save-Pfad des Aufrufers hier auf der Hauptschleife: Konto und Einhängezustand ändern sich nur dort. Im Lambda
            // liefe PrepareSave erst im Thread des Laufs, und eine Ausnahme dort ließe den Laufplatz und die Bindung belegt.
            SavePlan? save = PrepareSave(owned, "/" + path, caller);
            // Vor dem Start: danach gehört die Lease dem Lauf, und er belegt schon Speicher.
            notice = JoinNotices(MemoryNotice(owned, "/" + path), notice);
            new Thread(() => LoadAndRun(owned, path, windows, home, save, packages, dataOwner)).Start();
            started = true;
            // Das Programm läuft ohne Home trotzdem; ein Text lässt das Menü offen und zeigt ihn in der Statuszeile (Befund 24).
            return notice;
        }
        finally
        {
            if (!started)
            {
                lease?.Dispose();
                FreeRun(dataOwner);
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
    /// N3-F: Thread eines Menüstarts. Besitzt <paramref name="lease"/> und den Laufplatz; beides gibt bei einem Fehler vor dem Start
    /// dieser Thread frei, nach dem Start der Lauf selbst (<see cref="Body"/>).
    /// </summary>
    private static void LoadAndRun(ProjektZeh.Packages.PackageIndexLease lease, string path, IZehosWindowHost windows, HomeGrant? home,
        SavePlan? save, ProjektZeh.Packages.PackageService2 packages, object dataOwner)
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
                DataOwner = dataOwner,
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
                FreeRun(dataOwner);
            }
        }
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

    /// <summary>Lädt und startet das Programm und wartet auf sein Ende, höchstens <paramref name="timeoutSeconds"/> Sekunden.</summary>
    /// <param name="root">Prozesswurzel (Kernelpfad, wird bei Bedarf angelegt) oder null für ein leeres Dateisystem im Arbeitsspeicher.</param>
    /// <param name="cwd">Arbeitsverzeichnis im Prozess (absolut, wird angelegt) oder null für "/".</param>
    public static Outcome Run(byte[] elf, string[] argv, string[] envp, ITextOutput output, int timeoutSeconds, ByteSink? mirror = null,
        string? root = null, string? cwd = null, string? exePath = null, ILinuxFileStore? store = null, IDisposable? lease = null,
        HomeGrant? home = null, SavePlan? save = null)
    {
        // Run übernimmt die Bindung immer, auch wenn schon ein Programm läuft (Review B2, P2): Der Aufrufer hat sie abgegeben.
        if (!runs.TryEnter(lease))
        {
            return new Outcome(false, string.Empty, BusyText("es läuft schon ein Programm"));
        }

        // L1b: Besitzer der /data-Lease dieses Starts (der Running entsteht erst spaeter); FreeRun gibt nur seine frei.
        object dataOwner = new();
        Running? run = null;
        try
        {
            if (LinuxDataHold.Needed(root != null, lease != null) && !TryHoldData(dataOwner))
            {
                return new Outcome(false, string.Empty, "/data wird gerade ausgehaengt oder gesperrt");
            }

            ReserveKernelPages();
            if (!Prepare(elf, argv, envp, root, store, out UserImage? image, out string why))
            {
                return new Outcome(false, string.Empty, why);
            }

            var started = new Running(new TerminalDescriptor(output) { Mirror = mirror }) { Root = root, Store = store, Lease = lease, Home = home, SavePlan = save, Envp = envp, StartCwd = cwd, ExePath = exePath, StartPath = StartPathOf(argv, cwd, exePath), DataOwner = dataOwner };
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
            Release(run, dataOwner);

            // Ohne Lauf (Prepare gescheitert, schon belegt) gibt niemand sonst die Bindung frei.
            if (run == null)
            {
                lease?.Dispose();
            }
        }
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
            // L1a: ab hier finden die Handler den Lauf über den Thread. Ohne Eintrag liefe das Programm mit ENOSYS auf jedem Aufruf.
            if (!runs.Publish(run))
            {
                run.Error = "kein Eintrag im Laufregister frei";
                return;
            }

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
            runs.Unpublish(run);
            if (bound)
            {
                UserPageTable.UnbindCurrentThread();
            }

            process.Destroy();
        }
    }
}
#endif
