using System;
using System.Diagnostics;
using ProjektZeh.Runtime;
using ProjektZeh.Installer;
using ProjektZeh.Update;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.SystemServices;
using ProjektZeh.Shared;
using ProjektZeh.Security;
using ProjektZeh.Scheduling;
using ProjektZeh.Messaging;
using ProjektZeh.Network;
using ProjektZeh.Packages;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.FileSystem;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Storage;
#if !ZEHOS_RECOVERY
using Cosmos.Kernel.System.Threading;
#endif
using Cosmos.Kernel.System.Timers;
using Sys = Cosmos.Kernel.System;

namespace ProjektZeh;

public sealed class Kernel : Sys.Kernel
{
    private readonly CosmosStorageService storage = new();
#if ZEHOS_ROOT_MIGRATION
    // Etappe 4.5: jeder Schreiber auf /data nimmt einen Lease, damit system migrate die Quelle exklusiv sperren kann.
    private static readonly Func<IDisposable?>? DataWrites = AppStorageGate.TryBeginWrite;
    private static readonly Func<IDisposable?>? DataPackageWrites = () => AppStorageGate.TryBeginWrite("Paketinstallation");
#else
    // Ohne Flag bleiben beide null: die Dienste verhalten sich wie vor 4.5.
    private static Func<IDisposable?>? DataWrites => null;
    private static Func<IDisposable?>? DataPackageWrites => null;
#endif
#if ZEHOS_ROOT_PROFILE
    // Etappe 7b: im Root-Profil haelt eine eigene Sperre alle Root-Schreiber zwischen Aushaengen und Energieaktion an.
    private Func<IDisposable?>? SourceWrites => systemPaths.Profile == PathProfile.Root ? AppStorageGate.TryBeginRootWrite : DataWrites;
    private Func<IDisposable?>? PackageWrites => systemPaths.Profile == PathProfile.Root
        ? () => AppStorageGate.TryBeginRootWrite("Paketinstallation") : DataPackageWrites;
#else
    private static Func<IDisposable?>? SourceWrites => DataWrites;
    private static Func<IDisposable?>? PackageWrites => DataPackageWrites;
#endif
    private readonly ConsoleTextOutput output = new();
    // Entsteht erst in InitializeServices, weil die Shell Konten, Pakete und das Pfadprofil braucht.
    private InteractiveSession interactive = null!;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly SystemLog systemLog;
    private readonly CosmosSystemFiles systemFiles;
    private bool startDesktop;
    private static UpdateVersion CurrentVersion
    {
        get
        {
            var version = typeof(Kernel).Assembly.GetName().Version!;
            return new UpdateVersion(version.Major, version.Minor, version.Build);
        }
    }
    // Etappe 4.3: das Pfadprofil wird einmal beim Boot gewaehlt (InitializeServices); Konten, Pakete und Updates haengen davon ab
    // und entstehen deshalb erst dort, nicht als Feldinitialisierer vor jeder Plattenpruefung.
    private SystemPaths systemPaths = SystemPaths.Legacy;
    // Einzige Stelle, die -p:ZehOSGptInstaller abbildet; der getestete Installercode bekommt nur den bool.
#if ZEHOS_GPT_INSTALLER
    private const bool GptInstaller = true;
#else
    private const bool GptInstaller = false;
#endif
#if ZEHOS_INSTALLER
    private readonly IInstallService installer;
#else
    private UpdateController updates = null!;
#endif
    private AccountService accounts = null!;
#if ZEHOS_ROOT_PROFILE
    // Etappe 4.3: Ergebnis der Profilwahl; RootVolume nur im schreibbaren Root-Fall (s_state beim Herunterfahren).
    private CosmosLayoutSelection? layout;
    // Etappe 7b: eine Instanz, damit ein gescheitertes Reopen (Root schreibgesperrt) bis zum naechsten Versuch erhalten bleibt.
    private RootPowerSequence? rootPower;
#endif
    private PackageStore packages = null!;
    // Paketbestand v2 (N3-B1) im selben Ordner unter v2/; eine Instanz fuer alle Shells, damit Auftraege sich ausschliessen.
    private PackageStore2 packageStore2 = null!;
    private PackageService2 packages2 = null!;
    private static bool SecurityRecovery =>
#if ZEHOS_SECURITY_RECOVERY
        true;
#else
        false;
#endif
    private readonly BackgroundTaskService tasks = new();
    // Kennwortbaustein (SK): dieselbe Instanz nutzen alle Shells; Energieaktionen warten, solange er rechnet.
    private readonly PasswordJobs passwordJobs = PasswordJobs.Shared;
    // Einstellungen der Oberflaeche im Hintergrund speichern (#1156); eigener Worker, damit keine Kennwortoperation davor wartet.
    private static readonly DedicatedWorker settingsWorker = new();
    private readonly DeferredSave settingsSave = new(settingsWorker.Post);
    // Dateiauftraege (#926) getrennt von tasks: net, pkg und messages duerfen einem ls keinen Platz nehmen. Klasse Normal, weil ein
    // verdraengter Worker die Speicher-Sperre haelt. Installer und Recovery bleiben synchron (null), dort haengt nichts an Threads.
    private readonly BackgroundTaskService? fileTasks = CreateFileTasks();
    private static BackgroundTaskService? CreateFileTasks() =>
#if ZEHOS_INSTALLER || ZEHOS_RECOVERY
        null;
#else
        new(body => ThreadStarter.TryStart(body, background: true, threadClass: ThreadClass.Normal, placement: ThreadPlacement.Workers));
#endif
    private readonly CosmosNetworkService networkService = new();
    // AUD-2: besteht in jedem Bau, damit Shell und Desktop ihn bekommen können; gestartet wird er in Run (nicht im Recovery-Build).
    private readonly Audio.AudioService audio = new(new Audio.AudioMixer(), new Audio.CosmosAudioOutput());
    private readonly NetworkAutoConfiguration automaticNetwork;
    private CosmosClassScheduler scheduler = null!;
    private readonly MessageDemoService messages;
    private UserSession desktopIdentity = null!;
    // Gespeicherte Netzwerkwahl (Bedienbarkeit S0, Inhalt S3); entsteht mit den Konten, die Automatik liest sie verzoegert.
    private NetworkPreferences? networkPreferences;

    public Kernel()
    {
        messages = new MessageDemoService(tasks);
        systemLog = new SystemLog(128, GetElapsedMilliseconds, new SerialLogSink());
        // Lange Warte- oder Haltezeiten der Speicher-Sperre nur seriell melden: das Protokoll selbst schreibt keine Datei.
        ProjektZeh.Graphics.FrameProfile.Report = text => Cosmos.Kernel.System.Diagnostics.Log.WriteString(text + "\n");
        StorageLock.Report = text => Cosmos.Kernel.System.Diagnostics.Log.WriteString("STORAGE " + text + "\n");
        ProjektZeh.Input.AppInputBuffer.Report = text => Cosmos.Kernel.System.Diagnostics.Log.WriteString(text + "\n");
        systemFiles = new CosmosSystemFiles(VersionText, GetElapsedMilliseconds, systemLog);
        automaticNetwork = new(networkService, tasks,
            text => Cosmos.Kernel.System.Diagnostics.Log.WriteString("NET " + text + "\n"), () => networkPreferences?.Settings ?? new());
#if ZEHOS_INSTALLER
        installer = new CosmosInstallService(CurrentVersion.ToString(), () =>
        {
            var prepared = PreparePowerAction();
            if (!prepared.IsOK()) return prepared;
            Sys.Power.Reboot();
            return ResultErr.CreateSuccess();
        // shortcut: Installer-ISOs waehlen kein Root-Profil (4.3), daher fest Legacy; erst bei einem Installer im Root-Profil auf systemPaths umstellen.
        }, GptInstaller, SystemPaths.Legacy.InstallMount);
#endif
    }

    /// <summary>
    /// Baut die profilabhaengigen Dienste genau einmal beim Boot, vor dem ersten Zugriff im Storage-Schritt (Etappe 4.3).
    /// Reihenfolge wie frueher im Konstruktor: Updates, Konten, Pakete, dann Sitzung und Shell.
    /// </summary>
    private void InitializeServices(SystemPaths paths, CpuTopology topology)
    {
        systemPaths = paths;
#if !ZEHOS_INSTALLER
        // Root-Profil (Spec 7b §1): Konfiguration unter /etc/zehos, ESP-Sync vor der Erfolgsmeldung, kein Offline-Kernel aus Systembereichen.
        bool rootProfile = systemPaths.Profile == PathProfile.Root;
        updates = new(CurrentVersion, endpoint => new CosmosHttpUpdateSource(endpoint),
            new FileUpdateTarget(systemPaths.UpdateRoot, CosmosDirectoryEntryLimit.ForDirectory, SourceWrites, rootProfile ? PersistUpdateRoot : null,
                rootProfile ? CosmosPathGuard.For(systemPaths.UpdateRoot) : null,
                rootProfile ? () => StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.UpdateRoot, out _)) : null,
                slots: true, runningSlot: CosmosBootOptions.Current.Slot, runningVersion: CurrentVersion.ToString()),
            systemPaths.AdminRoot, CosmosDirectoryEntryLimit.ForDirectory, SourceWrites, systemPaths.UpdateConfigPath,
            rootProfile ? [systemPaths.UpdateRoot, systemPaths.SecurityDirectory, "/var/lib/zehos"] : null);
