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
    public void NamedLongHoldBlocksUnmountUntilReleasedFromAnotherThreadAndIsRefusedWhileBlocked()
    {
        // Linux-Lauf: Hold beim Start auf einem Thread, Freigabe am Laufende auf einem anderen (Befund 862/4).
        AppStorageGate.Release();
        IDisposable? hold = AppStorageGate.TryBeginWrite("Linux-Programm");
        Assert.IsNotNull(hold);
        Assert.IsFalse(AppStorageGate.TryBlock());
        Assert.AreEqual("Linux-Programm", AppStorageGate.BusyDescription);
        var thread = new Thread(() => { hold.Dispose(); hold.Dispose(); });
        thread.Start();
        Assert.IsTrue(thread.Join(2000));
        Assert.IsTrue(AppStorageGate.TryBlock(), "Nach der Freigabe (auch doppelt) darf das Aushaengen sperren.");
        Assert.IsNull(AppStorageGate.TryBeginWrite("Linux-Programm"), "Waehrend des Aushaengens darf kein Lauf /data halten.");
    }
}
