using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Apps.Native;
using ProjektZeh.Apps.Pong;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Apps.Terminal;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Apps;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DesktopTests
{
    // Bedienbarkeit G2: Pixelstand der Popups vor dem Herausloesen von UiPopupMenu; der Umbau darf kein Pixel aendern.
    [TestMethod]
    public void PowerPopup_Open_KeepsPixelHash()
    {
        using var scenario = new DesktopScenario();
        scenario.Chord(PhysicalKey.Alt, PhysicalKey.F1);
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Tab);
        string menuOnly = scenario.Hash();
        scenario.Key(PhysicalKey.Enter);
        scenario.Key(PhysicalKey.Down);
        Assert.AreNotEqual(menuOnly, scenario.Hash(), "Das Popup ist offen.");
        Assert.AreEqual("741964d87aabd32972d0dc77d00e239727cd0724d72497d09f1a01dfa8751958", scenario.Hash());
    }

    [TestMethod]
    public void TilePopup_Open_KeepsPixelHash()
    {
        using var scenario = new DesktopScenario();
        scenario.Chord(PhysicalKey.Alt, PhysicalKey.F1);
        scenario.Key(PhysicalKey.Tab);
        string menuOnly = scenario.Hash();
        scenario.Chord(PhysicalKey.LeftShift, PhysicalKey.F10);
        Assert.AreNotEqual(menuOnly, scenario.Hash(), "Das Popup ist offen.");
        Assert.AreEqual("84c47fa012f76682e2e3813973b06a7f3d00518bce16ad224f0620deb1d4f1ab", scenario.Hash());
    }

    private sealed class NativeKeys : IZehosWindowSink
    {
        public readonly System.Collections.Generic.List<(int Type, int Key)> Events = [];

        public void Event(int type, int code, int x, int y)
        {
            if (type is 1 or 2) Events.Add((type, code));
        }

        public void Closed() { }

        public void PresentReady() { }
    }

    [TestMethod]
    public void AltNavigation_ReachesNativeWindowButDesktopShortcutsTakePriority()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var keys = new NativeKeys();
        var app = (NativeWindowApp)new NativeWindowHost().Open("Probe", 300, 200, keys)!;
        desktop.Windows.Add(new Window("Probe", 20, 30, 300, 200, app));

        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Left));
        desktop.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Left));
        desktop.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Alt));
        CollectionAssert.AreEqual(new[] { (1, (int)PhysicalKey.Alt), (1, (int)PhysicalKey.Left),
            (2, (int)PhysicalKey.Left), (2, (int)PhysicalKey.Alt) }, keys.Events);

        keys.Events.Clear();
        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Alt));
        Assert.IsTrue(desktop.CloseMenu());
        CollectionAssert.AreEqual(new[] { (1, (int)PhysicalKey.Alt), (2, (int)PhysicalKey.Alt) }, keys.Events);
    }

    [TestMethod]
    public void AltNavigation_ReleasesAltOnFocusChangeAndClose()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var keys = new NativeKeys();
        var otherKeys = new NativeKeys();
        var host = new NativeWindowHost();
        var other = new Window("Andere", 340, 30, 300, 200, (NativeWindowApp)host.Open("Andere", 300, 200, otherKeys)!);
        var window = new Window("Probe", 20, 30, 300, 200, (NativeWindowApp)host.Open("Probe", 300, 200, keys)!);
        desktop.Windows.Add(other);
        desktop.Windows.Add(window);

        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Alt));
        Assert.AreSame(other, desktop.Windows.ActiveWindow);
        CollectionAssert.AreEqual(new[] { (1, (int)PhysicalKey.Alt), (2, (int)PhysicalKey.Alt) }, keys.Events);
        Assert.AreEqual(0, otherKeys.Events.Count);

        desktop.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Alt));
        desktop.Windows.RequestClose(other);
        desktop.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Alt));
        CollectionAssert.AreEqual(new[] { (1, (int)PhysicalKey.Alt), (2, (int)PhysicalKey.Alt) }, otherKeys.Events);
        Assert.AreSame(window, desktop.Windows.ActiveWindow);
        Assert.AreEqual(2, keys.Events.Count);
    }

    [TestMethod]
    public void Escape_WithAppCaptureReachesAppBeforeRecovery()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var app = new CaptureProbeApp();
        app.Input.SetCapture(true);
        desktop.Windows.Add(new Window("Probe", 20, 30, 300, 200, app));
        var escape = new InputEvent(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape);
        Assert.IsTrue(desktop.HandleEscape(escape));
        Assert.IsFalse(app.Input.IsCaptured);
        Assert.IsTrue(app.Input.TryRead(out var received));
        Assert.AreEqual(new AppInputEvent(AppInputEventType.KeyDown, (byte)PhysicalKey.Escape), received);
        Assert.IsTrue(desktop.HandleEscape(escape with { IsRepeat = true }));
        Assert.IsFalse(desktop.HandleEscape(escape));
    }

    [TestMethod]
    public void DesktopPointerIsHiddenWhileAppCapturesAndReturnsAfterRelease()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var app = new CaptureProbeApp();
        desktop.Windows.Add(new Window("Probe", 20, 30, 300, 200, app));
        var pixels = new int[1024 * 768];
        var surface = new PixelSurface(1024, 768, pixels);
        // Zeiger ueber dem Hintergrund, ausserhalb des Fensters: dort liegt sonst nur Zeigerfarbe ueber dem Bild.
        const int x = 700, y = 400;
        int PointerPixelCount()
        {
            desktop.Render(surface, 1000, x, y, PointerButtons.None);
            int white = 0;
            for (int row = 0; row < 15; row++)
                for (int column = 0; column < 8; column++)
                    if (pixels[(y + row) * 1024 + x + column] == -1) white++;
            return white;
        }
        Assert.IsTrue(PointerPixelCount() > 0);
        app.Input.SetCapture(true);
        Assert.AreEqual(0, PointerPixelCount());
        app.Input.SetCapture(false);
        Assert.IsTrue(PointerPixelCount() > 0);
    }

    [TestMethod]
    public void Suspend_ReleasesAppPointerCaptureSoTheDesktopPointerReturns()
    {
        // F4 verlaesst die Grafik ueber Suspend; die Eingabe der Apps wird dabei zurueckgesetzt.
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var app = new CaptureProbeApp();
        app.Input.SetCapture(true);
        desktop.Windows.Add(new Window("Probe", 20, 30, 300, 200, app));
        Assert.IsTrue(desktop.Windows.HasAppPointerCapture);
        desktop.Suspend();
        Assert.IsFalse(app.Input.IsCaptured);
        Assert.IsFalse(desktop.Windows.HasAppPointerCapture);
    }

    [TestMethod]
    public void Escape_ClosesMenuOpenedDuringAppCaptureBeforeRecovery()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var app = new CaptureProbeApp();
        app.Input.SetCapture(true);
        desktop.Windows.Add(new Window("Probe", 20, 30, 300, 200, app));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        Assert.IsFalse(app.Input.IsCaptured);
        while (app.Input.TryRead(out _)) { }
        var escape = new InputEvent(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape);
        Assert.IsTrue(desktop.HandleEscape(escape));
        // Das Menue hat den Fang schon beendet; geprueft wird vor allem, dass Esc das Menue schliesst statt zur Textshell zu fuehren.
        while (app.Input.TryRead(out var received)) Assert.AreNotEqual(AppInputEventType.KeyDown, received.Type);
        Assert.IsFalse(desktop.CloseMenu());
        Assert.IsFalse(desktop.HandleEscape(escape));
    }

    [TestMethod]
    public void Escape_DuringWindowDragDoesNotGoToApp()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var window = desktop.Windows.ActiveWindow!;
        desktop.Handle(new(InputEventType.PointerDown, X: window.X + 20, Y: window.Y + 10, Button: PointerButtons.Left));
        Assert.IsTrue(desktop.Windows.HasPointerCapture);
        Assert.IsFalse(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
    }

    private sealed class CaptureProbeApp : IApplication
    {
        public AppInputBuffer Input { get; } = new();
        public bool CapturesPointer => Input.IsCaptured;
        public void Start() { }
        public void Handle(InputEvent value) => Input.Handle(value);
        public void Update(long milliseconds) { }
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) { }
        public void Close() { }
    }

    [TestMethod]
    public void ContentCapture_SecondButtonOverTaskbarDoesNotOpenMenu()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenPong();
        var window = desktop.Windows.ActiveWindow!;
        desktop.Handle(new(InputEventType.PointerDown, X: window.ContentX + 20, Y: window.ContentY + 20, Button: PointerButtons.Right));
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        Assert.IsFalse(desktop.CloseMenu());
        desktop.Handle(new(InputEventType.PointerUp, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Right));
        Assert.IsTrue(desktop.Windows.HasPointerCapture);
        desktop.Handle(new(InputEventType.PointerUp, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        Assert.IsFalse(desktop.Windows.HasPointerCapture);
    }

    [TestMethod]
    public void AltDuringDrag_MouseReleaseStillEndsCapture()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var window = desktop.Windows.ActiveWindow!;
        desktop.Handle(new(InputEventType.PointerDown, X: window.X + 20, Y: window.Y + 10, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.PointerUp, X: 200, Y: 200, Button: PointerButtons.Left));
        Assert.IsFalse(desktop.Windows.HasPointerCapture);
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        int x = window.X;
        desktop.Handle(new(InputEventType.PointerMove, X: 400, Y: 300));
        Assert.AreEqual(x, window.X);
    }

    [TestMethod]
    public void WorkspaceSwitchDuringDrag_EndsCaptureAndLeavesWindowInPlace()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var window = desktop.Windows.ActiveWindow!;
        desktop.Handle(new(InputEventType.PointerDown, X: window.X + 20, Y: window.Y + 10, Button: PointerButtons.Left));
        Assert.IsTrue(desktop.Windows.HasPointerCapture);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        Assert.AreEqual(1, desktop.Windows.CurrentWorkspace);
        Assert.IsFalse(desktop.Windows.HasPointerCapture);
        int x = window.X, y = window.Y;
        desktop.Handle(new(InputEventType.PointerMove, X: 400, Y: 300));
        desktop.Handle(new(InputEventType.PointerUp, X: 400, Y: 300, Button: PointerButtons.Left));
        Assert.AreEqual((x, y, 0), (window.X, window.Y, window.Workspace));
    }

    [TestMethod]
    public void OpenMenu_PausesPongUntilWindowRegainsFocus()
    {
        var desktop = new Desktop(1024, 768, new byte[16384], 16, 32, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenPong();
        var game = ((PongApp)desktop.Windows.ActiveWindow!.Application).Game;
        var surface = new PixelSurface(1024, 768, new int[1024 * 768]);
        desktop.Render(surface, 0, 1000, 700, PointerButtons.None);
        desktop.Update(0); desktop.Update(100);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Render(surface, 200, 1000, 700, PointerButtons.None);
        double position = game.BallX;
        desktop.Update(200); desktop.Update(300);
        Assert.AreEqual(position, game.BallX);
        Assert.IsFalse(desktop.NeedsAnimation);
        desktop.CloseMenu();
        desktop.Render(surface, 400, 1000, 700, PointerButtons.None);
        desktop.Update(400); desktop.Update(500);
        Assert.AreNotEqual(position, game.BallX);
    }

    [DataTestMethod]
    [DataRow("Dateien")]
    [DataRow("Texteditor")]
    [DataRow("Pong")]
    public void Menu_SearchAndLaunch_PreservesMasterApplications(string name)
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        foreach (char character in name) desktop.Handle(new(InputEventType.Text, Character: character));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(1, desktop.Windows.Count);
        var window = desktop.Windows.ActiveWindow!;
        Assert.AreEqual(name, window.Title);
        Assert.IsTrue(window.Application is FileManagerApp or TextEditorApp or PongApp);
        desktop.Handle(new(InputEventType.PointerDown, X: window.X + window.Width - 48, Y: window.Y + 16, Button: PointerButtons.Left));
        Assert.IsTrue(window.IsMaximized);
        Assert.AreEqual(712, window.Height);
        desktop.Handle(new(InputEventType.PointerDown, X: window.X + window.Width - 80, Y: window.Y + 16, Button: PointerButtons.Left));
        Assert.IsTrue(window.IsMinimized);
        Assert.IsFalse(desktop.NeedsAnimation);
    }

    private static void LaunchFromMenu(Desktop desktop, string name)
    {
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        // Das Suchfeld behaelt seinen Text ueber das Schliessen hinweg.
        for (int index = 0; index < name.Length; index++) desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Backspace));
        foreach (char character in name) desktop.Handle(new(InputEventType.Text, Character: character));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
    }

    [TestMethod]
    public void Menu_PackageApp_StartsOnceAndSecondLaunchActivatesItsWindow()
    {
        int created = 0;
        var app = new ExternalApplication("probe", "Probe", _ => { created++; return new CaptureProbeApp(); });
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [app]);

        LaunchFromMenu(desktop, "Probe");
        Assert.AreEqual(1, created);
        Assert.AreEqual("Probe", desktop.Windows.ActiveWindow!.Title);

        Assert.IsTrue(desktop.OpenTerminal());
        Assert.AreNotEqual("Probe", desktop.Windows.ActiveWindow!.Title);
        LaunchFromMenu(desktop, "Probe");

        Assert.AreEqual(1, created, "Eine laufende Paket-App darf nicht ein zweites Mal gestartet werden.");
        Assert.AreEqual(2, desktop.Windows.Count);
        Assert.AreEqual("Probe", desktop.Windows.ActiveWindow!.Title);
    }

    // #966: Vom Desktopsymbol aus ist das Menü geschlossen; eine Meldung des Starts öffnet es, ein Start ohne Meldung nicht.
    [TestMethod]
    [DataRow("Wenig RAM: frei 377 MiB, Paket braucht 450.", true)]
    [DataRow(null, false)]
    public void DesktopIcon_NativeApp_ShowsLaunchNoticeInMenu(string? notice, bool opened)
    {
        int launched = 0;
        var app = new ExternalApplication("probe", "Probe", _ => null, _ => { launched++; return notice; });
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [app]);
        desktop.Preferences.Apply(desktop.Preferences.Settings with { Shortcuts = ["Probe"] });
        // Menü einmal öffnen und schließen: liest Paket-Apps und Verknüpfungen neu ein.
        LaunchFromMenu(desktop, "gibtesnicht");
        Assert.IsTrue(desktop.CloseMenu());

        for (int click = 0; click < 2; click++)
        {
            desktop.Update(1000 + click * 200);
            desktop.Handle(new(InputEventType.PointerDown, X: 60, Y: 58, Button: PointerButtons.Left));
            desktop.Handle(new(InputEventType.PointerUp, X: 60, Y: 58, Button: PointerButtons.Left));
        }

        Assert.AreEqual(1, launched);
        Assert.AreEqual(notice ?? "", desktop.MenuStatus);
        // Gehaltenes Enter vom Start des Symbols darf im gerade geöffneten Menü nichts starten.
        if (opened) desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter, IsRepeat: true));
        Assert.AreEqual(0, desktop.Windows.Count);
        Assert.AreEqual(opened, desktop.CloseMenu());
    }

    // G8: Ein vor den Umlauten gespeichertes Desktopsymbol "Einfuehrung" startet weiter die Einführung.
    [TestMethod]
    public void DesktopIcon_LegacyNameWithoutUmlaut_StillOpensIntro()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Preferences.Apply(desktop.Preferences.Settings with { Shortcuts = ["Einfuehrung"] });
        LaunchFromMenu(desktop, "gibtesnicht");
        Assert.IsTrue(desktop.CloseMenu());

        for (int click = 0; click < 2; click++)
        {
            desktop.Update(1000 + click * 200);
            desktop.Handle(new(InputEventType.PointerDown, X: 60, Y: 58, Button: PointerButtons.Left));
            desktop.Handle(new(InputEventType.PointerUp, X: 60, Y: 58, Button: PointerButtons.Left));
        }

        Assert.AreEqual(1, desktop.Windows.Count);
        Assert.AreEqual("Einführung", desktop.Windows.ActiveWindow!.Title);
    }

    // G8: Die Suche im Startmenü findet "Einführung" auch mit der Schreibweise ohne Umlaut (und mit Umlaut).
    [TestMethod]
    public void Menu_SearchWithoutUmlaut_FindsIntro()
    {
        Assert.IsTrue(Desktop.NameMatches("Einführung", "einfuehrung"));
        Assert.IsTrue(Desktop.NameMatches("Einführung", "einführ"));
        Assert.IsTrue(Desktop.NameMatches("Einführung", "ung"));
        Assert.IsFalse(Desktop.NameMatches("Einführung", "pong"));
        Assert.IsTrue(Desktop.SameName("Einfuehrung", "Einführung"));
        Assert.IsFalse(Desktop.SameName("Einfuehrung", "Terminal"));

        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        LaunchFromMenu(desktop, "einfuehrung");
        Assert.AreEqual(1, desktop.Windows.Count);
        Assert.AreEqual("Einführung", desktop.Windows.ActiveWindow!.Title);
    }

    [TestMethod]
    public void Menu_PackageAppWhileWorkerIsBusy_OpensNoWindowUntilWorkerIsFree()
    {
        bool busy = true;
        var app = new ExternalApplication("probe", "Probe", _ => busy ? null : new CaptureProbeApp());
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [app]);

        LaunchFromMenu(desktop, "Probe");
        Assert.AreEqual(0, desktop.Windows.Count);

        busy = false;
        desktop.CloseMenu();
        LaunchFromMenu(desktop, "Probe");
        Assert.AreEqual(1, desktop.Windows.Count);
        Assert.AreEqual("Probe", desktop.Windows.ActiveWindow!.Title);
    }

    [TestMethod]
    public void Menu_TwoLineStatus_ReservesRoomAndKeepsTriggeringTileVisible()
    {
        // Gastzeichen 16 x 32 wie bei 1024 x 768: zwei Kacheln je Zeile, drei Zeilen; die Meldung nimmt eine Zeile weg.
        var busy = new ExternalApplication("c", "Rechner", _ => null);
        var desktop = new Desktop(1024, 768, new byte[4096], 16, 32, () => new ShellService(), () => new FileService("/data"),
            listExternal: () => [new("a", "Alpha", _ => new CaptureProbeApp()), new("b", "Beta", _ => new CaptureProbeApp()), busy]);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.End));
        int selected = desktop.MenuSelectedIndex;
        Assert.AreEqual(10, selected);
        int heightBefore = desktop.MenuListBounds.Height, hintBefore = desktop.MenuHintTop;
        Assert.IsTrue(TileVisible(desktop, selected));

        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));

        Assert.AreEqual(hintBefore - 32, desktop.MenuHintTop, "Die zweite Meldungszeile braucht eine Zeile Platz.");
        Assert.IsTrue(desktop.MenuListBounds.Height < heightBefore);
        Assert.IsTrue(desktop.MenuListBounds.Y + desktop.MenuListBounds.Height <= desktop.MenuHintTop);
        Assert.AreEqual(selected, desktop.MenuSelectedIndex);
        Assert.IsTrue(TileVisible(desktop, selected), "Die Kachel, die die Meldung ausloeste, muss sichtbar bleiben.");
    }

    private static bool TileVisible(Desktop desktop, int index)
    {
        var list = desktop.MenuListBounds;
        for (int y = list.Y; y < list.Y + list.Height; y += 4)
            for (int x = list.X; x < list.X + list.Width; x += 8)
                if (desktop.MenuTileAt(x, y) == index) return true;
        return false;
    }

    [TestMethod]
    public void KeyboardMenu_EnterOnTile_StartsTerminalAndKeepsFocusThere()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: 59));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(1, desktop.Windows.Count);
        var terminal = ((TerminalWorkspaceApp)desktop.Windows.ActiveWindow!.Application).ActiveTerminal;
        Assert.AreEqual("", terminal.Editor.Text);
        desktop.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.AreEqual("x", terminal.Editor.Text);
    }

    [TestMethod]
    public void PowerButton_OpensSubmenu_EscapeClosesSubmenuBeforeMenu()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        // Ein/Aus rechts in der Fusszeile: Menue mittig 600 x 640, Knopf 44 px mit 24 px Rand, Fusszeile 64 px.
        int powerX = (1024 - 600) / 2 + 600 - 24 - 22, powerY = 768 - 56 - 8 - 32;
        desktop.Handle(new(InputEventType.PointerDown, X: powerX, Y: powerY, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: powerX, Y: powerY, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape));
        Assert.IsTrue(desktop.CloseMenu(), "Esc schliesst zuerst nur das Untermenue.");
        Assert.AreEqual(0, desktop.Windows.Count);
    }

    [TestMethod]
    public void ShiftF10_OnTile_TogglesDesktopShortcut()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F10));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        // Terminal liegt standardmaessig auf dem Desktop; der Eintrag entfernt es, ohne eine App zu starten.
        CollectionAssert.DoesNotContain(desktop.Preferences.Settings.Shortcuts!, "Terminal");
        Assert.AreEqual(0, desktop.Windows.Count);
    }

    [TestMethod]
    public void Taskbar_EightTerminalsAt640_StayLeftOfWorkspaces()
    {
        var desktop = new Desktop(640, 480, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"),
            getNetwork: () => default);
        while (desktop.OpenTerminal()) { }
        var last = desktop.TaskBounds(Desktop.MaximumWindows - 1);
        Assert.IsTrue(last.X + last.Width <= desktop.PagerBounds(0).X, "Das letzte Fensterfeld darf keine Arbeitsflaeche ueberdecken.");
        Assert.IsTrue(desktop.MenuButtonBounds.X >= 8);
        // Klick auf das letzte Feld schaltet dieses Fenster, statt Arbeitsflaeche oder Netz zu treffen.
        desktop.Handle(new(InputEventType.PointerDown, X: last.X + last.Width / 2, Y: 460, Button: PointerButtons.Left));
        Assert.AreEqual(0, desktop.Windows.CurrentWorkspace);
        Assert.IsTrue(desktop.Windows.GetWindow(Desktop.MaximumWindows - 1).IsMinimized);
    }

    // Bedienbarkeit S10: angeheftete Apps aus den Einstellungen.
    private static Desktop PinDesktop(string directory, int width = 1024, int height = 768, string[]? pins = null,
        Func<ExternalApplication[]>? listExternal = null)
    {
        Directory.CreateDirectory(directory);
        var desktop = new Desktop(width, height, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(directory),
            listExternal: listExternal, getNetwork: () => default);
        if (pins != null) desktop.Preferences.Apply(desktop.Preferences.Settings with { Pins = pins });
        return desktop;
    }

    private static string PinDirectory() => Path.Combine(Path.GetTempPath(), "zehos-pins-" + Guid.NewGuid().ToString("N"));

    [TestMethod]
    public void Pins_Default_FilesTerminalSettings()
    {
        string directory = PinDirectory();
        try
        {
            var desktop = PinDesktop(directory);
            CollectionAssert.AreEqual(new[] { "Dateien", "Terminal", "Einstellungen" }, desktop.PinnedNames());
            Assert.IsNull(desktop.Preferences.Settings.Pins, "Der Standard bleibt implizit.");
            Assert.AreEqual("Dateien", desktop.LabelAt(desktop.PinnedBounds(0).X + 10, desktop.PinnedBounds(0).Y + 10));
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Pins_Custom_ShownInOrder()
    {
        string directory = PinDirectory();
        try
        {
            var desktop = PinDesktop(directory, pins: ["Pong", "Texteditor"]);
            CollectionAssert.AreEqual(new[] { "Pong", "Texteditor" }, desktop.PinnedNames());
            var bounds = desktop.PinnedBounds(0);
            desktop.Handle(new(InputEventType.PointerDown, X: bounds.X + 10, Y: bounds.Y + 10, Button: PointerButtons.Left));
            Assert.IsInstanceOfType<PongApp>(desktop.Windows.ActiveWindow!.Application);
            // Eine geaenderte Wahl wirkt ohne Neustart; das erste Fensterfeld rueckt nach.
            desktop.Preferences.Apply(desktop.Preferences.Settings with { Pins = ["Terminal"] });
            CollectionAssert.AreEqual(new[] { "Terminal" }, desktop.PinnedNames());
            Assert.AreEqual(desktop.PinnedBounds(1).X, desktop.TaskBounds(0).X);
            // Ein neuer Desktop (Neustart) liest die Wahl aus der Datei.
            CollectionAssert.AreEqual(new[] { "Terminal" }, PinDesktop(directory).PinnedNames());
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Pins_UnknownName_SkippedButKept()
    {
        string directory = PinDirectory();
        try
        {
            bool installed = false;
            var app = new ExternalApplication("probe", "Probe", _ => new CaptureProbeApp());
            var desktop = PinDesktop(directory, pins: ["Probe", "Dateien"], listExternal: () => installed ? [app] : []);
            CollectionAssert.AreEqual(new[] { "Dateien" }, desktop.PinnedNames());
            CollectionAssert.AreEqual(new[] { "Probe", "Dateien" }, desktop.Preferences.Settings.Pins);
            // Nach der Installation erscheint die App wieder, sobald die Liste neu gelesen wird (Startmenue oder Einstellungen).
            installed = true;
            CollectionAssert.Contains(desktop.PinCandidates(), "Probe");
            CollectionAssert.AreEqual(new[] { "Probe", "Dateien" }, desktop.PinnedNames());
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Pins_Below1024_ShowsFirstThree()
    {
        string directory = PinDirectory();
        try
        {
            string[] six = ["Pong", "Taskmanager", "Texteditor", "Dateien", "Terminal", "Einstellungen"];
            var narrow = PinDesktop(directory, 800, 600, six);
            CollectionAssert.AreEqual(new[] { "Pong", "Taskmanager", "Texteditor" }, narrow.PinnedNames());
            Assert.AreEqual(6, narrow.Preferences.Settings.Pins!.Length, "Die Wahl bleibt vollstaendig gespeichert.");
            narrow.Resize(1024, 768);
            Assert.AreEqual(6, narrow.PinnedNames().Length);
            narrow.Resize(1023, 768);
            Assert.AreEqual(3, narrow.PinnedNames().Length);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Taskbar_SixPinsEightWindows_At1024_StayLeftOfWorkspaces()
    {
        string directory = PinDirectory();
        try
        {
            var desktop = PinDesktop(directory, pins: ["Pong", "Taskmanager", "Texteditor", "Dateien", "Terminal", "Einstellungen"]);
            Assert.AreEqual(6, desktop.PinnedNames().Length);
            while (desktop.OpenTerminal()) { }
            var last = desktop.TaskBounds(Desktop.MaximumWindows - 1);
            Assert.IsTrue(last.X + last.Width <= desktop.PagerBounds(0).X, "Das letzte Fensterfeld darf keine Arbeitsflaeche ueberdecken.");
            Assert.IsTrue(desktop.MenuButtonBounds.X >= 8);
            Assert.IsTrue(desktop.PinnedBounds(5).X + desktop.PinnedBounds(5).Width <= desktop.TaskBounds(0).X);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Taskbar_ThreePinsEightWindows_At640_StayLeftOfWorkspaces()
    {
        string directory = PinDirectory();
        try
        {
            var desktop = PinDesktop(directory, 640, 480, ["Pong", "Taskmanager", "Texteditor", "Dateien", "Terminal", "Einstellungen"]);
            while (desktop.OpenTerminal()) { }
            var last = desktop.TaskBounds(Desktop.MaximumWindows - 1);
            Assert.IsTrue(last.X + last.Width <= desktop.PagerBounds(0).X);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void PowerPopup_ClickOnTopBorder_RunsNothing()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        int powerX = (1024 - 600) / 2 + 600 - 24 - 22, powerY = 768 - 56 - 8 - 32;
        desktop.Handle(new(InputEventType.PointerDown, X: powerX, Y: powerY, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: powerX, Y: powerY, Button: PointerButtons.Left));
        // Untermenue ohne Sitzung: zwei Zeilen zu 36 px plus 8 px Rand, 8 px ueber dem Knopf (Oberkante 640 + 10).
        int top = 650 - 8 - (2 * 36 + 8);
        desktop.Handle(new(InputEventType.PointerDown, X: powerX - 40, Y: top + 2, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape));
        Assert.IsTrue(desktop.CloseMenu(), "Der Klick auf den Rand darf weder eine Aktion ausloesen noch das Untermenue schliessen.");
    }

    [TestMethod]
    public void PowerPopup_SpaceDoesNotRunEntry()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Space));
        desktop.Handle(new(InputEventType.Text, Character: ' '));
        // Eine zweite Leertaste im offenen Untermenue fuehrt nichts aus; Esc schliesst dann nur das Untermenue.
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Space));
        desktop.Handle(new(InputEventType.Text, Character: ' '));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape));
        Assert.IsTrue(desktop.CloseMenu());
    }

    [TestMethod]
    public void Taskbar_MinimizeRestore_AndMenuEscape_PreserveDraft()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var window = desktop.Windows.ActiveWindow!;
        var terminal = ((TerminalWorkspaceApp)window.Application).ActiveTerminal;
        desktop.Handle(new(InputEventType.Text, Character: 'x'));
        int taskX = desktop.TaskBounds(0).X + 20;
        desktop.Handle(new(InputEventType.PointerDown, X: taskX, Y: 740, Button: PointerButtons.Left));
        Assert.IsNull(desktop.Windows.ActiveWindow);
        Assert.IsTrue(window.IsMinimized);
        desktop.Handle(new(InputEventType.PointerDown, X: taskX, Y: 740, Button: PointerButtons.Left));
        Assert.AreSame(window, desktop.Windows.ActiveWindow);
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        Assert.IsTrue(desktop.CloseMenu());
        Assert.IsFalse(desktop.CloseMenu());
        Assert.AreEqual("x", terminal.Editor.Text);
    }

    [TestMethod]
    public void AltTab_ThreeWindows_CyclesWithoutEditingTerminal()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var first = desktop.Windows.ActiveWindow!;
        desktop.OpenTerminal();
        var second = desktop.Windows.ActiveWindow!;
        desktop.OpenTerminal();
        var third = desktop.Windows.ActiveWindow!;
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: 15));
        Assert.AreSame(first, desktop.Windows.ActiveWindow);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: 15));
        Assert.AreSame(second, desktop.Windows.ActiveWindow);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: 15));
        Assert.AreSame(third, desktop.Windows.ActiveWindow);
        desktop.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.AreEqual("", ((TerminalWorkspaceApp)third.Application).ActiveTerminal.Editor.Text);
        desktop.Handle(new(InputEventType.Reset));
        desktop.Handle(new(InputEventType.Text, Character: 'y'));
        Assert.AreEqual("y", ((TerminalWorkspaceApp)third.Application).ActiveTerminal.Editor.Text);
    }

    [TestMethod]
    public void MenuSearch_FiltersAppsWithoutLeakingTextIntoTerminal()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var terminal = ((TerminalWorkspaceApp)desktop.Windows.ActiveWindow!.Application).ActiveTerminal;
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.Text, Character: 'z'));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(1, desktop.Windows.Count);
        Assert.AreEqual("", terminal.Editor.Text);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Backspace));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(2, desktop.Windows.Count);
    }

    [TestMethod]
    public void Desktop_BootsEmpty_AndMenuStarterRespectsLimit()
    {
        int shells = 0;
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => { shells++; return new ShellService(); }, () => new FileService("/data"));
        Assert.AreEqual(0, desktop.Windows.Count);
        Assert.AreEqual(0, shells);
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Right));
        Assert.AreEqual(0, desktop.Windows.Count);
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(1, desktop.Windows.Count);
        while (desktop.OpenTerminal()) { }
        Assert.AreEqual(Desktop.MaximumWindows, desktop.Windows.Count);
        Assert.AreEqual(Desktop.MaximumWindows, shells);
    }

    [TestMethod]
    public void Desktop_RedrawAfterMoveAndClose_RestoresBackgroundAndCanReopen()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        var pixels = new int[1024 * 768];
        var surface = new PixelSurface(1024, 768, pixels);
        desktop.Render(surface, 0, 1000, 700, PointerButtons.None);
        var background = (int[])pixels.Clone();
        desktop.OpenTerminal();
        var active = desktop.Windows.ActiveWindow!;
        int oldX = active.X;
        int oldY = active.Y;
        desktop.Handle(new(InputEventType.PointerDown, X: oldX + 20, Y: oldY + 10, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerMove, X: 20, Y: 10));
        desktop.Handle(new(InputEventType.PointerUp, X: 20, Y: 10, Button: PointerButtons.Left));
        desktop.Render(surface, 1000, 1000, 700, PointerButtons.None);
        int corner = (oldY + active.Height - 2) * 1024 + oldX + active.Width - 2;
        Assert.AreEqual(background[corner], pixels[corner]);
        while (desktop.Windows.ActiveWindow is { } window)
            desktop.Handle(new(InputEventType.PointerDown, X: window.X + window.Width - 16, Y: window.Y + 16, Button: PointerButtons.Left));
        desktop.Render(surface, 2000, 1000, 700, PointerButtons.None);
        Assert.AreEqual(0, desktop.Windows.Count);
        Assert.AreEqual(background[400 * 1024 + 500], pixels[400 * 1024 + 500]);
        Assert.IsTrue(desktop.OpenTerminal());
        Assert.IsInstanceOfType<TerminalWorkspaceApp>(desktop.Windows.ActiveWindow!.Application);
    }
}