#endif
        // /data ist FAT: Vergleich ohne Gross-/Kleinschreibung; der Waechter sperrt Symlinks und fremde Mounts (Etappe 3).
        accounts = new(systemPaths.AdminRoot, new PasswordHasher(CosmosSaltSource.Fill), systemPaths.Comparison,
            CosmosPathGuard.For(systemPaths.AdminRoot), CosmosDirectoryEntryLimit.ForDirectory, systemPaths.SecurityDirectory, SourceWrites)
        {
            MutationBlockedReason = MutationBlockedReason,
            RenameBlockedReason = RenameBlockedReason,
            MountBelow = MountBelow,
        };
        // Die Ersteinrichtung setzt ein tatsaechlich eingebundenes /data voraus (nicht nur eine fehlende Datei).
        accounts.IsDataMounted = () => StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.AdminRoot, out _));
        networkPreferences = new(accounts);
        // Unter einem .zehos-Verzeichnis, das der normale Dateidienst nicht freigibt; nur PackageStore schreibt dort.
        var packageTrust = PackageTrust.FromBuild();
        packages = new(systemPaths.PackagesDirectory, packageTrust, CurrentVersion, PackageWrites);
        packageStore2 = new(systemPaths.PackagesDirectory, packageTrust, CurrentVersion, PackageWrites);
        string packageRoot = systemPaths.PackagesDirectory;
        packages2 = new(packageRoot, packageStore2, packageTrust, () =>
        {
            var space = CosmosSystemInfo.DiskSpace(packageRoot);
            return space.IsOK() ? ResultObjectFactory.CreateSuccess(space.Value.AvailableBytes) : ResultObjectFactory.CreateFailure<long>(space.Status);
        }, PackageWrites);
        desktopIdentity = accounts.CreateSession();
#if ZEHOS_PACKAGES
        // Etappe 13.4: App-Speicher mit demselben Waechter wie die Kontendatei.
        Storage.AppSave.AppSaveEnvironment.PathGuard = CosmosPathGuard.For(systemPaths.AdminRoot);
        Storage.AppSave.AppSaveEnvironment.DiskSpace = CosmosSystemInfo.DiskSpace;
        Storage.AppSave.AppSaveEnvironment.Comparison = systemPaths.Comparison;
        // N5-B: native Laeufe mit capability=storage haengen denselben Ordner als /save ein.
        Storage.AppSave.AppSaveEnvironment.RootPathFor = SaveRootPathFor;
        Storage.AppSave.AppSaveEnvironment.CreateRootAt = CreateSaveRoot;
#endif
#if ZEHOS_LINUX_RUN
        // N7-home: Paketlaeufe mit capability=files haengen ~/.<id> und ~/Downloads des angemeldeten Kontos ein.
        Processes.LinuxHome.Prepare = PrepareLinuxHome;
        Processes.LinuxHome.Adopt = AdoptLinuxHome;
        Processes.LinuxHome.Revoke = (folder, name) =>
            accounts.Access.Revoke(folder, folder + System.IO.Path.DirectorySeparatorChar + name.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Processes.LinuxHome.PollRevocations = ProcessLinuxRevocations;
#endif
        // disk unmount: erst speichern, was noch vorgemerkt ist; scheitert das, bleibt /data eingehaengt und laesst sich aufraeumen.
        storage.BeforeUnmount = SaveRevocationsBeforeUnmount;
        FileService CreateDesktopFiles() => new(desktopIdentity.HomeDirectory ?? systemPaths.StartDirectory, access: accounts.Access, session: desktopIdentity,
            diskSpace: CosmosSystemInfo.DiskSpace, directoryEntryLimit: CosmosDirectoryEntryLimit.ForDirectory,
            virtualSource: systemFiles.Produce, isRegularFile: CosmosSystemFiles.IsRegularFile);
        var systemInfo = new CosmosSystemInfo(storage, VersionText, topology);
        interactive = new InteractiveSession(CreateShell(desktopIdentity), () => CreateTerminalShell(desktopIdentity), CreateDesktopFiles,
            output, GetElapsedMilliseconds, systemLog, accounts, desktopIdentity, systemInfo.Sections,
            ListNativeApplications, () => networkService.Status, fileTasks, audio
#if !ZEHOS_INSTALLER && !ZEHOS_RECOVERY
            // Muenzwurf am Anmeldebildschirm: nur im Standardbau (Recovery und Installer bekommen keinen Weg zum Ausschalten).
            , () => Power.ShutdownNow(new DiscardOutput()), CosmosSaltSource.Fill
#endif
#if !ZEHOS_INSTALLER
            // Benannt, weil davor je nach Bau optionale Parameter entfallen; der Installer hat keine Einstellungsseiten.
            , settings: CreateSettingsServices(CreateDesktopFiles, systemInfo)
#endif
            , deferredSave: settingsSave
            );
    }

#if !ZEHOS_INSTALLER
    /// <summary>
    /// Dienste der Einstellungsseiten (Bedienbarkeit S0, SE10): dieselben Instanzen wie in CreateShell, fuer das Desktopkonto.
    /// Im Installer gibt es keine; Recovery und Sicherheits-Recovery bekommen keinen Laufwerksdienst (SE3), ohne ZEHOS_PACKAGES kein „Apps“.
    /// </summary>
    private Apps.Settings.SettingsServices CreateSettingsServices(Func<FileService> createFiles, CosmosSystemInfo systemInfo)
    {
        var identity = desktopIdentity;
        return new()
        {
            Accounts = accounts,
            Actor = identity,
            Authorize = command => accounts.Authorize(identity, command),
            Tasks = tasks,
            Passwords = passwordJobs,
            Version = VersionText,
            SystemLines = systemInfo.SystemLines,
            Network = networkService,
            NetworkPreferences = networkPreferences,
#if !ZEHOS_RECOVERY
            Storage = SecurityRecovery ? null : storage,
#endif
            StorageChanged = OnStorageChanged,
            DiskSpace = CosmosSystemInfo.DiskSpace,
#if ZEHOS_PACKAGES
            Packages = new PackageOperations(packages, packages2, OpenPackageSource, LinuxRun),
#endif
            Updates = updates,
            CreateFiles = createFiles,
            FileTasks = fileTasks,
        };
    }
#endif

#if ZEHOS_PACKAGES
    private const bool LinuxRun =
#if ZEHOS_LINUX_RUN
        true;
#else
        false;
#endif
#endif

    /// <summary>Nach jedem Laufwerkswechsel (disk mount/use/init/unmount und Seite „Speicher“): Konten und Netzwerkwahl neu lesen.</summary>
    private void OnStorageChanged()
    {
        accounts.SetupBlockedReason = null;
        accounts.Load();
        networkPreferences?.Load();
        ReportRenameNotice();
        ReconcilePackages();
        systemLog.Information("Storage", "Laufwerksaenderung abgeschlossen.");
    }

#if ZEHOS_PACKAGES
    /// <summary>Die eingestellte Paketquelle (pkg source) als HTTPS-Quelle, wie pkg ohne Verzeichnisangabe.</summary>
    private ResultObject<IPackageSource> OpenPackageSource()
    {
        var url = packages.ReadSource();
        return url.IsOK() ? ResultObjectFactory.CreateSuccess<IPackageSource>(new CosmosHttpsPackageSource(url.Value!))
            : ResultObjectFactory.CreateFailure<IPackageSource>(url.Status);
    }
#endif

    private PowerShellCommands? powerCommands;
    private PowerShellCommands Power => powerCommands ??=
        new(PreparePowerAction, Sys.Power.Reboot, Sys.Power.Shutdown, RestoreAfterPowerAction);

    private sealed class DiscardOutput : ITextOutput
    {
        public void WriteLine(string text) { }
        public void Clear() { }
    }

    /// <summary>
    /// N3-F: Startmenüeinträge nativer Apps aus dem aktiven Bestand v2 (Pakete mit <c>entry</c>). Gestartet wird wie <c>run --pkg</c>
    /// (<see cref="Runtime.CosmosLinuxRun.StartFromMenu"/>); ein Fehler des Index lässt nur diese Einträge weg.
    /// </summary>
#if !ZEHOS_LINUX_RUN
    // Ohne Linux-Lauf (-p:ZehOSLinuxRun=false, Recovery, Installer) gibt es keinen Prozessstart für native Apps.
    private static Apps.ExternalApplication[] ListNativeApplications() => [];
#else
    private string? nativeMenuError;

    private Apps.ExternalApplication[] ListNativeApplications()
    {
        var index = packages2.CurrentIndex();
        if (!index.IsOK())
        {
            var reason = index.Status.ToString();
            // N5-H: Ohne gültigen Index v2 zeigt das Menü die Pakete v1 weiter; die Meldung nennt den Grund.
            if (nativeMenuError != reason)
            {
                nativeMenuError = reason;
                systemLog.Error("Packages", "Startmenue: Index v2 unbrauchbar, nur Pakete v1 (" + reason + ")");
            }
            return [];
        }
        nativeMenuError = null;
        var desktop = desktopIdentity; // Das Menue startet fuer das Desktopkonto, nicht fuer ein Terminal (Astra-Review #862, Befund 1).
        var apps = new System.Collections.Generic.List<Apps.ExternalApplication>();
        foreach (var package in index.Value!.Packages)
        {
            if (package.Manifest.Entry == null) continue;
            string id = package.Manifest.Id;
            apps.Add(new(id, package.Manifest.Name ?? id, _ => null, windows => Runtime.CosmosLinuxRun.StartFromMenu(packages2, id, windows, desktop)));
        }
        return [.. apps];
    }
