using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>N5-H: Menü bei gleicher id in Format 1 und 2, Rückfall auf v1 und <c>run --pkg &lt;id&gt; --wasm</c>.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ExternalApplicationListTests
{
    private static ExternalApplication Wasm(string id) => new(id, id + "-wasm", _ => null);
    private static ExternalApplication Native(string id) => new(id, id + "-native", _ => null, _ => null);

    [TestMethod]
    public void Merge_SameIdInBothFormats_NativeWinsAndWasmIsShadowed()
    {
        var merged = ExternalApplicationList.Merge([Wasm("rechner"), Wasm("doom")], [Native("rechner")], ["rechner"]);
        Assert.AreEqual(3, merged.Length);
        Assert.IsTrue(merged.Single(app => app.Name == "rechner-wasm").Shadowed);
        Assert.IsFalse(merged.Single(app => app.Name == "doom-wasm").Shadowed);
        Assert.IsFalse(merged.Single(app => app.Name == "rechner-native").Shadowed);
    }

    [TestMethod]
    public void Merge_NativeIndexMissingOrBroken_WasmStaysInMenu()
    {
        var merged = ExternalApplicationList.Merge([Wasm("rechner")], [], []);
        Assert.AreEqual(1, merged.Length);
        Assert.IsFalse(merged[0].Shadowed);
    }

    [TestMethod]
    public void Merge_AfterNativeRemoved_WasmShowsAgain()
    {
        var wasm = new[] { Wasm("rechner") };
        Assert.IsTrue(ExternalApplicationList.Merge(wasm, [Native("rechner")], ["rechner"])[0].Shadowed);
        Assert.IsFalse(ExternalApplicationList.Merge(wasm, [], [])[0].Shadowed);
    }

    [TestMethod]
    public void WasmLaunchRequests_AreQueuedInOrderAndBounded()
    {
        WasmLaunchRequests.Clear();
        Assert.IsFalse(WasmLaunchRequests.Request("ohne-desktop"));
        WasmLaunchRequests.MarkDesktopActive();
        for (int index = 0; index < 8; index++) Assert.IsTrue(WasmLaunchRequests.Request("a" + index));
        Assert.IsFalse(WasmLaunchRequests.Request("zu viel"));
        Assert.IsTrue(WasmLaunchRequests.TryTake(out string first));
        Assert.AreEqual("a0", first);
        WasmLaunchRequests.Clear();
        Assert.IsFalse(WasmLaunchRequests.TryTake(out _));
    }

    [TestMethod]
    public void IsWasmRunRequest_OnlyIdFormIsIntercepted()
    {
        Assert.IsTrue(WasmLaunchRequests.IsWasmRunRequest(["--pkg", "rechner", "--wasm"]));
        // Pfad mit / ist ein natives Programm, --wasm ist sein Argument (Review #792 P3).
        Assert.IsFalse(WasmLaunchRequests.IsWasmRunRequest(["--pkg", "/usr/bin/rechner", "--wasm"]));
        Assert.IsFalse(WasmLaunchRequests.IsWasmRunRequest(["--pkg", "usr/bin/rechner", "--wasm"]));
        Assert.IsFalse(WasmLaunchRequests.IsWasmRunRequest(["--pkg", "Rechner", "--wasm"]));
        Assert.IsFalse(WasmLaunchRequests.IsWasmRunRequest(["--pkg", "rechner"]));
        Assert.IsFalse(WasmLaunchRequests.IsWasmRunRequest(["--pkg", "rechner", "--wasm", "x"]));
        Assert.IsFalse(WasmLaunchRequests.IsWasmRunRequest(["rechner", "--wasm"]));
    }

    [TestMethod]
    public void Desktop_ShadowedWasm_NotInMenuButStartsOnRequest()
    {
        WasmLaunchRequests.Clear();
        int created = 0;
        var shadowed = new ExternalApplication("rechner", "Rechner", _ => { created++; return new CaptureOpenProbe(); }, Shadowed: true);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [shadowed]);
        desktop.Update(0);
        Assert.AreEqual(0, desktop.Windows.Count);
        Assert.IsTrue(WasmLaunchRequests.Request("rechner"));
        desktop.Update(10);
        Assert.AreEqual(1, created);
        Assert.AreEqual(1, desktop.Windows.Count);
    }

    [TestMethod]
    public void Desktop_Suspend_DropsPendingAndRefusesNewRequests()
    {
        // Review #792 P3(2): nach F4 lag eine Anforderung bis zur Rückkehr in den Desktop und öffnete dann unerwartet.
        WasmLaunchRequests.Clear();
        int created = 0;
        var shadowed = new ExternalApplication("rechner", "Rechner", _ => { created++; return new CaptureOpenProbe(); }, Shadowed: true);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [shadowed]);
        desktop.Update(0);
        Assert.IsTrue(WasmLaunchRequests.Request("rechner"));
        desktop.Suspend();
        Assert.IsFalse(WasmLaunchRequests.Request("rechner"));
        Assert.IsFalse(WasmLaunchRequests.TryTake(out _));
        desktop.Update(10);
        Assert.AreEqual(0, created);
        Assert.AreEqual(0, desktop.Windows.Count);
        Assert.IsTrue(WasmLaunchRequests.Request("rechner"));
        desktop.Update(20);
        Assert.AreEqual(1, created);
    }

    [TestMethod]
    public void Desktop_RequestedWasm_FailureIsShownInStartMenu()
    {
        // Review #792 P3(1): Das Terminal meldet nur die Anforderung; ein Fehlschlag muss im Desktop sichtbar sein.
        WasmLaunchRequests.Clear();
        var busy = new ExternalApplication("rechner", "Rechner", _ => null, Shadowed: true);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [busy]);
        desktop.Update(0);
        Assert.IsTrue(WasmLaunchRequests.Request("rechner"));
        desktop.Update(10);
        Assert.AreEqual(0, desktop.Windows.Count);
        Assert.AreEqual("Es laeuft bereits eine Paket-App; zuerst beenden.", MenuStatus(desktop));
    }

    private static string MenuStatus(Desktop desktop) =>
        (string)typeof(Desktop).GetField("menuStatus", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(desktop)!;

    private sealed class CaptureOpenProbe : IApplication
    {
        public bool CapturesPointer => false;
        public void Start() { }
        public void Handle(InputEvent value) { }
        public void Update(long milliseconds) { }
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) { }
        public void Close() { }
    }
}
