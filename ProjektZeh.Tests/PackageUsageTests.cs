using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;

namespace ProjektZeh.Tests;

/// <summary>
/// N3-B3: Nutzungszaehlung je Paketversion. Ein Upgrade entfernt alte Versionen sofort, wenn niemand sie gebunden hat; ein laufendes
/// Programm behaelt seine Dateien, bis es freigibt, und erst die Bereinigung danach entfernt sie. Reconcile beim Einbinden laesst
/// gebundene Versionen liegen.
/// </summary>
public sealed partial class PackageIndex2Tests
{
    private string[] MuslVersions() =>
        Directory.Exists(Path.Combine(Root, "v2", "musl"))
            ? Directory.GetDirectories(Path.Combine(Root, "v2", "musl")).Select(path => Path.GetFileName(path)!).Order().ToArray()
            : [];

    private static readonly PackageVersion2 MuslR1Version = Version("1.2.5-r1");
    private static readonly PackageVersion2 MuslR2Version = Version("1.2.5-r2");

    private static PackageVersion2 Version(string text)
    {
        Assert.IsTrue(PackageVersion2.TryParse(text, out var version));
        return version;
    }

    [TestMethod]
    public void UpgradeWithoutRunningProgramRemovesOldVersionAtOnce()
    {
        var (store, service) = Installed();
        Assert.AreEqual(1, store.Users("musl", MuslR1Version), "Der veroeffentlichte Stand haelt seine Versionen.");

        UpgradeMusl(service);
        CollectionAssert.AreEqual(new[] { "1.2.5-r2" }, MuslVersions());
        Assert.AreEqual(0, store.Users("musl", MuslR1Version));
        Assert.AreEqual(1, store.Users("musl", MuslR2Version));
        Assert.IsFalse(service.CollectPending);
    }

    [TestMethod]
    public void RunningProgramKeepsOldFilesUntilLastReleaseThenCollectRemovesThem()
    {
        var (store, service) = Installed();
        var first = service.Bind().Value!;
        var second = service.Bind().Value!;

        UpgradeMusl(service);
        // Der Auftrag hat nach dem Wechsel aufgeraeumt, r1 aber liegen lassen: Zwei Laeufe lesen noch daraus.
        CollectionAssert.AreEqual(new[] { "1.2.5-r1", "1.2.5-r2" }, MuslVersions());
        Assert.AreEqual(1, store.Users("musl", MuslR1Version), "Ein Nutzer je lebendem Stand, nicht je Lauf.");
        Assert.AreEqual("musl r1", ReadAll(RootOf(first.Index, out _), "/usr/lib64/libc.so"));

        first.Dispose();
        Assert.IsFalse(service.CollectPending, "Der zweite Lauf haelt r1 noch.");
        Assert.IsTrue(service.CollectUnused().IsOK());
        CollectionAssert.AreEqual(new[] { "1.2.5-r1", "1.2.5-r2" }, MuslVersions());
        Assert.AreEqual("musl r1", ReadAll(RootOf(second.Index, out _), "/usr/lib64/libc.so"));

        second.Dispose();
        second.Dispose(); // doppelte Freigabe zaehlt nicht doppelt
        Assert.IsTrue(service.CollectPending);
        Assert.AreEqual(0, store.Users("musl", MuslR1Version));
        Assert.IsTrue(service.CollectUnused().IsOK());
        Assert.IsFalse(service.CollectPending);
        CollectionAssert.AreEqual(new[] { "1.2.5-r2" }, MuslVersions());
        // libfoo und app sind in beiden Staenden gleich und bleiben; der neue Stand startet weiter.
        Assert.AreEqual(1, store.Users("libfoo", Version("1.0.0-r1")));
        using var next = service.Bind().Value!;
        Assert.AreEqual("musl r2 neu", ReadAll(RootOf(next.Index, out _), "/usr/lib64/libc.so"));
    }

    [TestMethod]
    public void ReconcileAtMountKeepsVersionsOfRunningPrograms()
    {
        var (store, service) = Installed();
        var lease = service.Bind().Value!;
        UpgradeMusl(service);

        // Einbinden (disk mount) waehrend des Laufs: volles Reconcile, aber r1 bleibt, weil der Lauf es gebunden hat.
        Assert.IsTrue(service.Reconcile().IsOK());
        CollectionAssert.AreEqual(new[] { "1.2.5-r1", "1.2.5-r2" }, MuslVersions());
        Assert.IsTrue(store.Reconcile().IsOK(), "Auch der Store allein entfernt nichts Gebundenes.");
        CollectionAssert.AreEqual(new[] { "1.2.5-r1", "1.2.5-r2" }, MuslVersions());
        Assert.AreEqual("musl r1", ReadAll(RootOf(lease.Index, out _), "/usr/lib64/libc.so"));

        lease.Dispose();
        Assert.IsTrue(service.Reconcile().IsOK());
        CollectionAssert.AreEqual(new[] { "1.2.5-r2" }, MuslVersions());
        Assert.IsFalse(service.CollectPending, "Reconcile beim Einbinden erledigt auch die Vormerkung.");
    }