#endif

    /// <summary>
    /// #1032: Umbenennen nur ohne laufendes Linux-Programm (es haelt /data und eingehaengte Ordner im alten Benutzerverzeichnis) und ohne
    /// offenen Dateiauftrag (er arbeitet mit Pfaden von vorher). Beide starten nur auf der Hauptschleife, auf der auch diese Pruefung laeuft.
    /// </summary>
    private string? RenameBlockedReason()
    {
#if ZEHOS_LINUX_RUN
        if (CosmosLinuxRun.DataHeld) return "Ein Linux-Programm laeuft.";
#endif
        if (fileTasks != null)
            foreach (var task in fileTasks.Snapshot())
                if (task.State is BackgroundTaskState.Ready or BackgroundTaskState.Running or BackgroundTaskState.Waiting)
                    return "Ein Dateiauftrag laeuft (" + task.Name + ").";
        return null;
    }

    /// <summary>
    /// Review #1032 P2 (b): erster Mountpunkt auf oder unter <paramref name="folder"/>, sonst null. Ohne Ruecksicht auf
    /// Gross-/Kleinschreibung (FAT unter /data), im Zweifel also eher gesperrt. Cosmos ersetzt das Array bei Mountaenderungen.
    /// </summary>
    /// <summary>Review #1032 P2: offene Vormerkung eines Umbenennens nach dem Laden als Fehler protokollieren (Text fuer die Konsole).</summary>
    private string? ReportRenameNotice()
    {
        string? notice = accounts.RenameNotice;
        if (notice != null) systemLog.Error("Accounts", notice);
        return notice;
    }

    private static string? MountBelow(string folder) => StorageLock.Run(() =>
    {
        var mounts = VfsManager.Mounts;
        for (int index = 0; index < mounts.Count; index++)
        {
            string point = mounts[index].MountPoint;
            if (string.Equals(point, folder, StringComparison.OrdinalIgnoreCase) ||
                point.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                return point;
        }
        return (string?)null;
    });

    /// <summary>
    /// Sperrgrund vor jeder Kontenmutation (7a): mit Profilwahl zuerst deren Grund, der fuer die ganze Sitzung gilt
    /// (nicht ruecksetzbar), sonst die Identitaet des aktuell als /data eingehaengten Volumes.
    /// </summary>
    private string? MutationBlockedReason()
    {
#if ZEHOS_ROOT_PROFILE
        if (layout?.Decision.BlockedReason is { } blocked) return blocked;
#endif
        return CosmosInstalledIdentity.MutationBlockedReason();
    }

#if ZEHOS_ROOT_PROFILE
    /// <summary>Ein Root-Marker fresh wird nach dem ersten erfolgreichen Speichern der Konten auf ready gesetzt (Spec Abschnitt 2).</summary>
    private void ApplyLayout()
    {
        if (layout is null) return;
        if (!layout.Decision.MarkReadyOnSave || layout.RootVolume is not { } volume) return;
        bool marked = false;
        accounts.Saved = () =>
        {
            if (marked) return;
            var result = CosmosLayoutProfile.MarkReady(layout.DiskGuid, volume);
            if (result.IsOK()) marked = true;
            else systemLog.Error("Storage", result.Message);
        };
    }

#endif
    /// <summary>Neue Terminals starten als angemeldeter Desktopbenutzer, behalten danach aber ihre eigene Identitaet.</summary>
    private ShellService CreateTerminalShell(UserSession desktopIdentity)
    {
        var identity = accounts.CreateSession();
        identity.LoginAs(desktopIdentity);
        return CreateShell(identity);
    }

#if ZEHOS_PACKAGES
    /// <summary>
    /// Etappe 13.4: /save einer App fuer das angemeldete Konto der Sitzung (Menue: Desktopkonto, run: Konto des Terminals), nur mit eingebundenem /data. Der Ordner wird bei
    /// Bedarf ueber einen Dateidienst ohne Rechteverwaltung mit Waechter angelegt; ohne ihn laeuft die App ohne Speichern.
    /// </summary>
    private string? SaveRootPathFor(UserSession session, string packageId)
    {
        if (!accounts.IsDataMounted() || session.UserId is not { } user) return null;
        var path = systemPaths.AppState(packageId, user);
        return path.IsOK() ? path.Value : null;
    }

    // Laeuft auf dem Worker nach VerifyOnce; der Pfad kommt vom Aufrufer.
    private string? CreateSaveRoot(string packageId, string path)
    {
        // #210 (ebenenweise anlegen) mit dem Profilpfad aus 4.3; im Root-Profil liegt der App-Zustand unter /var/lib/zehos/apps.
        var created = Storage.AppSave.AppSaveEnvironment.CreateRoot(new FileService(systemPaths.AdminRoot, pathGuard: CosmosPathGuard.For(systemPaths.AdminRoot), tryBeginWrite: SourceWrites),
            systemPaths.AdminRoot, path);
        if (!created.IsOK())
        {
            systemLog.Error("Apps", "App-Speicher fuer " + packageId + " nicht angelegt: " + created.Message);
            return null;
        }
        return path;
    }

#endif
#if ZEHOS_LINUX_RUN
    /// <summary>
    /// N7-home: Home eines Paketlaufs fuer das angemeldete Konto der Sitzung des Aufrufers (Astra-Review #862, Befund 1: bei <c>run --pkg</c>
    /// die Shell-Sitzung des Terminals, im Menue der Desktop), nur mit eingebundenem /data (wie /save). Legt jeden Ordner aus
    /// <paramref name="folders"/> unter dem Home ueber den Dateidienst an (Rechteeintrag des Kontos, damit der Dateimanager ihn zeigt und
    /// AuthorizeProcessRoot ihn als eigen erkennt) und prueft ihn wie eine Prozesswurzel: Das Programm schreibt darin ohne eigene Rechtepruefung.
    /// Laeuft auf der Hauptschleife vor dem Start (Menue, Shell), liest also UserId und HomeDirectory dort, wo Login und Logout sie schreiben.
    /// </summary>
    private ResultObject<Processes.LinuxHomeAccount> PrepareLinuxHome(UserSession session, string[] folders)
    {
        if (!accounts.IsDataMounted() || session.UserId is not { } userId || session.UserName is not { } name || session.HomeDirectory is not { } home)
            return ResultObjectFactory.CreateFailure<Processes.LinuxHomeAccount>(ResultCode.Failure, "kein angemeldetes Konto oder /data nicht eingebunden");
        if (!Processes.LinuxHome.IsValidName(name))
            return ResultObjectFactory.CreateFailure<Processes.LinuxHomeAccount>(ResultCode.InvalidArgument, "Kontoname taugt nicht als Pfad");
        home = home.TrimEnd('/');
        var files = new FileService(home, access: accounts.Access, session: session,
            diskSpace: CosmosSystemInfo.DiskSpace, directoryEntryLimit: CosmosDirectoryEntryLimit.ForDirectory);
        foreach (string folder in folders)
        {
            string path = home + "/" + folder;
            var created = files.CreateDirectory(path);
            if (!created.IsOK())
                return ResultObjectFactory.CreateFailure<Processes.LinuxHomeAccount>(created.Code, path + ": " + created.Message);
            // Mit Zuordnung (Review #862, Befund 21): holt in ~/Downloads nach, was ein früherer Lauf hinterlassen hat, etwa nach einem
            // Logout vor dessen Ende. Das Profil bleibt ohne Zuordnung (LinuxHome.AdoptsEntries).
            var allowed = Processes.LinuxHome.AdoptsEntries(folder) ? files.AuthorizeProcessRoot(path, out _) : files.AuthorizeProcessRoot(path);
            if (!allowed.IsOK())
                return ResultObjectFactory.CreateFailure<Processes.LinuxHomeAccount>(allowed.Code, allowed.Message);
        }

        return ResultObjectFactory.CreateSuccess(new Processes.LinuxHomeAccount(name, home, systemPaths.Comparison, session, userId));
    }

    /// <summary>
    /// Review #862, Befund 21: Nach einem Paketlauf mit Home die Eintraege, die das Programm in den Ordnern hinterlassen hat, dem Konto
    /// zuordnen. Das Programm schreibt an der Rechteverwaltung vorbei; ohne Zuordnung zeigt der Dateimanager Downloads nicht, und der
    /// Benutzer kann sie weder oeffnen noch loeschen. Nur, wenn die Sitzung des Starts noch als dasselbe Konto angemeldet ist (sonst beim naechsten Start in
    /// PrepareLinuxHome); laeuft auf der Hauptschleife wie Login und Logout.
    /// </summary>
    private void AdoptLinuxHome(Processes.LinuxHomeAccount account, string[] folders)
    {
        if (!accounts.IsDataMounted() || !Processes.LinuxHome.StillLoggedIn(account)) return;
        var files = new FileService(account.Directory, access: accounts.Access, session: account.Session,
            diskSpace: CosmosSystemInfo.DiskSpace, directoryEntryLimit: CosmosDirectoryEntryLimit.ForDirectory);
        for (int i = 0; i < folders.Length; i++)
        {
            string folder = folders[i];
            if (!Processes.LinuxHome.AdoptsEntries(folder)) continue;
            var allowed = files.AuthorizeProcessRoot(account.Directory + "/" + folder, out int adopted);
            if (adopted > 0) systemLog.Information("Storage", $"{adopted} neue Eintraege in {folder} dem Konto {account.Name} zugeordnet.");
            else if (!allowed.IsOK()) systemLog.Error("Storage", $"Eintraege in {folder} nicht zugeordnet: {allowed.Message}");
            else if (adopted < 0) systemLog.Error("Storage", $"Eintraege in {folder} noch nicht zugeordnet: Rechte nicht speicherbar oder /data gesperrt; naechster Start holt es nach.");
        }
    }

    // Befund 6 (Nachreview): frühestens alle 500 ms, nach einem Fehler erst nach 5 s wieder; die Hauptschleife soll nicht von
    // Plattenarbeit leben. revocationFailureLogged hält die Fehlerzeile auf eine je Störung.
#if !ZEHOS_REVOKE_PROBE_NOPOLL
    private long revocationNextMs;
    private bool revocationFailureLogged;
#endif

    /// <summary>
    /// Befund 6 (Nachreview): Verarbeitet die Rücknahmen, die Programmthreads vorgemerkt haben (<c>FileAccessControl.Revoke</c>): auch
    /// während das Programm läuft und unabhängig von der angemeldeten Sitzung (der Kernel nimmt zurück, kein Benutzer). Bis zum erfolgreichen
    /// Speichern sperrt <c>Check</c> die betroffenen Pfade für alle außer dem Eigentümer; ohne /data oder bei nicht bereiter Verwaltung
    /// bleibt die Menge unberührt. Ein Neustart verliert sie; bis dahin gilt die Sperre.
    /// </summary>
    private void ProcessLinuxRevocations()
    {
#if ZEHOS_REVOKE_PROBE_NOPOLL
        return; // Nachweisbau: nur Energieaktion und disk unmount speichern (scripts/test-linux-home-revoke-guest.py)
#else
        var access = accounts.Access;
        if (!access.HasPendingRevocations) return;
        long now = GetElapsedMilliseconds();
        if (now < revocationNextMs) return;
        revocationNextMs = now + 500;
        if (!access.IsReady || !accounts.IsDataMounted()) return;
        var result = access.ProcessPendingRevocations(out int changed);
        if (!result.IsOK())
        {
            revocationNextMs = now + 5000;
            if (!revocationFailureLogged) systemLog.Error("Storage", $"Freigaben ersetzter Downloads nicht gespeichert (bis dahin gesperrt, neuer Versuch in 5 s): {result.Message}");
            revocationFailureLogged = true;
            return;
        }

        revocationFailureLogged = false;
        if (changed > 0) systemLog.Information("Storage", $"{changed} Rechteeintraege in Downloads zurueckgenommen (vom Programm entfernt oder ersetzt).");
#endif
    }

#endif
    /// <summary>
    /// disk unmount: erst speichern, was noch vorgemerkt oder nach rm, mv oder cp ungesichert ist; scheitert das, bleibt /data eingehaengt
    /// und laesst sich aufraeumen. Die Protokollzeile belegt in der Gastprobe, dass dieser Weg gespeichert hat (Review #862, Befund 3).
    /// </summary>
    private ResultErr SaveRevocationsBeforeUnmount()
    {
#if ZEHOS_REVOKE_PROBE_NOSAVE
        return ResultErr.CreateSuccess(); // Positivkontrolle: Vormerkung geht beim Neustart verloren, die Gastprobe muss scheitern
#else
        bool pending = accounts.Access.HasPendingRevocations;
        var saved = accounts.Access.SavePendingRevocations(accounts.IsDataMounted(), required: false);
        if (pending && saved.IsOK() && !accounts.Access.HasPendingRevocations)
            systemLog.Information("Storage", "Ruecknahmen in Downloads vor dem Aushaengen gespeichert.");
        return saved;
#endif
    }

    // Nach jedem Einbinden, beim Boot wie bei disk mount: halbe Installationen abschliessen oder entfernen.
    private void ReconcilePackages()
    {
        var reconciled = packages.Reconcile();
        if (!reconciled.IsOK()) systemLog.Error("Packages", reconciled.Message);
        // v2 ueber den Dienst (N3-B3): Reconcile laesst Versionen liegen, die noch laufende Paketprozesse gebunden haben, und baut
        // danach den Index aus dem gueltigen active2 neu; ohne Daten-/Rootlaufwerk ist der Bestand leer.
        var reconciled2 = packages2.Reconcile();
        if (!reconciled2.IsOK()) systemLog.Error("Packages", reconciled2.Message);
    }

    private static string VersionText =>
        $"ZehOS {typeof(Kernel).Assembly.GetName().Version}+{BuildInfo.Commit}{ManifestSignature.BuildLabel}; Cosmos {typeof(Sys.Kernel).Assembly.GetName().Version}";

    private ShellService CreateShell(UserSession identity)
    {
        var files = new FileService(identity.HomeDirectory ?? systemPaths.StartDirectory, access: accounts.Access, session: identity,
            diskSpace: CosmosSystemInfo.DiskSpace, directoryEntryLimit: CosmosDirectoryEntryLimit.ForDirectory,
            virtualSource: systemFiles.Produce, isRegularFile: CosmosSystemFiles.IsRegularFile)
        {
            TryBeginCopy = () => AppStorageGate.TryBeginCopy(systemPaths.Profile == PathProfile.Root),
        };
        var network = new NetworkShellCommands(networkService, tasks, () => accounts.IsAdmin(identity),
            text => Cosmos.Kernel.System.Diagnostics.Log.WriteString("NET " + text + "\n"), () => identity.Generation);
        var packageCommands = new PackageShellCommands(packages, packages2, url => new CosmosHttpsPackageSource(url), path => files.IsVirtualPath(path)
                ? ResultObjectFactory.CreateFailure<string>(ResultCode.InvalidArgument, "cause='VirtualSource' message='Pakete nur aus normalen Verzeichnissen installieren.'")
                : files.ResolvePath(path), tasks,
            () => accounts.IsAdmin(identity), text => Cosmos.Kernel.System.Diagnostics.Log.WriteString("PKG " + text + "\n"), () => identity.Generation);
#if ZEHOS_ROOT_MIGRATION
        var migration = new MigrationShellCommands(new CosmosMigrationService(storage), tasks, () => accounts.IsAdmin(identity),
            () => systemPaths.Profile == PathProfile.Legacy, () => identity.Generation, text => Cosmos.Kernel.System.Diagnostics.Log.WriteString("MIGRATE " + text + "\n"));
#endif
        ShellService? shell = null;
        shell = new ShellService(
        [
            .. new FileShellCommands(files).Commands,
#if ZEHOS_INSTALLER
            // Das Live-Installationsmedium startet ohne Kontendatei in einer lokalen Einrichtungssitzung.
#if ZEHOS_GPT_GUEST_PROBE
            .. new SetupShellCommands(installer, () => true, GptInstaller,
                text => Cosmos.Kernel.System.Diagnostics.Log.WriteString("GPT_TEST " + text + "\n")).Commands,
#else
            .. new SetupShellCommands(installer, () => true, GptInstaller).Commands,
#endif
#else
            .. new UpdateShellCommands(updates, () => accounts.IsAdmin(identity)).Commands,
#endif
#if ZEHOS_INSTALLER && !ZEHOS_GPT_GUEST_PROBE
            // Installer: ohne Konto nur disk unmount (Test: StorageShellCommandsTests); alle anderen disk-Unterbefehle bleiben gesperrt.
            .. new StorageShellCommands(storage, null, OnStorageChanged, text => systemLog.Information("Storage", "Befehl: " + text), unmountOnly: true).Commands,
#elif ZEHOS_INSTALLER
            // Gastprobe: volle disk-Befehle ohne Konto, fuer die G6-Mountfaelle (scripts/test-installer-gpt-guest.py).
            .. new StorageShellCommands(storage, () => true, OnStorageChanged, text => systemLog.Information("Storage", "Befehl: " + text)).Commands,
#else
            .. new StorageShellCommands(storage, () => SecurityRecovery || accounts.IsAdmin(identity), OnStorageChanged, text => systemLog.Information("Storage", "Befehl: " + text)).Commands,
#endif
            .. new AccountShellCommands(accounts, identity, files, prepare => shell!.BeginSecretInput(prepare), SecurityRecovery,
                name => shell!.HasCommand(name)).Commands,
            .. network.Commands,
#if ZEHOS_PACKAGES
            // Recovery, Sicherheits-Recovery und Installer verwalten keine App-Pakete (N5-K Stufe 2, ZehOSPackages).
            .. packageCommands.Commands,
#endif
            .. new TaskShellCommands(tasks, DescribeScheduler).Commands,
            .. new MessageShellCommands(messages).Commands,
            .. Power.Commands,
            .. new AudioShellCommands(audio, text => systemLog.Information("Audio", text)).Commands,
#if ZEHOS_ROOT_MIGRATION
            .. migration.Commands,
#endif
#if ZEHOS_LINUX_RUN
            // Linux-Lauf (Ladybird V3, seit #932 im Standardbau): startet ein statisches Linux-Programm im Ring 3.
            new ShellCommand("run", "run [--pkg] [NAME=WERT...] <datei> [argumente...]", "Startet ein statisches Linux-Programm (x86-64, musl), NAME=WERT davor setzt die Umgebung; --pkg startet eine Paketdatei v2 aus dem Paketindex (Wurzel schreibgeschuetzt, Rest im Arbeitsspeicher); legt /tmp und /.cache in der Prozesswurzel an (nur bei Standardwerten); Enter-Zeilen sind seine Eingabe, Strg+C/Esc bricht ab.", true,
                (arguments, output) => Runtime.CosmosLinuxRun.RunFile(files, arguments, output, shell, packages2)),
#endif
#if ZEHOS_LINUX_KILL_PROBE
            // Nur N6-G-Testbau: Prozesse des Linux-Laufs zeigen und einen Dienst mit SIGKILL beenden.
            new ShellCommand("lbprobe", "lbprobe ps | lbprobe pss | lbprobe kill <name>", "Testbau N6-G/N6-H2: listet die Prozesse des laufenden Linux-Laufs, zeigt je Prozess Rss und Pss wie smaps_rollup oder beendet jeden Prozess mit dieser Programmdatei mit SIGKILL.", true,
                (arguments, output) => Runtime.CosmosLinuxRun.Probe(arguments, output)),
#endif
#if ZEHOS_POWER_FAULT_PROBE
            // Nur P4-Testbuild: schaltet genau einen Fehlerpunkt der naechsten Energieaktion scharf.
            new ShellCommand("powerfault", "powerfault <punkt> [punkt...]",
                "Testbuild: naechste Energieaktion an diesen Punkten je einmal scheitern lassen.", true,
                (arguments, output) => PowerFaultProbe.Arm(arguments)
                    ? ResultErr.CreateSuccess()
                    : ResultErr.CreateFailure(ResultCode.InvalidArgument, "Verwendung: powerfault <" + string.Join("|", PowerFaultProbe.Points) + "> [...]")),
#endif
        ], systemLog, GetAvailableUptime,
            VersionText,
            command => accounts.Authorize(identity, command), files: files, getMemory: CosmosSystemInfo.MemoryText, getSessionGeneration: () => identity.Generation,
            fileTasks: fileTasks);
        shell.TakeJobProgress = packageCommands.TakeProgress;
#if ZEHOS_ROOT_MIGRATION
        shell.TakeJobResult = () => network.TakeResult() ?? packageCommands.TakeResult() ?? migration.TakeResult();
        shell.InterruptJob = migration.Interrupt;
        shell.OnClose = () => { network.Close(); packageCommands.Close(); migration.Close(); accounts.ReleaseSession(identity); };
#else
        shell.TakeJobResult = () => network.TakeResult() ?? packageCommands.TakeResult();
        shell.OnClose = () => { network.Close(); packageCommands.Close(); accounts.ReleaseSession(identity); };
#endif
        return shell;
    }

    protected override void BeforeRun()
    {
        // Vor dem ersten Threadstart die Standardaffinitaet festlegen. Environment.ProcessorCount ist zu diesem Zeitpunkt schon gelesen
        // (Probe, Issue #662: auf 4 CPUs 3, schon vor dem ersten Feldinitialisierer von Kernel); der Wert ist 'alle CPUs ausser CPU 0'.
        var cpuLine = CosmosBootOptions.Apply();
        // Branch-Bauten koennen dieselbe Nummer wie ein spaeterer master-Stand tragen; der Commit macht Messberichte eindeutig.
        systemLog.Information("Boot", $"ZehOS {CurrentVersion}+{BuildInfo.Commit}{ManifestSignature.BuildLabel} startet.");
        systemLog.Information("Boot", cpuLine);
        // Die Topologiemessung startet vor den dauerhaften Workern eigene, kurzlebige Threads.
        var topology = CosmosCpuTopologyReader.Read(text => systemLog.Warning("Boot", text));
#if !ZEHOS_RECOVERY
        // Recovery behält die Standardaffinität auf CPU 0 auch für Worker.
        systemLog.Information("Boot", CosmosBootOptions.ConfigureWorkerCpus(topology));
        // E7-A: erst nach der Topologie (WorkerCpus) und vor den dauerhaften Threads, die die Standardaffinität erben.
        systemLog.Information("Boot", CosmosBootOptions.MoveMainToWorkers());
        ThreadStarter.ApplyPlacement = placement =>
        {
            if (placement == ThreadPlacement.Workers) ThreadAffinity.Current = CosmosBootOptions.WorkerCpus;
        };
#endif
        // #727: VMware stellt Timer-Ticks rechnender CPUs verspaetet zu; nur dort stossen CPUs einander an.
        scheduler = new CosmosClassScheduler(topology, nudgeStalledTicks: CosmosVmwareClock.TryRead(out _, out _));
#if ZEHOS_SMP_PROBE
        CosmosSmpProbe.Topology = topology;
#endif
        systemLog.Information("Boot", "Topologie: " + topology.Describe());
        var boot = new BootService(systemLog);
        boot.RunStep("Input", () => KeyboardManager.IsEnabled
            ? ResultErr.CreateSuccess()
            : ResultErr.CreateFailure(ResultCode.Failure, "Cosmos-Tastatureingabe ist deaktiviert."));
        bool forceRecovery = false;
#if ZEHOS_RECOVERY
        forceRecovery = true;
#endif
        if (!boot.InitializeDisplay(forceRecovery, InitializeDisplay, RestoreTextConsole))
        {
            systemLog.Error("Boot", "Keine Textkonsole verfuegbar; Diagnose nur seriell.");
            Stop();
            return;
        }

        // Profilwahl (4.3) vor jedem Zugriff auf Konten, Pakete und Updates; ohne ZehOSRootProfile immer Legacy.
#if ZEHOS_ROOT_PROFILE
        if (StorageManager.IsEnabled && StorageManager.IsInitialized)
            layout = CosmosLayoutProfile.Select(text => systemLog.Information("Storage", text));
        InitializeServices(layout?.Decision.Profile == PathProfile.Root ? SystemPaths.Root : SystemPaths.Legacy, topology);
        ApplyLayout();
#else
        InitializeServices(SystemPaths.Legacy, topology);
#endif
        boot.RunStep("Storage", () =>
        {
            if (!StorageManager.IsEnabled || !StorageManager.IsInitialized)
            {
                return ResultErr.CreateFailure(ResultCode.Failure, "Cosmos-Dateidienst ist nicht initialisiert.");
            }

            systemLog.Information("Storage", $"Erkannte Laufwerke: {StorageManager.DeviceCount}.");
            // Gasttests (scripts/test-storage-data-disk.py) lesen Groesse und Einbindung aus dem seriellen Protokoll.
            var listed = storage.GetDevices();
            if (listed.IsOK())
                foreach (var listedDevice in listed.Value!)
                    systemLog.Information("Storage", $"Laufwerk {listedDevice.Name}: {listedDevice.SizeBytes} Bytes, {listedDevice.PartitionCount} Partition(en)");
#if ZEHOS_INSTALLER
            output.WriteLine("ZehOS Setup: setup list, dann setup install <Laufwerk> [--erase].");
            return ResultErr.CreateSuccess();
#else
#if ZEHOS_ROOT_PROFILE
            if (layout?.Decision.Profile == PathProfile.Root)
            {
                // / und /boot/efi sind schon eingehaengt; die Sperre (RootUnclean) kommt allein aus der Profilwahl.
                accounts.SetupBlockedReason = layout.Decision.BlockedReason;
                string text = layout.Decision.Outcome == LayoutOutcome.Root ? "Root-Profil: / (ext2) und /boot/efi eingebunden." : "Root-Profil nur lesend: Root nicht sauber ausgehaengt, offline e2fsck noetig.";
                output.WriteLine(text);
                systemLog.Information("Storage", text);
                ReconcilePackages();
                return ResultErr.CreateSuccess();
            }
#endif
            var mounted = storage.MountData(out string? setupBlockedReason);
#if ZEHOS_ROOT_PROFILE
            setupBlockedReason ??= layout?.Decision.BlockedReason;
#endif
            accounts.SetupBlockedReason = setupBlockedReason;
            if (mounted.IsOK())
            {
                output.WriteLine("Datenlaufwerk unter /data eingebunden.");
                systemLog.Information("Storage", "Datenlaufwerk unter /data eingebunden.");
                ReconcilePackages();
            }
            else
            {
                output.WriteLine(mounted.Message);
                output.WriteLine("Laufwerke: disk list. Leere Platte einrichten: disk init <Name>, einbinden: disk use <Name> --yes (Konten nur beim Boot oder per security recover).");
            }

            return mounted;
#endif
        });
        // In beiden Profilen und unabhaengig von /data (Spec E5b/E6b §0.2); ein Fehler wird nur protokolliert.
        boot.RunStep("VirtualFiles", MountVirtualFiles);
#if !ZEHOS_INSTALLER
        systemLog.Information("Network", $"Cosmos: aktiviert={Cosmos.Kernel.System.Network.NetworkManager.IsEnabled}, initialisiert={Cosmos.Kernel.System.Network.NetworkManager.IsInitialized}, Adapter={Cosmos.Kernel.System.Network.NetworkManager.DeviceCount}, Link={Cosmos.Kernel.System.Network.NetworkManager.LinkUp}.");
        if (Cosmos.Kernel.System.Network.NetworkManager.IsEnabled && Cosmos.Kernel.System.Network.NetworkManager.IsInitialized)
        {
            for (int i = 0; i < Cosmos.Kernel.System.Network.NetworkManager.DeviceCount; i++)
            {
                var adapter = Cosmos.Kernel.System.Network.NetworkManager.GetAdapter(i);
                if (adapter.IsValid) systemLog.Information("Network", $"{adapter.Name}, MAC {adapter.MacAddress}, Link={adapter.LinkUp}.");
            }
        }
        // Ersteinrichtung nur beim Boot: nur dieser Load oeffnet das Fenster, spaetere (disk mount/use/init) bieten kein Konto an.
        accounts.SetupWindowOpen = true;
        var security = accounts.Load();
        accounts.SetupWindowOpen = false;
        // Ohne Datenplatte (Recovery, Fehlstart) gibt es keine Einstellungsdatei: Standard ohne Error-Zeile; nach dem Einbinden laedt OnStorageChanged sie (DE).
        var network = accounts.IsDataMounted() ? networkPreferences?.Load() : null;
        if (network is { } loaded && !loaded.IsOK()) systemLog.Error("Network", "Netzwerkeinstellungen: " + loaded.Message);
        if (ReportRenameNotice() is { } renameNotice) output.WriteLine("WARNUNG Konten: " + renameNotice);
#if ZEHOS_GPT_GUEST_PROBE
        // Der Gasttest braucht den Identitaetszustand und das Ergebnis der Boot-Ersteinrichtung ohne Bildschirm-OCR.
        var guestIdentity = CosmosInstalledIdentity.EvaluateData();
        Cosmos.Kernel.System.Diagnostics.Log.WriteString($"GPT_TEST IDENTITY {guestIdentity?.State.ToString() ?? "NoData"} SETUP {accounts.NeedsSetup}\n");
#endif
        if (!security.IsOK() && !accounts.NeedsSetup)
            output.WriteLine("Konten/Rechte gesperrt: " + accounts.LockedReason + " Dateien bleiben gesperrt.");
        if (SecurityRecovery) output.WriteLine("Sicherheits-Recovery aktiv: security recover <Adminname> startet die ausdrueckliche Neueinrichtung.");
#endif
        if (boot.IsRecoveryMode)
        {
            output.WriteLine("Wiederherstellungsmodus: Textshell. Diagnose: version, uptime, log.");
        }
        startDesktop = !boot.IsRecoveryMode;
        output.WriteLine("ZehOS Shell - 'help' zeigt die verfuegbaren Befehle.");
        systemLog.Information("Shell", "Textshell ist bereit.");
    }

    protected override void Run()
    {
        // N5-K Stufe 2: Ohne Wasm-Worker gibt es keinen Thread, den ein Ausnahme-Hook aufgeben duerfte; Kernelausnahmen halten an
        // (Cosmos ohne Hook). Ausnahmen im Ring 3 gehen nicht ueber den Hook, sondern ueber UserMode.FaultHandler (CosmosLinuxRun).
#if ZEHOS_STRIDE_SCHEDULER
        // Diagnosebau E5-I: der Upstream-Stride bleibt installiert; ThreadStarter.ApplyClass bleibt wirkungslos.
        systemLog.Information("Scheduler", "Stride (Diagnose ZEHOS_STRIDE_SCHEDULER, ZehOS-Klassen inaktiv)");
#else
        InstallScheduler();
#endif
        // Worker fuer Hintergrundaufgaben jetzt anlegen: spaetere Thread-Starts scheitern nach Dateilast (nativer Heap zerstueckelt).
        LogWorkerStart($"{BackgroundTaskService.BootWorkers} Aufgaben-Worker", tasks.StartWorkers());
        // Zwei genuegen fuer ein ls neben einem cp; mehr waechst bei Bedarf.
        if (fileTasks != null) LogWorkerStart("2 Datei-Worker", fileTasks.StartWorkers(2));
        LogWorkerStart("Kennwort-Worker", passwordJobs.Start());
        LogWorkerStart("Einstellungs-Worker", settingsWorker.Start());
#if ZEHOS_LINUX_RUN
        // Langlaeufer beim Boot anlegen, solange der Heap noch frei von Netz- und App-Muell ist; spaeter nur wiederverwenden.
        // Den Netzworker teilen alle Connectoren der Paketlaeufe (LinuxInetRemote).
        LogWorkerStart("App-Netzworker", Network.CosmosAppNetworkConnector.StartWorker());
#endif
#if !ZEHOS_RECOVERY
        // Braucht den laufenden Scheduler (AudioPlayback startet einen Kernelthread); ohne Gerät eine Zeile, der Boot läuft weiter.
        StartAudio();
#endif
#if ZEHOS_NETWORK_PROBE
        if (!CosmosNetworkProbe.Run(tasks)) { Stop(); return; }
#endif
#if ZEHOS_THREAD_PROBE
        if (!CosmosThreadProbe.Run())
        {
            Stop();
            return;
        }
#endif
#if ZEHOS_AUDIO_PROBE
        CosmosAudioProbe.Run();
#endif
#if ZEHOS_SMP_PROBE
        if (!CosmosSmpProbe.Run())
        {
            Stop();
            return;
        }
#endif
#if ZEHOS_LOAD_PROBE
        if (!Runtime.CosmosLoadProbe.Run())
        {
            Stop();
            return;
        }
#endif
#if ZEHOS_USER_MODE_PROBE
        if (!CosmosUserModeProbe.Run())
        {
            Stop();
            return;
        }
#endif
#if ZEHOS_LINUX_RUN_PROBE
        if (!CosmosLinuxRunProbe.Run())
        {
            Stop();
            return;
        }
#endif
#if ZEHOS_SIMD_PROBE
        if (!CosmosSimdProbe.Run())
        {
            Stop();
            return;
        }
#endif
#if ZEHOS_SECURITY_PROBE
        if (!CosmosSecurityProbe.Run()) { Stop(); return; }
#endif
#if ZEHOS_STORAGE_PROBE
        if (RunStorageProbeAndPowerOff()) return;
#endif
#if ZEHOS_STORAGE_ROOT_PROBE
        if (RunStorageRootProbeAndPowerOff()) return;
#endif
#if ZEHOS_INSTALLER
        if (startDesktop)
        {
            // Der grafische Assistent ist der Normalfall; bei einem Anzeigefehler bleibt die Text-Einrichtung mit setup bedienbar.
            try { new InstallerSession(installer, GptInstaller).Run(); }
            catch (Exception exception)
            {
                systemLog.Error("Setup", $"Grafische Einrichtung fehlgeschlagen: {exception.Message}");
                RestoreTextConsole();
                output.WriteLine("Grafische Einrichtung nicht verfuegbar. Text-Einrichtung: setup list, setup install <Laufwerk> [--erase].");
            }

            startDesktop = false;
        }
#endif
#if !ZEHOS_INSTALLER
        StartAutomaticNetwork();
#endif
        interactive.Run(startDesktop);
    }

#if ZEHOS_STORAGE_PROBE
    // scripts/test-storage-ext2-guest.py wartet nach STORAGE_PROBE DONE auf das Gastende, auch nach FAIL; der Gast
    // bootet deshalb nie weiter. Als Methode, damit der restliche Run()-Code nicht als unerreichbar gilt (CS0162).
    private bool RunStorageProbeAndPowerOff()
    {
        CosmosExt2GuestProbe.Run();
        var power = PreparePowerAction();
        if (power.IsOK()) Sys.Power.Shutdown();
        Cosmos.Kernel.System.Diagnostics.Log.WriteString($"STORAGE_PROBE shutdown FAIL {power.Message}\n");
        Stop();
        return true;
    }

#endif
#if ZEHOS_STORAGE_ROOT_PROBE
    // scripts/test-storage-ext2-root.py wartet nach STORAGE_ROOT DONE auf das Gastende; / bleibt wie im Produkt eingehaengt,
    // die Probe hat Sync und s_state selbst erledigt. Lauf 3 kehrt nie zurueck, der Host beendet QEMU.
    private bool RunStorageRootProbeAndPowerOff()
    {
        CosmosExt2RootProbe.Run();
        var power = PreparePowerAction();
        if (power.IsOK()) Sys.Power.Shutdown();
        Cosmos.Kernel.System.Diagnostics.Log.WriteString($"STORAGE_ROOT shutdown FAIL {power.Message}\n");
        Stop();
        return true;
    }

#endif
    /// <param name="force">Nur shutdown/reboot --force: uebergeht ungesicherte Dateirechte; alles andere verweigert weiter.</param>
    /// <param name="reportLoss">Bekommt den Satz fuer die Shell, wenn dabei etwas verloren geht.</param>
    private ResultErr PreparePowerAction(bool force = false, Action<string>? reportLoss = null)
    {
        // Review AUD-2 P3a: PreparePowerActionCore haelt die Audioausgabe vor dem Aushaengen an. Jeder Abbruch startet sie wieder;
        // Resume ohne vorheriges Suspend (Verweigerung vorher) tut nichts.
        var prepared = PreparePowerActionCore(force, reportLoss);
        if (!prepared.IsOK()) audio.Resume();
        return prepared;
    }

    private ResultErr PreparePowerActionCore(bool force, Action<string>? reportLoss)
    {
        if (passwordJobs.HasRunning)
            return ResultErr.CreateFailure(ResultCode.Failure, "Kennwortoperationen laufen noch. Energieaktion nach Abschluss erneut ausfuehren.");

        if (!Sys.Power.IsSupported)
        {
            return ResultErr.CreateFailure(ResultCode.Failure,
                "cause='PowerUnsupported' message='Cosmos unterstuetzt auf diesem System keine Energieaktionen.'");
        }
#if ZEHOS_ROOT_MIGRATION
        // 4.5: StopAll wuerde eine laufende Migration still abbrechen; sie wird ausdruecklich mit system cancel beendet.
        bool stranded = CosmosMigrationService.StrandedReason != null;
        if (AppStorageGate.IsMigrationLocked && !stranded)
            return ResultErr.CreateFailure(ResultCode.Failure, "cause='MigrationRunning' message='Migration laeuft; erst abwarten oder mit system cancel abbrechen.'");
#endif

        // Vor Stop(): StopAll lehnt das Warten unter der Speicher-Sperre mit einer Ausnahme ab; die Automatik bliebe sonst aus.
        StorageLock.EnsureNotHeld("Energieaktion");
        settingsSave.Flush();
        automaticNetwork.Stop();
        if (!tasks.StopAll(2000))
        {
#if !ZEHOS_INSTALLER
            StartAutomaticNetwork();
#endif
            return ResultErr.CreateFailure(ResultCode.Failure, "Hintergrundaufgaben laufen noch; Energieaktion abgebrochen.");
        }
        // Vor Ruecknahmen und Aushaengen; bis dahin startet nichts Neues, weil nur diese Schleife Dateiauftraege startet.
        if (fileTasks?.StopAll(2000) == false)
        {
#if !ZEHOS_INSTALLER
            StartAutomaticNetwork();
#endif
            return ResultErr.CreateFailure(ResultCode.Failure, "Dateioperation laeuft noch; erneut versuchen.");
        }
        bool forcedLoss = false; // --force hat ungesicherte Ruecknahmen uebergangen: das Aushaengen darf nicht noch einmal daran scheitern
        string? lostRevocations = null; // Ursache des Verlusts; gemeldet erst, wenn die Energieaktion danach wirklich vorbereitet ist
        // Vorgemerkte Ruecknahmen und nach rm, mv oder cp auf voller Platte ungesicherte Eintraege (#926, in jedem Bau) leben nur im
        // Speicher: vor dem Ausschalten einmal ohne Drossel verarbeiten und speichern, sonst gaelte
        // nach dem Neustart die alte Freigabe fuer den neuen Inhalt. Solange sie ungesichert sind (Speichern scheitert, /data fehlt,
        // Verwaltung gesperrt), bricht die Energieaktion ab und die Shell nennt den Grund (Review #862, Nachreview d0251df64).
        // Erst nach StopAll und direkt vor dem Aushaengen: Was ein Programm bis hierher noch umbenennt, ist dabei. Ein Programm mit Home
        // haelt /data, das Aushaengen scheitert dann und die Hauptschleife verarbeitet weiter; offen bleibt nur ein Programm, das zwischen
        // dieser Stelle und dem Aushaengen einen Namen aendert und endet.
#if ZEHOS_REVOKE_PROBE_NOSAVE
        // Positivkontrolle: nichts speichern und das Aushaengen nicht daran scheitern lassen; die Gastprobe muss dann scheitern.
        var revocations = ResultErr.CreateSuccess();
        forcedLoss = true;
#else
        bool revocationsPending = accounts.Access.HasPendingRevocations;
        var revocations = accounts.Access.SavePendingRevocationsForPower(accounts.IsDataMounted(), force, out lostRevocations);
        if (revocationsPending && revocations.IsOK() && lostRevocations == null && !accounts.Access.HasPendingRevocations)
            systemLog.Information("Storage", "Ruecknahmen in Downloads vor der Energieaktion gespeichert.");
#endif
        if (lostRevocations != null) forcedLoss = true;
#if ZEHOS_ROOT_MIGRATION
        // Gestrandete Migration: /data haengt hoechstens lesend, Speichern kann nie gelingen, und der Neustart ist der einzige Ausweg.
        if (!revocations.IsOK() && stranded)
        {
            systemLog.Error("Storage", $"Neustart trotz ungesicherter Ruecknahmen (Migration gestrandet); danach gelten die alten Freigaben: {revocations.Message}");
            revocations = ResultErr.CreateSuccess();
        }
#endif
        if (!revocations.IsOK())
        {
            systemLog.Error("Storage", $"Energieaktion abgebrochen: {revocations.Message}");
#if !ZEHOS_INSTALLER
            StartAutomaticNetwork();
#endif
            return revocations;
        }
        // Zweitreview AUD-2 P3: erst nach allen Verweigerungen, sonst setzte jedes abgelehnte shutdown den Ton bis 500 ms aus.
        // Vor dem Aushaengen, sonst spielt das Geraet den Ring weiter, falls die Energieaktion zurueckkehrt oder haengt.
        audio.Suspend();
        ResultErr unmounted;
#if ZEHOS_ROOT_MIGRATION
        // Nach gescheitertem Zurueckhaengen haengt /data hoechstens ueber den Lese-Wrapper; dort ist nichts zu schreiben, und
        // Unmount() scheiterte an der bewusst gehaltenen Quellsperre.
        if (stranded)
            unmounted = !StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.AdminRoot, out _)) || CosmosStorageService.UnmountData() ? ResultErr.CreateSuccess()
                : ResultErr.CreateFailure(ResultCode.Failure, "cause='UnmountRefused' message='Lesemount von /data liess sich nicht aushaengen.'");
        else
