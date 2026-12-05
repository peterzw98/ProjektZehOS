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
        Func<IDisposable?> begin = () => AppStorageGate.TryBeginWrite("Linux-Programm");
        Assert.IsTrue(hold.TryTake(begin));
        Assert.IsTrue(hold.Held);
        Assert.IsFalse(AppStorageGate.TryBlock(), "Aushängen lehnt ab, solange der Lauf hält");
        Assert.AreEqual("Linux-Programm", AppStorageGate.BusyDescription);

        // Ein zweiter Versuch bekommt den Platz nicht und darf seine Lease nicht liegen lassen: Nach der einen Freigabe ist /data frei.
        Assert.IsFalse(hold.TryTake(begin));
        var thread = new Thread(() => { hold.Release(); hold.Release(); });
        thread.Start();
        Assert.IsTrue(thread.Join(2000));
        Assert.IsFalse(hold.Held);
        Assert.IsTrue(AppStorageGate.TryBlock(), "nach der Freigabe (auch doppelt) darf das Aushängen sperren");

        Assert.IsFalse(hold.TryTake(begin), "während des Aushängens bekommt kein Lauf /data");
        Assert.IsFalse(hold.Held);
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