    [TestMethod]
    public void ReleaseDuringJobIsCleanedByTheJobAndCollectWaitsForIt()
    {
        PackageService2? service = null;
        PackageIndexLease? lease = null;
        string? collectDuringJob = null;
        var (store, created) = Installed(step =>
        {
            if (lease == null) return;
            // Mitten im Auftrag endet der Lauf (vor dem neuen Stand); vorgemerkt wird erst mit dessen Veroeffentlichung, und eine
            // Bereinigung von aussen kommt dann nicht durch, weil der Auftrag laeuft.
            if (step == "index") lease.Dispose();
            if (step == "aufraeumen")
            {
                Assert.IsTrue(service!.CollectPending);
                collectDuringJob = service.CollectUnused().Message;
            }
        });
        service = created;
        lease = service.Bind().Value!;
        UpgradeMusl(service);

        StringAssert.Contains(collectDuringJob, "bearbeitet gerade");
        // Der Auftrag hat nach dem Veroeffentlichen des neuen Stands selbst aufgeraeumt.
        Assert.IsFalse(service.CollectPending);
        Assert.AreEqual(0, store.Users("musl", MuslR1Version));
        CollectionAssert.AreEqual(new[] { "1.2.5-r2" }, MuslVersions());
        Assert.AreEqual(0, service.BoundUsers().Length);
    }

    [TestMethod]
    public void FailedIndexRebuildReleasesPublishedStandButKeepsBoundOne()
    {
        var (store, service) = Installed();
        string manifest = Path.Combine(Root, "v2", "app", "1.0.0-r1", "manifest");
        byte[] intact = File.ReadAllBytes(manifest);
        Assert.AreEqual(1, store.Users("musl", MuslR1Version));

        // Ohne Lauf: Der Fehlbau veroeffentlicht keinen Index und gibt den alten Stand sofort frei (kein Leck ueber die Zaehlung).
        File.AppendAllText(manifest, "x");
        Assert.IsFalse(service.RefreshIndex().IsOK());
        Assert.AreEqual(0, store.Users("musl", MuslR1Version));
        Assert.AreEqual(0, store.Users("app", Version("1.0.0-r1")));
        Assert.IsFalse(service.Bind().IsOK(), "Ohne Index startet nichts.");
        File.WriteAllBytes(manifest, intact);
        Assert.IsTrue(service.RefreshIndex().IsOK());
        Assert.AreEqual(1, store.Users("musl", MuslR1Version), "Der neu gebaute Stand zaehlt wieder genau einmal.");

        // Mit Lauf: Der gebundene Stand bleibt gezaehlt, bis der Lauf freigibt, auch wenn kein Index mehr gilt.
        var lease = service.Bind().Value!;
        File.AppendAllText(manifest, "x");
        Assert.IsFalse(service.RefreshIndex().IsOK());
        Assert.AreEqual(1, store.Users("musl", MuslR1Version));
        Assert.AreEqual("musl r1", ReadAll(RootOf(lease.Index, out _), "/usr/lib64/libc.so"));
        lease.Dispose();
        lease.Dispose();
        Assert.AreEqual(0, store.Users("musl", MuslR1Version));
        Assert.AreEqual(0, service.BoundUsers().Length);
    }

    [TestMethod]
    public void DoubleDisposeOfOneLeaseDoesNotReleaseTheOtherRunningProgram()
    {
        var (store, service) = Installed();
        var first = service.Bind().Value!;
        var second = service.Bind().Value!;
        UpgradeMusl(service);

        // Doppelte Freigabe des ersten Laufs (Absturzpfad und normales Ende) darf den Stand des zweiten nicht mitfreigeben.
        first.Dispose();
        first.Dispose();
        Assert.AreEqual(1, store.Users("musl", MuslR1Version));
        Assert.IsFalse(service.CollectPending);
        Assert.IsTrue(service.CollectUnused().IsOK());
        Assert.IsTrue(service.Reconcile().IsOK());
        CollectionAssert.AreEqual(new[] { "1.2.5-r1", "1.2.5-r2" }, MuslVersions());
        Assert.AreEqual("musl r1", ReadAll(RootOf(second.Index, out _), "/usr/lib64/libc.so"));

        second.Dispose();
        Assert.AreEqual(0, store.Users("musl", MuslR1Version));
        Assert.IsTrue(service.CollectUnused().IsOK());
        CollectionAssert.AreEqual(new[] { "1.2.5-r2" }, MuslVersions());
    }