#endif
#if ZEHOS_ROOT_PROFILE
        // Root-Profil (Spec 7b §2): laufende Apps verweigern, Schreiber sperren, Zusatzplatten und /boot/efi aushaengen,
        // zweimal Sync, s_state = 1; jeder Fehler nimmt das zurueck. / selbst laesst sich nicht aushaengen.
        unmounted = layout?.RootVolume is { } rootVolume
            ? (rootPower ??= new RootPowerSequence(new CosmosRootPowerPlatform(rootVolume, RunningAppReason))).Prepare()
            : systemPaths.Profile == PathProfile.Legacy && StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.AdminRoot, out _)) ? UnmountForPower(forcedLoss) : ResultErr.CreateSuccess();
#else
        unmounted = StorageLock.Run(() => VfsManager.TryGetMount(systemPaths.AdminRoot, out _)) ? UnmountForPower(forcedLoss) : ResultErr.CreateSuccess();
#endif
#if !ZEHOS_INSTALLER
        if (!unmounted.IsOK()) StartAutomaticNetwork();
#endif
        // Erst hier (Review 6e, P3): Scheitert das Aushaengen (ein Programm haelt /data), laeuft das System weiter, die Vormerkung
        // bleibt im Speicher und nichts ist verloren; eine Fehlerzeile vorher waere irrefuehrend.
        if (unmounted.IsOK() && lostRevocations != null)
        {
            systemLog.Error("Storage", $"Energieaktion mit --force trotz ungesicherter Ruecknahmen; danach gelten die alten Freigaben: {lostRevocations}");
            reportLoss?.Invoke($"Achtung: Geaenderte Dateirechte liessen sich nicht speichern ({lostRevocations}). Die Aenderung geht verloren, die alte Freigabe gilt nach dem Neustart.");
        }
        return unmounted;
    }

    private ResultErr UnmountForPower(bool skipRevocationSave)
    {
        var hook = storage.BeforeUnmount;
        if (!skipRevocationSave) return storage.Unmount();
        // Der Speicherversuch ist eben gescheitert; der Haken liesse das Aushaengen sonst genau daran scheitern. Danach wieder scharf,
        // auch wenn die Energieaktion scheitert und das System weiterlaeuft.
        storage.BeforeUnmount = null;
        try { return storage.Unmount(); }
        finally { storage.BeforeUnmount = hook; }
    }

    /// <summary>
    /// Cosmos kehrte aus Reboot/Shutdown zurueck. In jedem Bau startet die Audioausgabe wieder (Zweitreview AUD-2 P2: sonst bliebe
    /// sie aus und /dev/dsp haenge). Root-Profil: erst s_state = 0 (Reopen), dann Schreiber und Mounts wieder frei, sonst
    /// stuende ein sauberes Kennzeichen ueber einem weiter beschriebenen Root (Spec 7b §2, Zeile 8). Legacy bleibt sonst unveraendert.
    /// </summary>
    private ResultErr RestoreAfterPowerAction()
    {
        audio.Resume();
#if ZEHOS_ROOT_PROFILE
        if (rootPower == null || layout?.RootVolume == null) return ResultErr.CreateSuccess();
        var restored = rootPower.Restore();
        if (!restored.IsOK()) systemLog.Error("Storage", restored.Message);
#if !ZEHOS_INSTALLER
        StartAutomaticNetwork();
#endif
        return restored;
#else
        return ResultErr.CreateSuccess();
#endif
    }

