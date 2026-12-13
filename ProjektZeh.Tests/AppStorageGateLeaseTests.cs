using System;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class AppStorageGateLeaseTests
{
    [TestCleanup]
    public void Cleanup() => AppStorageGate.Release();

    [TestMethod]
    public void MigrationUsesTheSameGateAsAppOperationsAndReleaseCannotUnlockIt()
    {
        AppStorageGate.Release();
        using var migration = AppStorageGate.TryLockSource();
        Assert.IsNotNull(migration);
        AppStorageGate.Release();
        Assert.IsTrue(AppStorageGate.IsBlocked);
        Assert.IsTrue(AppStorageGate.IsMigrationLocked);
        Assert.IsNull(AppStorageGate.TryBeginWrite());
        Assert.IsFalse(AppStorageGate.TryBlock());
        Assert.AreEqual(-1, AppStorageGate.Run(() => throw new AssertFailedException("Kein App-Schreiben waehrend Migration."), -1));
    }

    [TestMethod]
    public void ExistingVolumeBlockCannotBeBorrowedAsMigrationOwnership()
    {
        AppStorageGate.Block();
        Assert.IsNull(AppStorageGate.TryLockSource());
        Assert.IsFalse(AppStorageGate.IsMigrationLocked);
        AppStorageGate.Release();
        using var migration = AppStorageGate.TryLockSource();
        Assert.IsNotNull(migration);
    }

    [TestMethod]
    public void ActiveAppOperationPreventsMigration()
    {
        AppStorageGate.Release();
        Assert.AreEqual(7, AppStorageGate.Run(() =>
        {
            Assert.IsNull(AppStorageGate.TryLockSource());
            return 7;
        }, -1));
        using var migration = AppStorageGate.TryLockSource();
        Assert.IsNotNull(migration);
    }

    [TestMethod]
    public void UnmountCanRefuseWithoutWaitingForAnExistingWriter()
    {
        AppStorageGate.Release();
        using var writer = AppStorageGate.TryBeginWrite();
        Assert.IsNotNull(writer);
        bool? acquired = null;
        var thread = new Thread(() => acquired = AppStorageGate.TryBlock());
        thread.Start();
        Assert.IsTrue(thread.Join(2000), "Ein belegter Schreiber darf den Aufrufer nicht warten lassen.");
        Assert.AreEqual(false, acquired);
        Assert.IsFalse(AppStorageGate.IsBlocked);
    }

    [TestMethod]
    public void LinuxRunHoldBlocksUnmountUntilReleasedAndLeavesNoLeaseBehind()
    {
        // Review #862, Befund 4: Ein Linux-Lauf mit Home oder Datenwurzel hält /data; disk unmount und die Energieaktionen lehnen so lange
        // ab. Genommen beim Start auf einem Thread, frei am Laufende auf einem anderen.
        AppStorageGate.Release();
        var hold = new ProjektZeh.Processes.LinuxDataHold();
        var run = new object();
        Func<IDisposable?> begin = () => AppStorageGate.TryBeginWrite("Linux-Programm");
        Assert.IsTrue(hold.TryTake(run, begin));
        Assert.IsTrue(hold.Held);
        Assert.AreEqual(1, hold.Count);
        Assert.IsFalse(AppStorageGate.TryBlock(), "Aushängen lehnt ab, solange der Lauf hält");
        Assert.AreEqual("Linux-Programm", AppStorageGate.BusyDescription);

        // L1b: Derselbe Besitzer bekommt keine zweite Lease und lässt die überzählige nicht liegen: Nach der einen Freigabe ist /data frei.
        Assert.IsFalse(hold.TryTake(run, begin));
        Assert.AreEqual(1, hold.Count);
        var thread = new Thread(() => { hold.Release(run); hold.Release(run); });
        thread.Start();
        Assert.IsTrue(thread.Join(2000));
        Assert.IsFalse(hold.Held);
        Assert.IsTrue(AppStorageGate.TryBlock(), "nach der Freigabe (auch doppelt) darf das Aushängen sperren");

        Assert.IsFalse(hold.TryTake(run, begin), "während des Aushängens bekommt kein Lauf /data");
        Assert.IsFalse(hold.Held);
    }

    [TestMethod]
    public void DataGateAdmitsSeveralWriteLeasesAndEachOneKeepsUnmountOut()
    {
        // L1b, Schritt 1: Jeder Lauf hält eine eigene Lease. Menüstarts nehmen sie alle auf der Hauptschleife (gleicher Thread, im Gate
        // gezählt), Shellstarts auf verschiedenen Threads; frei werden sie am Laufende auf dem Thread des Laufs.
        AppStorageGate.Release();
        IDisposable? a = AppStorageGate.TryBeginWrite("Linux-Programm");
        IDisposable? b = AppStorageGate.TryBeginWrite("Linux-Programm");
        IDisposable? c = null;
        var other = new Thread(() => c = AppStorageGate.TryBeginWrite("Linux-Programm"));
        other.Start();
        Assert.IsTrue(other.Join(2000));
        Assert.IsNotNull(a);
        Assert.IsNotNull(b);
        Assert.IsNotNull(c);

        // Freigabe auf einem dritten Thread; jede verbleibende Lease hält das Aushängen und die Migration fern.
        var releaser = new Thread(() => a!.Dispose());
        releaser.Start();
        Assert.IsTrue(releaser.Join(2000));
        Assert.IsFalse(AppStorageGate.TryBlock(), "zweite Lease desselben Threads hält noch");
        Assert.IsNull(AppStorageGate.TryLockSource(), "auch die Migration wartet");
        b!.Dispose();
        Assert.IsFalse(AppStorageGate.TryBlock(), "Lease des anderen Threads hält noch");
        c!.Dispose();
        c.Dispose(); // doppelt wirkungslos
        Assert.IsTrue(AppStorageGate.TryBlock(), "nach der letzten Lease darf das Aushängen sperren");
    }

    [TestMethod]
    public void LinuxRunHoldKeepsDataUntilTheLastRunEndsAndAFailedStartNeverReleasesAnotherRun()
    {
        // L1b (N3, V5 und A6): Zwei Läufe halten je eine Lease; endet einer, bleibt /data gehalten. Ein gescheiterter Start räumt nur
        // seine eigene ab, nie die eines laufenden Programms.
        AppStorageGate.Release();
        var hold = new ProjektZeh.Processes.LinuxDataHold();
        object first = new(), second = new(), failed = new();
        Func<IDisposable?> begin = () => AppStorageGate.TryBeginWrite("Linux-Programm");
        Assert.IsTrue(hold.TryTake(first, begin));
        Assert.IsTrue(hold.TryTake(second, begin), "ein zweiter Lauf darf /data ebenfalls halten");
        Assert.AreEqual(2, hold.Count);

        hold.Release(failed); // Startfehler ohne eigene Lease
        Assert.AreEqual(2, hold.Count, "fremde Leases bleiben");

        hold.Release(first);
        Assert.IsTrue(hold.Held, "der zweite Lauf hält weiter");
        Assert.IsFalse(AppStorageGate.TryBlock(), "Aushängen lehnt ab, solange noch ein Lauf hält");

        hold.Release(second);
        Assert.IsFalse(hold.Held);
        Assert.AreEqual(0, hold.Count);
        Assert.IsTrue(AppStorageGate.TryBlock());
        Assert.IsFalse(hold.TryTake(failed, begin), "gesperrtes /data liefert false");
        Assert.AreEqual(0, hold.Count);
    }

    [TestMethod]
    public void FinishedRunsQueueKeepsEveryEntryInOrder()
    {
        // L1b (N3, V4): Enden zwei Läufe verschiedener Konten vor der Abfrage der Hauptschleife, geht keiner verloren.
        var queue = new ProjektZeh.Processes.LinuxRunHandoff<string>();
        Assert.IsTrue(queue.IsEmpty);
        Assert.IsNull(queue.TryTake());
        var writers = new Thread[2];
        writers[0] = new Thread(() => queue.Post("anna"));
        writers[1] = new Thread(() => queue.Post("bert"));
        writers[0].Start();
        Assert.IsTrue(writers[0].Join(2000));
        writers[1].Start();
        Assert.IsTrue(writers[1].Join(2000));
        Assert.IsFalse(queue.IsEmpty);
        Assert.AreEqual("anna", queue.TryTake());
        Assert.AreEqual("bert", queue.TryTake());
        Assert.IsNull(queue.TryTake());
        Assert.IsTrue(queue.IsEmpty);
    }

    [TestMethod]
    public void LinuxRunHoldsDataForEveryPackageRunAndDataRootButNotForTheBareMemoryRun()
    {
        // Review #862, Befund 3: ClassiCube hat capability=storage ohne files; Paketdateien und /save liegen trotzdem auf /data.
        Assert.IsTrue(ProjektZeh.Processes.LinuxDataHold.Needed(hasRoot: false, hasPackageLease: true), "Paketlauf ohne Home");
        Assert.IsTrue(ProjektZeh.Processes.LinuxDataHold.Needed(hasRoot: true, hasPackageLease: false), "Datenwurzel");
        Assert.IsTrue(ProjektZeh.Processes.LinuxDataHold.Needed(hasRoot: true, hasPackageLease: true));
        Assert.IsFalse(ProjektZeh.Processes.LinuxDataHold.Needed(hasRoot: false, hasPackageLease: false), "Lauf nur im Arbeitsspeicher");
    }
}
