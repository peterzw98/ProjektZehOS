using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class WindowManagerTests
{
    [TestMethod]
    public void Maximize_Twice_RestoresGeometryAndKeepsTaskbarSpace()
    {
        var manager = new WindowManager(400, 300);
        var window = new Window("Test", 20, 30, 180, 150, new ProbeApp());
        manager.Add(window);
        manager.Handle(new(InputEventType.PointerDown, X: 152, Y: 46, Button: PointerButtons.Left));
        Assert.AreEqual(400, window.Width);
        Assert.AreEqual(300, window.Height);
        manager.Handle(new(InputEventType.PointerDown, X: 352, Y: 16, Button: PointerButtons.Left));
        Assert.AreEqual(20, window.X);
        Assert.AreEqual(30, window.Y);
        Assert.AreEqual(180, window.Width);
        Assert.AreEqual(150, window.Height);
    }

    [TestMethod]
    public void Minimize_RemovesKeyboardFocusWithoutClosingApplication()
    {
        var manager = new WindowManager(400, 300);
        var app = new ProbeApp();
        manager.Add(new Window("Test", 20, 30, 180, 150, app));
        manager.Handle(new(InputEventType.PointerDown, X: 120, Y: 46, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.IsNull(manager.ActiveWindow);
        Assert.AreEqual(1, manager.Count);
        Assert.AreEqual(0, app.Closes);
        Assert.IsFalse(app.Events.Exists(e => e.Type == InputEventType.Text));
    }

    [TestMethod]
    public void Resize_BottomRight_ClampsToWorkspaceAndResetStopsCapture()
    {
        var manager = new WindowManager(400, 300);
        var window = new Window("Test", 20, 30, 180, 150, new ProbeApp());
        manager.Add(window);
        manager.Handle(new(InputEventType.PointerDown, X: 199, Y: 179, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerMove, X: 900, Y: 900));
        Assert.AreEqual(380, window.Width);
        Assert.AreEqual(270, window.Height);
        manager.Reset();
        manager.Handle(new(InputEventType.PointerMove, X: 50, Y: 50));
        Assert.AreEqual(380, window.Width);
    }

    [TestMethod]
    public void Focus_OverlappingWindows_OnlyTopmostReceivesKeysAndText()
    {
        var manager = new WindowManager(400, 300);
        var back = new ProbeApp();
        var front = new ProbeApp();
        var first = new Window("First", 10, 10, 180, 150, back);
        var second = new Window("Second", 80, 80, 180, 150, front);
        manager.Add(first);
        manager.Add(second);
        manager.Handle(new(InputEventType.PointerDown, X: 100, Y: 130, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.Text, Character: 'a'));
        Assert.AreSame(second, manager.ActiveWindow);
        Assert.AreEqual(1, front.Events.FindAll(e => e.Type == InputEventType.Text).Count);
        Assert.AreEqual(0, back.Events.FindAll(e => e.Type == InputEventType.Text).Count);

        manager.Handle(new(InputEventType.PointerUp, X: 100, Y: 130, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerDown, X: 20, Y: 60, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.KeyDown, KeyCode: 30));
        Assert.AreSame(first, manager.ActiveWindow);
        Assert.AreEqual(InputEventType.Reset, front.Events[^1].Type);
        Assert.AreEqual(InputEventType.KeyDown, back.Events[^1].Type);
        Assert.AreEqual(1, back.Starts);
        Assert.AreEqual(1, front.Starts);
    }

    [TestMethod]
    public void Drag_OutsideTitleAndOtherButtonRelease_KeepsCaptureUntilLeftRelease()
    {
        var manager = new WindowManager(400, 300);
        var window = new Window("Drag", 10, 10, 180, 150, new ProbeApp());
        manager.Add(window);
        manager.Handle(new(InputEventType.PointerDown, X: 30, Y: 20, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerMove, X: 300, Y: 260));
        Assert.AreEqual(220, window.X);
        Assert.AreEqual(150, window.Y);
        manager.Handle(new(InputEventType.PointerUp, X: 300, Y: 260, Button: PointerButtons.Right));
        manager.Handle(new(InputEventType.PointerMove, X: 90, Y: 80));
        Assert.AreEqual(70, window.X);
        Assert.AreEqual(70, window.Y);
        manager.Handle(new(InputEventType.PointerUp, X: 90, Y: 80, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerMove, X: 0, Y: 0));
        Assert.AreEqual(70, window.X);
    }

    [TestMethod]
    public void Reset_DuringDrag_CancelsCaptureAndResetsApplication()
    {
        var app = new ProbeApp();
        var manager = new WindowManager(400, 300);
        var window = new Window("Reset", 10, 10, 180, 150, app);
        manager.Add(window);
        manager.Handle(new(InputEventType.PointerDown, X: 30, Y: 20, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.Reset));
        manager.Handle(new(InputEventType.PointerMove, X: 100, Y: 100));
        Assert.AreEqual(10, window.X);
        Assert.IsTrue(app.Events.Exists(e => e.Type == InputEventType.Reset));
    }

    [TestMethod]
    public void Close_ActiveAndLastWindow_ReleasesAppAndAllowsEmptyDesktop()
    {
        var manager = new WindowManager(400, 300);
        var app = new ProbeApp();
        var first = new Window("Back", 10, 10, 180, 150, new ProbeApp());
        manager.Add(first);
        manager.Add(new Window("Close", 80, 80, 180, 150, app));
        manager.Handle(new(InputEventType.PointerDown, X: 245, Y: 92, Button: PointerButtons.Left));
        Assert.AreEqual(1, manager.Count);
        Assert.AreEqual(1, app.Closes);
        Assert.AreSame(first, manager.ActiveWindow);
        manager.Handle(new(InputEventType.PointerDown, X: 175, Y: 22, Button: PointerButtons.Left));
        Assert.AreEqual(0, manager.Count);
        Assert.IsNull(manager.ActiveWindow);
        manager.Handle(new(InputEventType.Text, Character: 'a'));
        manager.Reset();
    }

    [TestMethod]
    public void Render_ClipsContentsAndDrawsWindowsBackToFront()
    {
        var pixels = new int[400 * 300];
        var surface = new PixelSurface(400, 300, pixels);
        var manager = new WindowManager(400, 300);
        var first = new Window("Back", 10, 10, 180, 150, new ProbeApp { Color = 7 });
        var second = new Window("Front", 80, 80, 180, 150, new ProbeApp { Color = 9 });
        manager.Add(first);
        manager.Add(second);
        manager.Render(surface, new byte[256], 8, 1);
        Assert.AreEqual(0, pixels[0]);
        Assert.AreEqual(7, pixels[60 * 400 + 20]);
        Assert.AreEqual(9, pixels[130 * 400 + 100]);
        Assert.AreNotEqual(7, pixels[10 * 400 + 10]);
        Assert.AreNotEqual(9, pixels[80 * 400 + 80]);
        manager.Handle(new(InputEventType.PointerDown, X: 20, Y: 60, Button: PointerButtons.Left));
        manager.Render(surface, new byte[256], 8, 1);
        Assert.AreEqual(7, pixels[130 * 400 + 100]);
    }

    [TestMethod]
    public void Add_ExtremePosition_ClampsAndRejectsInvalidSizesAndDuplicates()
    {
        var manager = new WindowManager(400, 300);
        var window = new Window("Edges", int.MaxValue, int.MinValue, 180, 150, new ProbeApp());
        manager.Add(window);
        Assert.AreEqual(220, window.X);
        Assert.AreEqual(0, window.Y);
        Assert.ThrowsException<ArgumentException>(() => manager.Add(window));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            manager.Add(new Window("Too large", 0, 0, 401, 150, new ProbeApp())));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            new Window("Too small", 0, 0, 1, 1, new ProbeApp()));
    }

    [DataTestMethod]
    [DataRow(2)]
    [DataRow(4)]
    public void ContentCapture_DeliversReleaseOutsideWindowForEveryButton(int buttonValue)
    {
        var button = (PointerButtons)buttonValue;
        var app = new ProbeApp();
        var manager = new WindowManager(400, 300);
        var window = new Window("Capture", 10, 10, 180, 150, app);
        manager.Add(window);
        manager.Handle(new(InputEventType.PointerDown, X: 30, Y: 60, Button: button));
        Assert.IsTrue(manager.HasPointerCapture);
        manager.Handle(new(InputEventType.PointerUp, X: 390, Y: 290, Button: button));
        Assert.AreEqual(InputEventType.PointerUp, app.Events[^1].Type);
        Assert.AreEqual(button, app.Events[^1].Button);
        Assert.AreEqual(390 - window.ContentX, app.Events[^1].X);
        Assert.IsFalse(manager.HasPointerCapture);
    }

    [TestMethod]
    public void ContentCapture_WaitsForLastButtonAndResetClearsHeldButtons()
    {
        var app = new ProbeApp();
        var manager = new WindowManager(400, 300);
        manager.Add(new Window("Capture", 10, 10, 180, 150, app));
        manager.Handle(new(InputEventType.PointerDown, X: 30, Y: 60, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerDown, X: 390, Y: 290, Button: PointerButtons.Right));
        manager.Handle(new(InputEventType.PointerUp, X: 390, Y: 290, Button: PointerButtons.Left));
        Assert.IsTrue(manager.HasPointerCapture);
        manager.Handle(new(InputEventType.PointerUp, X: 390, Y: 290, Button: PointerButtons.Right));
        Assert.AreEqual(InputEventType.PointerUp, app.Events[^1].Type);
        Assert.AreEqual(PointerButtons.Right, app.Events[^1].Button);
        Assert.IsFalse(manager.HasPointerCapture);
        manager.Handle(new(InputEventType.PointerDown, X: 30, Y: 60, Button: PointerButtons.Middle));
        manager.Reset();
        manager.Handle(new(InputEventType.PointerDown, X: 30, Y: 60, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerUp, X: 390, Y: 290, Button: PointerButtons.Left));
        Assert.IsFalse(manager.HasPointerCapture);
    }

    [TestMethod]
    public void CapturingAppReceivesAllPointerEventsUntilItReleases()
    {
        var manager = new WindowManager(600, 300);
        var other = new ProbeApp();
        var grabbing = new ProbeApp();
        var otherWindow = new Window("A", 20, 30, 180, 150, other);
        var grabbingWindow = new Window("B", 300, 30, 180, 150, grabbing);
        manager.Add(otherWindow);
        manager.Add(grabbingWindow);
        grabbing.CapturesPointer = true;
        manager.Handle(new(InputEventType.PointerMove, X: 5, Y: 250));
        manager.Handle(new(InputEventType.PointerDown, X: 100, Y: 100, Button: PointerButtons.Left));
        Assert.AreSame(grabbingWindow, manager.ActiveWindow, "Ein Klick auf ein anderes Fenster wechselt nicht.");
        Assert.IsFalse(other.Events.Exists(e => e.Type is InputEventType.PointerMove or InputEventType.PointerDown));
        Assert.AreEqual(new InputEvent(InputEventType.PointerMove, X: 5 - grabbingWindow.ContentX, Y: 250 - grabbingWindow.ContentY),
            grabbing.Events.Find(e => e.Type == InputEventType.PointerMove));
        Assert.IsTrue(grabbing.Events.Exists(e => e.Type == InputEventType.PointerDown));
        grabbing.CapturesPointer = false;
        manager.Handle(new(InputEventType.PointerUp, X: 100, Y: 100, Button: PointerButtons.Left));
        manager.Handle(new(InputEventType.PointerDown, X: 100, Y: 100, Button: PointerButtons.Left));
        Assert.AreSame(otherWindow, manager.ActiveWindow);
    }

    [TestMethod]
    public void RequestCloseAll_NoUnsavedWork_ReturnsTrue_AsksNoWindow()
    {
        var manager = new WindowManager(400, 300);
        var first = new GuardApp();
        var second = new GuardApp();
        manager.Add(new Window("Eins", 20, 30, 180, 150, first));
        manager.Add(new Window("Zwei", 40, 50, 180, 150, second));
        Assert.IsTrue(manager.RequestCloseAll());
        Assert.AreEqual(2, manager.Count);
        Assert.AreEqual(0, first.CloseRequests + second.CloseRequests);
        Assert.AreEqual(0, first.Closes + second.Closes);
    }

    [TestMethod]
    public void RequestCloseAll_OneUnsaved_ActivatesItAndStops()
    {
        var manager = new WindowManager(400, 300);
        var back = new GuardApp { HasUnsavedWork = true };
        var middle = new GuardApp { HasUnsavedWork = true };
        var front = new GuardApp();
        manager.Add(new Window("Hinten", 20, 30, 180, 150, back));
        var middleWindow = new Window("Mitte", 40, 50, 180, 150, middle);
        manager.Add(middleWindow);
        manager.Add(new Window("Vorn", 60, 70, 180, 150, front));
        Assert.IsFalse(manager.RequestCloseAll());
        Assert.AreSame(middleWindow, manager.ActiveWindow, "Das vorderste Fenster mit Arbeit kommt nach vorn.");
        Assert.AreEqual(1, middle.CloseRequests);
        Assert.AreEqual(0, back.CloseRequests, "Nach dem ersten Fenster mit Arbeit wird nicht weiter gefragt.");
        Assert.AreEqual(0, front.CloseRequests, "Fenster ohne Arbeit werden nicht gefragt.");
        Assert.AreEqual(3, manager.Count);
        Assert.AreEqual(0, back.Closes + middle.Closes + front.Closes);
    }

    [TestMethod]
    public void RequestCloseAll_UnsavedOnOtherWorkspace_SwitchesWorkspace()
    {
        var manager = new WindowManager(400, 300);
        var editor = new GuardApp { HasUnsavedWork = true };
        var editorWindow = new Window("Editor", 20, 30, 180, 150, editor);
        manager.Add(editorWindow);
        manager.SwitchWorkspace(2);
        manager.Add(new Window("Andere", 40, 50, 180, 150, new GuardApp()));
        Assert.IsFalse(manager.RequestCloseAll());
        Assert.AreEqual(0, manager.CurrentWorkspace);
        Assert.AreSame(editorWindow, manager.ActiveWindow);
        Assert.AreEqual(1, editor.CloseRequests);
    }

    [TestMethod]
    public void RequestCloseAll_MinimizedUnsaved_IsRestored()
    {
        var manager = new WindowManager(400, 300);
        var editor = new GuardApp { HasUnsavedWork = true };
        var editorWindow = new Window("Editor", 20, 30, 180, 150, editor);
        manager.Add(editorWindow);
        manager.ToggleTask(editorWindow);
        Assert.IsTrue(editorWindow.IsMinimized);
        Assert.IsNull(manager.ActiveWindow);
        Assert.IsFalse(manager.RequestCloseAll());
        Assert.IsFalse(editorWindow.IsMinimized);
        Assert.AreSame(editorWindow, manager.ActiveWindow);
        Assert.AreEqual(1, editor.CloseRequests);
    }

    [TestMethod]
    public void RequestCloseAll_NativeInFront_DirtyEditorBehind_NativeNotClosed()
    {
        var manager = new WindowManager(400, 300);
        var editor = new GuardApp { HasUnsavedWork = true };
        // Wie NativeWindowApp: RequestClose meldet dem Programm das Schliessen und liefert immer true.
        var native = new GuardApp { ClosesOnRequest = true };
        var editorWindow = new Window("Editor", 20, 30, 180, 150, editor);
        manager.Add(editorWindow);
        manager.Add(new Window("Nativ", 40, 50, 180, 150, native));
        Assert.IsFalse(manager.RequestCloseAll());
        Assert.AreEqual(0, native.CloseRequests, "Das native Programm darf vom Abmelden nichts erfahren.");
        Assert.AreEqual(0, native.Closes);
        Assert.AreEqual(2, manager.Count);
        Assert.AreSame(editorWindow, manager.ActiveWindow);
    }

    // Rueckfrage wie der Editor: Mit Arbeit liefert RequestClose false (die App zeigt ihre Frage), sonst true.
    private sealed class GuardApp : IApplication
    {
        public bool HasUnsavedWork { get; set; }
        public bool ClosesOnRequest { get; init; }
        public int CloseRequests { get; private set; }
        public int Closes { get; private set; }
        public void Start() { }
        public void Handle(InputEvent value) { }
        public void Update(long milliseconds) { }
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) { }
        public bool RequestClose()
        {
            CloseRequests++;
            return ClosesOnRequest || !HasUnsavedWork;
        }
        public void Close() => Closes++;
    }

    internal sealed class ProbeApp : IApplication
    {
        public readonly List<InputEvent> Events = [];
        public int Starts { get; private set; }
        public int Closes { get; private set; }
        public int Color { get; init; }
        public bool CapturesPointer { get; set; }
        public void Start() => Starts++;
        public void Handle(InputEvent value) => Events.Add(value);
        public void Update(long milliseconds) { }
        public void Resize(int width, int height) { }
        public void Close() => Closes++;
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) =>
            surface.FillRectangle(int.MinValue / 2, int.MinValue / 2, int.MaxValue, int.MaxValue, Color);
    }
}