#if ZEHOS_ROOT_PROFILE
    private string? RunningAppReason() => packages?.RunningPackage is { } id ? $"Paket-App {id} laeuft;"
#if ZEHOS_LINUX_RUN
        : Runtime.CosmosLinuxRun.DataHeld ? "Linux-Programm laeuft;"
#endif
        : null;
#endif

#if !ZEHOS_INSTALLER
    private ResultErr PersistUpdateRoot() => StorageLock.Run(PersistUpdateRootStorageLocked);

    // Cosmos-FAT-Sync ruft Device.Flush; Fehler kommen nur als Ausnahme (Spec 7b §5.4).
    private ResultErr PersistUpdateRootStorageLocked()
    {
        try
        {
            return VfsManager.TryGetMount(systemPaths.UpdateRoot, out VfsMount? mount) && mount.Superblock.SuperOperations.Sync(mount.Superblock)
                ? ResultErr.CreateSuccess()
                : ResultErr.CreateFailure(ResultCode.Failure, $"cause='SyncFailed' message='Sync von {systemPaths.UpdateRoot} fehlgeschlagen.'");
        }
        catch (Exception exception) { return ResultErr.CreateFromException(exception); }
    }

    private void StartAutomaticNetwork()
    {
        var started = automaticNetwork.Start();
        if (!started.IsOK()) systemLog.Warning("Network", started.Message);
    }
