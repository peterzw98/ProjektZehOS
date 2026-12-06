using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Native;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>#831 Paket 6: Vollbild im Desktop (ganzer Bildschirm ohne Taskleiste, Esc/F4 über die Textshell, Menü beendet es).</summary>
[TestClass]
public sealed class DesktopFullscreenTests
{
    private sealed class Sink : IZehosWindowSink
    {
        public readonly System.Collections.Generic.List<int> Fullscreen = [];

        public void Event(int type, int code, int x, int y)
        {
            if (type == ZehosDeviceProtocol.EventFullscreen) Fullscreen.Add(code);
        }

        public void Closed() { }
        public void PresentReady() { }
    }

    private static (Desktop Desktop, Window Window, Sink Sink, PixelSurface Surface, int[] Pixels) Enter()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var pixels = new int[1024 * 768];
        var surface = new PixelSurface(1024, 768, pixels);
        var sink = new Sink();
        var app = (NativeWindowApp)new NativeWindowHost().Open("Probe", 4, 2, sink)!;
        Assert.AreEqual(-11L, app.Present(new uint[8], 4, 2, false, null));
        var window = new Window("Probe", 20, 30, 300, 200, app);
        desktop.Windows.Add(window);
        desktop.Render(surface, 0, 500, 300, PointerButtons.None);
        // Rotes Bild 4x2: im Vollbild 1024x512, senkrecht mittig (Zeilen 128 bis 639).
        uint[] red = [0xff0000, 0xff0000, 0xff0000, 0xff0000, 0xff0000, 0xff0000, 0xff0000, 0xff0000];
        Assert.AreEqual(0L, app.Present(red, 4, 2, false, null));
        Assert.IsTrue(app.SetFullscreen(true));
        desktop.Update(10);
        Assert.AreSame(window, desktop.Windows.FullscreenWindow);
        return (desktop, window, sink, surface, pixels);
    }

    [TestMethod]
    public void Render_ShowsOnlyContentOverWholeScreen()
    {
        var (desktop, _, _, surface, pixels) = Enter();
        // Zeiger außerhalb der geprüften Punkte.
        desktop.Render(surface, 20, 1000, 10, PointerButtons.None);
        Assert.AreEqual(unchecked((int)0xffff0000), pixels[400 * 1024 + 5], "Inhalt bis an den linken Rand, ohne Rahmen");
        Assert.AreEqual(unchecked((int)0xff000000), pixels[760 * 1024 + 512], "Taskleistenfläche gehört dem Fenster (schwarzer Rand)");
        Assert.AreEqual(unchecked((int)0xff000000), pixels[40 * 1024 + 100], "kein Titel, kein Hintergrund");
    }

    [TestMethod]
    public void Escape_LeadsToTextShellAndSuspendRestoresFrame()
    {
        var (desktop, window, sink, _, _) = Enter();
        Assert.IsFalse(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)), "Esc bleibt bei ZehOS");
        desktop.Suspend();
        Assert.IsNull(desktop.Windows.FullscreenWindow);
        Assert.IsFalse(window.IsFullscreen);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void TaskbarArea_DoesNotReachTaskbar()
    {
        var (desktop, window, _, _, _) = Enter();
        for (int x = 0; x < 1024; x += 16)
        {
            desktop.Handle(new(InputEventType.PointerDown, X: x, Y: 740, Button: PointerButtons.Left));
            desktop.Handle(new(InputEventType.PointerUp, X: x, Y: 740, Button: PointerButtons.Left));
        }
        Assert.AreSame(window, desktop.Windows.FullscreenWindow);
        Assert.IsFalse(window.IsMinimized);
        Assert.IsFalse(desktop.CloseMenu(), "Startknopf liegt unter dem Vollbild");
    }

    [TestMethod]
    public void AltF1_EndsFullscreenAndOpensMenu()
    {
        var (desktop, _, sink, _, _) = Enter();
        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Alt));
        Assert.IsNull(desktop.Windows.FullscreenWindow);
        Assert.IsTrue(desktop.CloseMenu());
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }

    [TestMethod]
    public void Resize_EndsFullscreen()
    {
        var (desktop, _, sink, _, _) = Enter();
        desktop.Resize(1280, 800);
        Assert.IsNull(desktop.Windows.FullscreenWindow);
        CollectionAssert.AreEqual(new[] { 1, 0 }, sink.Fullscreen);
    }
}
