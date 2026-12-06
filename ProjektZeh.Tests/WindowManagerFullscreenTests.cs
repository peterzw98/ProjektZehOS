using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Native;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests;

/// <summary>#831 Paket 6: Vollbild nativer Fenster im <see cref="WindowManager"/> (Grenzen, Eingabe ohne Titel, Ende bei Wechsel, Schließen, Auflösung).</summary>
[TestClass]
public sealed class WindowManagerFullscreenTests
{
    private sealed class Sink : IZehosWindowSink
    {
        public readonly List<int> Fullscreen = [];
        public readonly List<(int Type, int Code, int X, int Y)> Events = [];

        public void Event(int type, int code, int x, int y)
        {
            lock (Events)
            {
                Events.Add((type, code, x, y));
                if (type == ZehosDeviceProtocol.EventFullscreen) Fullscreen.Add(code);
            }
        }

        public void Closed() { }
        public void PresentReady() { }
    }

    private static readonly PixelSurface Surface = new(64, 64, new int[64 * 64]);

    // Taskleiste wie im Desktop: Fensterfläche 800x544, Bildschirm 800x600.
    private static WindowManager Manager() => new(800, 544, 600);

    private static (Window Window, NativeWindowApp App, Sink Sink) OpenReady(WindowManager manager, NativeWindowHost host, int x = 40, int y = 30)
    {
        var sink = new Sink();
        var app = (NativeWindowApp)host.Open("Probe", 4, 2, sink)!;
        // Erstes Bild ohne Warten meldet das Fenster an; eine aktive Zeichnung macht es bereit (Fokus).
        Assert.AreEqual(-11L, app.Present(new uint[8], 4, 2, false, null));
        var window = new Window("Probe", x, y, 300, 200, app);
        manager.Add(window);
        app.Draw(Surface, 0, 0, 64, 64, true);
        return (window, app, sink);
    }

    private static Window Enter(WindowManager manager, NativeWindowHost host, out NativeWindowApp app, out Sink sink)
    {
        (Window window, app, sink) = OpenReady(manager, host);
        Assert.IsTrue(app.SetFullscreen(true));
        manager.Update(0);
        Assert.AreSame(window, manager.FullscreenWindow);
        return window;
    }

    [TestMethod]
    public void Request_CoversWholeScreenIncludingTaskbarAndKeepsFrame()
    {
        var manager = Manager();
        Window window = Enter(manager, new NativeWindowHost(), out _, out Sink sink);
        Assert.AreEqual((0, 0, 800, 600), (window.ContentX, window.ContentY, window.ContentWidth, window.ContentHeight));
        Assert.AreEqual((40, 30, 300, 200), (window.X, window.Y, window.Width, window.Height), "Rahmen bleibt für die Rückkehr");
        CollectionAssert.AreEqual(new[] { 1 }, sink.Fullscreen);
        Assert.IsFalse(window.ContainsClose(window.X + window.Width - 20, window.Y + 20), "keine Titelschaltflächen im Vollbild");
    }