#endif

#pragma warning disable COSMOS0001
    private void StartAudio()
    {
        var started = audio.Start();
        // Das serielle Protokoll kommt als Latin-1 an, die Pruefskripte lesen UTF-8: Protokollzeilen deshalb ohne Umlaute.
        if (started.IsOK())
        {
            systemLog.Information("Audio", $"Audiogeraet {audio.DeviceName}: 48 kHz Stereo 16 Bit, Mischer laeuft.");
#if ZEHOS_LINUX_RUN
            // AUD-3: /dev/dsp der Linux-Läufe nur mit laufender Ausgabe; ohne Gerät bleibt das Feld null (open -> -ENODEV),
            // sonst blockierte write auf einem Mischer, den niemand liest.
            Runtime.CosmosLinuxRun.Audio = audio.Mixer;
#endif
            // Review AUD-2 P2: Cosmos beendet die Wiedergabe, wenn das Geraet eine Sekunde nichts abnimmt; der Waechter startet sie neu.
            var watchdog = ThreadStarter.TryStart(WatchAudio, background: true, placement: ThreadPlacement.Workers);
            if (!watchdog.IsOK()) systemLog.Warning("Audio", "Audiowaechter nicht gestartet: " + watchdog.Status.Message);
        }
        else if (started.Code == ResultCode.NotFound) systemLog.Warning("Audio", "Kein Audiogeraet.");
        else systemLog.Warning("Audio", "Audioausgabe nicht gestartet: " + started.Message.Replace("ä", "ae"));
    }

    private void WatchAudio()
    {
        while (true)
        {
            System.Threading.Thread.Sleep(1000);
            if (audio.KeepPlaying() is { } message) systemLog.Warning("Audio", message);
        }
    }

    private void LogWorkerStart(string name, ResultErr started)
    {
        if (started.IsOK()) systemLog.Information("Scheduler", $"{name} gestartet.");
        else systemLog.Error("Scheduler", $"{name} nicht gestartet: {started.Message}");
    }

    /// <summary>#1173: Weckpruefungen je Scheduler-Tick (<c>SchedulerManager.WakeChecksPerTick</c>).</summary>
    private const uint WakeChecksPerTick = 5;

    private void InstallScheduler()
    {
        // Klasse des aufrufenden Threads setzen (Hintergrund-Worker rufen das als Erstes in ihrem Thread auf; bis dahin gilt
        // der Standard Normal). SetPriority nimmt die Queue-Sperre selbst. Cosmos' CurrentThread liest CPU und Thread
        // unter Interruptmaske: Seit E7-A laufen Hauptschleife und erbende Threads auf mehreren Worker-CPUs und koennen
        // zwischen KernelCpus.Current und GetCpuState wandern; dann bekaeme ein fremder Thread die Klasse.
        ThreadStarter.ApplyClass = threadClass =>
        {
            if (Runtime.FaultIsolation.CurrentSchedulerThread() is { } current)
                Cosmos.Kernel.Core.Scheduler.SchedulerManager.SetPriority(current, (long)threadClass);
        };
        Cosmos.Kernel.Core.Scheduler.SchedulerManager.SetScheduler(scheduler);
        // #1173: Schlafende alle 2 ms wecken statt nur im 10-ms-Tick (Cosmos-Patch wake-checks). Der Tick bleibt 10 ms lang; Zeitscheiben,
        // Aushungerung und Ausgleich zaehlen weiter in Ticks. Ein Bildtakt von 60 Hz (16,7 ms) kommt mit 10 ms nicht aus.
        Cosmos.Kernel.Core.Scheduler.SchedulerManager.WakeChecksPerTick = WakeChecksPerTick;
        // Etappe 5: die Hauptschleife ist ein normaler Thread und hat Vorrang vor Normal und Hintergrund.
        ThreadStarter.ApplyClass(ThreadClass.Interactive);
        systemLog.Information("Scheduler", $"{scheduler.Name}; Tick={CosmosClassScheduler.TickNs}ns" +
            $"; Wecken={CosmosClassScheduler.TickNs / WakeChecksPerTick}ns" + (scheduler.NudgesStalledTicks ? "; Anstoss ohne Tick (VMware)" : ""));
    }