    // #862 Befund 5: Entfernt und neu installiert, waehrend ein Lauf die Version noch gebunden hat.
    private (PackageStore2 Store, PackageService2 Service, PackageIndexLease Lease) RemovedWhileRunning()
    {
        var (store, service) = Installed();
        var lease = service.Bind().Value!;
        Assert.IsTrue(service.Remove("app", CancellationToken.None).IsOK());
        Assert.AreEqual(1, store.Users("app", Version("1.0.0-r1")), "Der Lauf haelt app weiter.");
        Assert.IsTrue(Directory.Exists(Path.Combine(Root, "v2", "app", "1.0.0-r1")));
        return (store, service, lease);
    }

    [TestMethod]
    public void ReinstallOfBoundVersionReusesItsFilesUnchanged()
    {
        var (store, service, lease) = RemovedWhileRunning();
        // Die Quelle hat die Paketdateien nicht mehr: Gelingt die Installation, wurde der gebundene Ordner nur geprueft, nicht neu geschrieben.
        Directory.Delete(Path.Combine(Repo, "app", "1.0.0-r1", "files"), true);
        var installed = service.Install(new DirectoryPackageSource(Repo), ["app"], CancellationToken.None);
        Assert.IsTrue(installed.IsOK(), installed.Status.Message);
        Assert.AreEqual("app r1", ReadAll(RootOf(lease.Index, out _), "/usr/bin/app"));
        using var next = service.Bind().Value!;
        Assert.AreEqual("app r1", ReadAll(RootOf(next.Index, out _), "/usr/bin/app"));
        lease.Dispose();
        Assert.IsTrue(service.CollectUnused().IsOK());
        Assert.IsTrue(Directory.Exists(Path.Combine(Root, "v2", "app", "1.0.0-r1")), "Wieder aktiv: bleibt.");
        Assert.AreEqual(1, store.Users("app", Version("1.0.0-r1")));
    }

    [TestMethod]
    public void ReinstallOfBoundVersionWithOtherManifestIsRejectedAndKeepsFiles()
    {
        var (_, service, lease) = RemovedWhileRunning();
        // Dieselbe Version neu herausgegeben (anderer Inhalt, anderes Manifest): Sie darf den Ordner des Laufs nicht ersetzen.
        var changed = AppR1 with { Files = [("usr/bin/app", "app r1 anders", true), ("usr/share/app/readme", "lies", false)] };
        Directory.Delete(Path.Combine(Repo, "app", "1.0.0-r1"), true);
        Publish(changed);
        PublishCatalog(2, MuslR1, FooR1, changed);
        Assert.IsTrue(service.Update(new DirectoryPackageSource(Repo), CancellationToken.None).IsOK());
        var installed = service.Install(new DirectoryPackageSource(Repo), ["app"], CancellationToken.None);
        Assert.IsFalse(installed.IsOK());
        StringAssert.Contains(installed.Status.Message, "laufenden Programm");
        Assert.AreEqual("app r1", ReadAll(RootOf(lease.Index, out _), "/usr/bin/app"));
        Assert.IsTrue(PackageIndex2.Verify(lease.Index.Resolve("/usr/bin/app").Value!, CancellationToken.None).IsOK());
        lease.Dispose();
        // Nach dem Ende des Laufs ist der Weg frei: Die Bereinigung entfernt r1, die neue Herausgabe laesst sich installieren.
        Assert.IsTrue(service.CollectUnused().IsOK());
        installed = service.Install(new DirectoryPackageSource(Repo), ["app"], CancellationToken.None);
        Assert.IsTrue(installed.IsOK(), installed.Status.Message);
        using var next = service.Bind().Value!;
        Assert.AreEqual("app r1 anders", ReadAll(RootOf(next.Index, out _), "/usr/bin/app"));
    }

    [TestMethod]
    public void ReinstallOfDamagedBoundVersionIsRejectedWithoutDeleting()
    {
        var (_, service, lease) = RemovedWhileRunning();
        string readme = Path.Combine(Root, "v2", "app", "1.0.0-r1", "files", "usr", "share", "app", "readme");
        File.WriteAllText(readme, "veraendert", Encoding.ASCII);
        var installed = service.Install(new DirectoryPackageSource(Repo), ["app"], CancellationToken.None);
        Assert.IsFalse(installed.IsOK());
        StringAssert.Contains(installed.Status.Message, "laufenden Programm");
        Assert.AreEqual("veraendert", File.ReadAllText(readme), "Nichts geloescht oder neu geschrieben.");
        Assert.AreEqual("app r1", ReadAll(RootOf(lease.Index, out _), "/usr/bin/app"));
        lease.Dispose();
    }
}