    [TestMethod]
    public void ProgramExit_RestoresFrameAndReportsZero()
    {
        var manager = Manager();
        Window window = Enter(manager, new NativeWindowHost(), out NativeWindowApp app, out Sink sink);
        Assert.IsTrue(app.SetFullscreen(false));
        manager.Update(1);
        Assert.IsNull(manager.FullscreenWindow);
        Assert.AreEqual((41, 70, 298, 159), (window.ContentX, window.ContentY, window.ContentWidth, window.ContentHeight));
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void Pointer_GoesToContentWithoutTitleOrEdgeHandling()
    {
        var manager = Manager();
        Window window = Enter(manager, new NativeWindowHost(), out NativeWindowApp app, out _);
        // Früher Titelleiste (Verschieben) und Schließen-Schaltfläche; im Vollbild nur Inhalt.
        manager.Handle(new(InputEventType.PointerDown, X: window.X + window.Width - 20, Y: window.Y + 20, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerMove, X: 700, Y: 580));
        manager.Handle(new(InputEventType.PointerUp, X: 700, Y: 580, Button: PointerButtons.Left));
        Assert.AreEqual(1, manager.Count, "nicht geschlossen");
        Assert.AreEqual((40, 30), (window.X, window.Y), "nicht verschoben");
        Assert.IsFalse(manager.HasPointerCapture && !manager.HasAppPointerCapture, "kein Ziehen des Desktops");
        Assert.AreSame(window, manager.FullscreenWindow);
        Assert.IsFalse(app.IsCloseRequested);
    }

    [TestMethod]
    public void NewWindow_EndsFullscreen()
    {
        var manager = Manager();
        var host = new NativeWindowHost();
        Window window = Enter(manager, host, out _, out Sink sink);
        manager.Add(new Window("Zweites", 10, 10, 200, 150, new WindowManagerTests.ProbeApp()));
        Assert.IsNull(manager.FullscreenWindow);
        Assert.IsFalse(window.IsFullscreen);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void Cycle_ToOtherWindow_EndsFullscreen()
    {
        var manager = Manager();
        var host = new NativeWindowHost();
        manager.Add(new Window("Erstes", 10, 10, 200, 150, new WindowManagerTests.ProbeApp()));
        Enter(manager, host, out _, out Sink sink);
        manager.Cycle();
        Assert.IsNull(manager.FullscreenWindow);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void SwitchWorkspace_EndsFullscreen()
    {
        var manager = Manager();
        Enter(manager, new NativeWindowHost(), out _, out Sink sink);
        manager.SwitchWorkspace(1);
        Assert.IsNull(manager.FullscreenWindow);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void Resolution_EndsFullscreenBeforeResize()
    {
        var manager = Manager();
        Window window = Enter(manager, new NativeWindowHost(), out _, out Sink sink);
        manager.Resize(1024, 712, 768);
        Assert.IsNull(manager.FullscreenWindow);
        Assert.IsFalse(window.IsFullscreen);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
        // Neue Anforderung nutzt die neue Bildschirmgröße.
        app(window).Draw(Surface, 0, 0, 64, 64, true);
        Assert.IsTrue(app(window).SetFullscreen(true));
        manager.Update(2);
        Assert.AreEqual((1024, 768), (window.ContentWidth, window.ContentHeight));

        static NativeWindowApp app(Window w) => (NativeWindowApp)w.Application;
    }

    [TestMethod]
    public void Close_ClearsFullscreenWithoutEvent()
    {
        var manager = Manager();
        Window window = Enter(manager, new NativeWindowHost(), out _, out Sink sink);
        manager.RequestClose(window);
        Assert.AreEqual(0, manager.Count);
        Assert.IsNull(manager.FullscreenWindow);
        CollectionAssert.AreEqual(new[] { 1 }, sink.Fullscreen, "geschlossenes Fenster bekommt kein Ereignis mehr");
    }

    [TestMethod]
    public void CloseAll_ClearsFullscreen()
    {
        var manager = Manager();
        Enter(manager, new NativeWindowHost(), out _, out _);
        manager.CloseAll();
        Assert.IsNull(manager.FullscreenWindow);
    }

    [TestMethod]
    public void Request_FromInactiveWindow_IsRejectedWithZero()
    {
        var manager = Manager();
        var host = new NativeWindowHost();
        (Window first, NativeWindowApp app, Sink sink) = OpenReady(manager, host);
        // Wunsch kommt an, solange das Fenster Fokus hat; vor der Übernahme wird ein anderes Fenster aktiv.
        Assert.IsTrue(app.SetFullscreen(true));
        manager.Add(new Window("Zweites", 10, 10, 200, 150, new WindowManagerTests.ProbeApp()));
        manager.Update(0);
        Assert.IsNull(manager.FullscreenWindow);
        Assert.IsFalse(first.IsFullscreen);
        CollectionAssert.AreEqual(new[] { 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void Minimize_EndsFullscreen()
    {
        var manager = Manager();
        Window window = Enter(manager, new NativeWindowHost(), out _, out Sink sink);
        manager.ToggleTask(window);
        Assert.IsTrue(window.IsMinimized);
        Assert.IsNull(manager.FullscreenWindow);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void Keys_StillReachFullscreenWindow()
    {
        var manager = Manager();
        Enter(manager, new NativeWindowHost(), out _, out Sink sink);
        manager.Handle(new(InputEventType.KeyDown, KeyCode: 30));
        lock (sink.Events) Assert.IsTrue(sink.Events.Exists(e => e.Type == 1 && e.Code == 30));
    }

    [TestMethod]
    public void ExitFullscreen_WithoutFullscreen_DoesNothing()
    {
        var manager = Manager();
        (_, _, Sink sink) = OpenReady(manager, new NativeWindowHost());
        manager.ExitFullscreen();
        Assert.AreEqual(0, sink.Fullscreen.Count);
    }
}