#pragma warning restore COSMOS0001

    private string[] DescribeScheduler()
    {
#if ZEHOS_STRIDE_SCHEDULER
        // Die Klassenpolicy ist nicht installiert; ihre Zaehler waeren durchgehend 0 und der Name falsch.
        return ["Stride (Diagnose ZEHOS_STRIDE_SCHEDULER); Klassenzaehler nicht erfasst"];
#else
        var snapshot = CosmosClassScheduler.Snapshot();
        var lines = new System.Collections.Generic.List<string>
        {
            $"{scheduler.Name}; Tick={CosmosClassScheduler.TickNs}ns; preemptions={snapshot.Preemptions}",
        };
        ulong allNs = CosmosClassScheduler.ElapsedNs;
        int count = Cosmos.Kernel.System.Threading.KernelCpus.Count;
        // "Last" ist das Mittel seit dem Boot und verdeckt eine App, die erst seit kurzem rechnet (E6-C2: Doom auf einer
        // Worker-CPU sah nach 3 % aus). Darum zusaetzlich die Last seit der vorigen Abfrage; Shells koennen parallel fragen.
        lock (schedulerSampleGate)
        {
            if (lastBusyNs.Length != count) { lastBusyNs = new ulong[count]; lastAllNs = 0; }
            ulong intervalNs = allNs - lastAllNs;
            for (uint cpu = 0; cpu < (uint)count; cpu++)
            {
                if (CosmosClassScheduler.Snapshot(cpu) is not { } state) continue;
                string line = CpuDiagnostics.FormatLine(cpu, state.RunningId, state.RunningClass, state.WaitingByClass, state.BusyNs, allNs);
                lines.Add(line + $", seit letzter Abfrage {CpuDiagnostics.LoadPercent(state.BusyNs - lastBusyNs[cpu], intervalNs)} %");
                lastBusyNs[cpu] = state.BusyNs;
            }
            lastAllNs = allNs;
        }
        lines.Add("Auswahl CPU 0 (aelteste zuerst, letzte128 Thread-IDs): " + string.Join(",", snapshot.ThreadIds));
        return [.. lines];
#endif
    }

