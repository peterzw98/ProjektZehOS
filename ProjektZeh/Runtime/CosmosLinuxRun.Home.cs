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

// L0: Teil von CosmosLinuxRun (Home-Ordner und /save eines Laufs). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    // Review #862, Befund 21: Home der beendeten Läufe, bis die Hauptschleife sie abholt. L1b (N3, V4): eine Schlange statt eines
    // Platzes; enden zwei Läufe verschiedener Konten vor der Abfrage, überschriebe der zweite sonst den ersten. Die Rücknahme von
    // Freigaben hängt nicht daran (FileAccessControl.Revoke).
    private static readonly LinuxRunHandoff<HomeGrant> finishedHomes = new();

    /// <summary>
    /// Auf der Hauptschleife rufen: Nach einem Paketlauf mit Home ordnet der Kernel die Einträge, die das Programm in <c>~/Downloads</c>
    /// und <c>~/.&lt;id&gt;</c> hinterlassen hat, dem Konto zu (<see cref="LinuxHome.Adopt"/>); sonst zeigt der Dateimanager sie nicht.
    /// Nicht im Thread des Laufs: Login und Logout laufen nur auf der Hauptschleife (die Rechteverwaltung schützt <c>StorageLock</c>).
    /// </summary>
    public static void PollFinishedHome()
    {
        LinuxHome.PollRevocations?.Invoke(); // Rücknahmen laufen schon während des Programms und ohne Rücksicht auf die Sitzung
        if (finishedHomes.IsEmpty)
        {
            return; // der Normalfall, ohne Sperre
        }

        while (finishedHomes.TryTake() is { } home)
        {
            if (LinuxHome.Adopt is not { } adopt)
            {
                continue; // ohne Zuordnung verworfen wie bisher; der nächste Start desselben Kontos holt sie nach (LinuxHome.Prepare)
            }

            string[] names = new string[home.Folders.Length];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = home.Folders[i].Name;
            }

            adopt(home.Account, names);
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
}
#endif
