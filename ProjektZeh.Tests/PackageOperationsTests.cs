using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

// Bedienbarkeit S6: Kern PackageOperations (Liste, Entfernen) gegen dasselbe Testrepo wie die pkg-Shelltests; deshalb Teil dieser Klasse.
public sealed partial class PackageIndex2Tests
{
    private (PackageOperations Operations, PackageStore V1, PackageService2 Native) Operations(Action<string>? step = null)
    {
        var (_, service) = Installed(step);
        var v1 = new PackageStore(Root, Trust, Kernel);
        InstallWasmDirectly(v1, PublishWasm("tetris", "0.4.0"));
        var operations = new PackageOperations(v1, service,
            () => ResultObjectFactory.CreateFailure<IPackageSource>(ResultCode.Failure, "keine Quelle im Test"), linuxRun: true);
        return (operations, v1, service);
    }

    private static string List(PackageOperations operations)
    {
        var installed = operations.Installed();
        Assert.IsTrue(installed.IsOK(), installed.Status.Message);
        return string.Join(",", installed.Value!.Select(item => $"{item.Id} {item.Version} {(item.Native ? "nativ" : "wasm")}"));
    }

    [TestMethod]
    public void Installed_ListsBothStores()
    {
        var (operations, _, _) = Operations();
        Assert.AreEqual("app 1.0.0-r1 nativ,libfoo 1.0.0-r1 nativ,musl 1.2.5-r1 nativ,tetris 0.4.0 wasm", List(operations));
    }

    [TestMethod]
    public void Remove_NativePackage_Removes()
    {
        var (operations, _, _) = Operations();
        var removed = operations.Remove("app", CancellationToken.None);
        Assert.IsTrue(removed.IsOK(), removed.Status.Message);
        Assert.AreEqual("app entfernt (nativ).", removed.Value);
        Assert.AreEqual("libfoo 1.0.0-r1 nativ,musl 1.2.5-r1 nativ,tetris 0.4.0 wasm", List(operations));
        // Abhaengigkeit eines anderen Pakets: der Dienst lehnt ab, das ist ein Fehler, keine Meldung.
        var blocked = operations.Remove("musl", CancellationToken.None);
        Assert.IsFalse(blocked.IsOK());
        StringAssert.Contains(blocked.Status.Message, "libfoo");
    }

    [TestMethod]
    public void Remove_WasmOnly_Removes()
    {
        var (operations, v1, _) = Operations();
        var removed = operations.Remove("tetris", CancellationToken.None);
        Assert.IsTrue(removed.IsOK(), removed.Status.Message);
        Assert.AreEqual("Paket tetris entfernt.", removed.Value);
        Assert.AreEqual(0, v1.ReadInstalled().Value!.Length);
    }

    [TestMethod]
    public void Remove_InvalidId_Rejected()
    {
        var (operations, _, _) = Operations();
        var removed = operations.Remove("Ungueltig!", CancellationToken.None);
        Assert.AreEqual(ResultCode.InvalidArgument, removed.Status.Code);
        Assert.AreEqual("Ungueltige Paketkennung.", removed.Status.Message);
        Assert.AreEqual(ResultCode.NotFound, operations.Remove("fehlt", CancellationToken.None).Status.Code);
    }

    [TestMethod]
    public void Remove_RunningWasmPackage_Fails()
    {
        var (operations, v1, _) = Operations();
        Assert.IsTrue(v1.Acquire("tetris").IsOK());
        var removed = operations.Remove("tetris", CancellationToken.None);
        Assert.IsFalse(removed.IsOK());
        StringAssert.Contains(removed.Status.Message, "laeuft gerade");
        v1.Release("tetris");
        Assert.IsTrue(operations.Remove("tetris", CancellationToken.None).IsOK());
    }

    [TestMethod]
    public void Remove_WhileOtherJobRuns_ServiceRejects()
    {
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool hold = false;
        var (operations, _, service) = Operations(step =>
        {
            if (!Volatile.Read(ref hold)) return;
            reached.Set();
            release.Wait(10000);
        });
        Volatile.Write(ref hold, true);
        var other = Task.Run(() => service.Remove("app", CancellationToken.None));
        Assert.IsTrue(reached.Wait(10000), "Der erste Auftrag erreicht keinen Schritt.");
        var removed = operations.Remove("app", CancellationToken.None);
        release.Set();
        Assert.IsTrue(other.Wait(10000));
        Assert.IsFalse(removed.IsOK());
        Assert.AreEqual("Paketdienst v2 bearbeitet gerade einen Auftrag.", removed.Status.Message);
        Assert.IsTrue(other.Result.IsOK(), other.Result.Status.Message);
    }
}