#if !ZEHOS_STRIDE_SCHEDULER
    // Nur DescribeScheduler der Klassenpolicy liest sie; im Stride-Bau waeren sie ungenutzt (CS0169).
    private readonly object schedulerSampleGate = new();
    private ulong[] lastBusyNs = [];
    private ulong lastAllNs;
#endif

    /// <summary>Registriert und haengt zehos-proc, zehos-sys (nur lesbar) und zehos-dev ein; die Baeume sind unabhaengig,
    /// ein Fehler verhindert die anderen nicht und alle Fehler stehen in einer Meldung.</summary>
    private ResultErr MountVirtualFiles()
    {
        var failed = new System.Collections.Generic.List<string>();
        foreach (var (name, root, flags) in new[] { ("zehos-proc", "/proc", MountFlags.ReadOnly), ("zehos-sys", "/sys", MountFlags.ReadOnly), ("zehos-dev", "/dev", MountFlags.None) })
        {
            if (!StorageLock.Run(() => VfsManager.RegisterFileSystem(name, new CosmosVirtualFileSystemType(root, systemFiles.Produce)))) failed.Add(name + " nicht registriert");
            else if (!StorageLock.Run(() => VfsManager.TryMount(name, "", flags, root, out _))) failed.Add(root + " nicht eingehaengt");
        }

        return failed.Count == 0 ? ResultErr.CreateSuccess()
            : ResultErr.CreateFailure(ResultCode.Failure, $"cause='MountFailed' message='{string.Join(", ", failed)}.'");
    }

    private long GetElapsedMilliseconds()
    {
        return clock.ElapsedMilliseconds;
    }

    private long? GetAvailableUptime()
    {
        return TimerManager.IsInitialized ? GetElapsedMilliseconds() : null;
    }

    private static ResultErr InitializeDisplay()
    {
        // Die Textkonsole bleibt als Rueckfall erreichbar; der Desktop startet nach den Bootschritten.
        return RestoreTextConsole();
    }

    private static ResultErr RestoreTextConsole()
    {
        if (!KernelConsole.IsInitialized && !KernelConsole.Initialize())
        {
            return ResultErr.CreateFailure(ResultCode.Failure, "Cosmos-Textkonsole konnte nicht initialisiert werden.");
        }

        if (KernelConsole.Default is { } console) console.Font = ProjektZeh.Graphics.CosmosGermanFont.Default;
        Console.Clear();
        return ResultErr.CreateSuccess();
    }
}
