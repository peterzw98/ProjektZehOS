using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit D2: Win-Taste allein oeffnet das Startmenue, Win+E/D/I/Pfeile sind Kuerzel; Modifier bleiben richtig.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopWinKeyTests
{
    private const byte E = 18, D = 32, I = 23;
    private const byte Win = (byte)PhysicalKey.LeftWin;

    private static Desktop Create() =>
        new(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));

    private static (Desktop Desktop, Window Window, WindowManagerTests.ProbeApp App) WithWindow()
    {
        var desktop = Create();
        var app = new WindowManagerTests.ProbeApp();
        var window = new Window("Probe", 100, 100, 400, 300, app, 320, 200);
        desktop.Windows.Add(window);
        return (desktop, window, app);
    }

    private static void Down(Desktop desktop, byte key) => desktop.Handle(new(InputEventType.KeyDown, KeyCode: key));
    private static void Up(Desktop desktop, byte key) => desktop.Handle(new(InputEventType.KeyUp, KeyCode: key));

    // Win druecken, Taste tippen (mit Text wie das Layout), Taste und Win loslassen.
    private static void WinChord(Desktop desktop, byte key, char text = '\0')
    {
        Down(desktop, Win);
        Down(desktop, key);
        if (text != '\0') desktop.Handle(new(InputEventType.Text, Character: text, IsTextKey: true));
        Up(desktop, key);
        Up(desktop, Win);
    }

    private static int Count(Desktop desktop, string title)
    {
        int count = 0;
        for (int index = 0; index < desktop.Windows.Count; index++) if (desktop.Windows.GetWindow(index).Title == title) count++;
        return count;
    }

    [TestMethod]
    public void WinAlone_TogglesMenu()
    {
        var desktop = Create();
        Down(desktop, Win);
        Up(desktop, Win);
        Assert.IsTrue(desktop.CloseMenu(), "Win allein oeffnet das Startmenue");
        Down(desktop, (byte)PhysicalKey.RightWin);
        Up(desktop, (byte)PhysicalKey.RightWin);
        Down(desktop, (byte)PhysicalKey.RightWin);
        Up(desktop, (byte)PhysicalKey.RightWin);
        Assert.IsFalse(desktop.CloseMenu(), "zweimal Win schliesst es wieder");
    }

    [TestMethod]
    public void WinThenE_OpensFiles_MenuStaysClosed()
    {
        var desktop = Create();
        WinChord(desktop, E, 'e');
        Assert.AreEqual(1, Count(desktop, "Dateien"));
        Assert.IsFalse(desktop.CloseMenu());
    }

    [TestMethod]
    public void WinI_OpensSettings()
    {
        var desktop = Create();
        WinChord(desktop, I, 'i');
        Assert.AreEqual(1, Count(desktop, "Einstellungen"));
        Assert.IsFalse(desktop.CloseMenu());
    }

    [TestMethod]
    public void WinD_Twice_RestoresWindows()
    {
        var (desktop, window, _) = WithWindow();
        WinChord(desktop, D, 'd');
        Assert.IsTrue(window.IsMinimized);
        WinChord(desktop, D, 'd');
        Assert.IsFalse(window.IsMinimized);
        Assert.AreSame(window, desktop.Windows.ActiveWindow);
    }

    [TestMethod]
    public void WinD_HeldWithRepeat_TogglesOnce()
    {
        var (desktop, window, _) = WithWindow();
        Down(desktop, Win);
        Down(desktop, D);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: D, IsRepeat: true));
        Up(desktop, D);
        Up(desktop, Win);
        Assert.IsTrue(window.IsMinimized);
    }

    [TestMethod]
    public void WinLeft_SnapsActiveWindow()
    {
        var (desktop, window, _) = WithWindow();
        WinChord(desktop, (byte)PhysicalKey.Left);
        Assert.AreEqual(SnapZone.Left, window.Snap);
        Assert.AreEqual((0, 0, 512), (window.X, window.Y, window.Width));
        WinChord(desktop, (byte)PhysicalKey.Right);
        Assert.AreEqual(SnapZone.Right, window.Snap);
        Assert.AreEqual(512, window.X);
    }

    [TestMethod]
    public void WinUp_Maximizes_WinDown_Restores()
    {
        var (desktop, window, _) = WithWindow();
        WinChord(desktop, (byte)PhysicalKey.Up);
        Assert.IsTrue(window.IsMaximized);
        WinChord(desktop, (byte)PhysicalKey.Up);
        Assert.IsTrue(window.IsMaximized, "Win+Hoch auf ein maximiertes Fenster aendert nichts");
        WinChord(desktop, (byte)PhysicalKey.Down);
        Assert.IsFalse(window.IsMaximized);
        Assert.AreEqual((100, 100, 400, 300), (window.X, window.Y, window.Width, window.Height));
        Assert.IsFalse(window.IsMinimized);
    }

    [TestMethod]
    public void WinDown_OnSnapped_Restores()
    {
        var (desktop, window, _) = WithWindow();
        WinChord(desktop, (byte)PhysicalKey.Left);
        WinChord(desktop, (byte)PhysicalKey.Down);
        Assert.AreEqual(SnapZone.None, window.Snap);
        Assert.AreEqual((100, 100, 400, 300), (window.X, window.Y, window.Width, window.Height));
        Assert.IsFalse(window.IsMinimized);
    }

    [TestMethod]
    public void WinDown_OnNormal_Minimizes()
    {
        var (desktop, window, _) = WithWindow();
        WinChord(desktop, (byte)PhysicalKey.Down);
        Assert.IsTrue(window.IsMinimized);
    }

    [TestMethod]
    public void Win_InFullscreen_GoesToWindow()
    {
        var (desktop, window, app) = WithWindow();
        Assert.IsTrue(desktop.Windows.EnterFullscreen(window));
        WinChord(desktop, E, 'e');
        Assert.AreEqual(0, Count(desktop, "Dateien"));
        Assert.IsTrue(app.Events.Any(e => e.Type == InputEventType.KeyDown && e.KeyCode == Win), "Win erreicht das Vollbildfenster");
        Assert.IsTrue(app.Events.Any(e => e.Type == InputEventType.Text && e.Character == 'e'));
    }

    [TestMethod]
    public void WinE_DoesNotTypeEIntoFocusedTextBox()
    {
        var (desktop, _, app) = WithWindow();
        WinChord(desktop, E, 'e');
        Assert.IsFalse(app.Events.Any(e => e.KeyCode is E or Win || e.Type == InputEventType.Text),
            "weder Win noch E noch Text erreichen das Fenster");
        // Das naechste e ist wieder normaler Text (Dateien ist jetzt aktiv: Probe nach vorn holen).
        desktop.Windows.ToggleTask(desktop.Windows.GetWindow(0));
        Down(desktop, E);
        desktop.Handle(new(InputEventType.Text, Character: 'e', IsTextKey: true));
        Up(desktop, E);
        Assert.AreEqual(3, app.Events.Count(e => e.KeyCode == E || e.Character == 'e'));
    }

    [TestMethod]
    public void WinE_ReleaseEAfterWin_KeyUpNotDelivered()
    {
        var (desktop, window, app) = WithWindow();
        Down(desktop, Win);
        Down(desktop, E);
        Up(desktop, Win);
        desktop.Windows.ToggleTask(window);
        Assert.AreSame(window, desktop.Windows.ActiveWindow);
        Up(desktop, E);
        Assert.IsFalse(app.Events.Any(e => e.KeyCode is E or Win), "auch das spaete KeyUp von E bleibt beim Desktop");
        Assert.IsFalse(desktop.CloseMenu(), "Loslassen von Win nach einem Kuerzel oeffnet kein Menue");
    }

    [TestMethod]
    public void WinAltTab_AltStateIntact()
    {
        var desktop = Create();
        var first = new Window("A", 10, 10, 400, 300, new WindowManagerTests.ProbeApp(), 320, 200);
        var second = new Window("B", 50, 50, 400, 300, new WindowManagerTests.ProbeApp(), 320, 200);
        desktop.Windows.Add(first);
        desktop.Windows.Add(second);
        Down(desktop, Win);
        Down(desktop, (byte)PhysicalKey.Alt);
        Down(desktop, (byte)PhysicalKey.Tab);
        Up(desktop, (byte)PhysicalKey.Tab);
        Assert.AreSame(first, desktop.Windows.ActiveWindow, "Alt+Tab mit gehaltenem Win wechselt");
        Up(desktop, Win);
        Assert.IsFalse(desktop.CloseMenu(), "Win nach Alt+Tab oeffnet kein Menue");
        Down(desktop, (byte)PhysicalKey.Tab);
        Up(desktop, (byte)PhysicalKey.Tab);
        Up(desktop, (byte)PhysicalKey.Alt);
        Assert.AreSame(second, desktop.Windows.ActiveWindow, "Alt+Tab ohne Win wechselt weiter");
    }

    [TestMethod]
    public void Reset_ClearsWinState()
    {
        var desktop = Create();
        Down(desktop, Win);
        desktop.Handle(new(InputEventType.Reset));
        Up(desktop, Win);
        Assert.IsFalse(desktop.CloseMenu());
    }

    [TestMethod]
    public void WinHeldIntoFullscreen_LaterEDoesNotOpenFiles()
    {
        var (desktop, window, _) = WithWindow();
        Down(desktop, Win);
        Assert.IsTrue(desktop.Windows.EnterFullscreen(window));
        Up(desktop, Win);
        desktop.Windows.ExitFullscreen();
        Down(desktop, E);
        Up(desktop, E);
        Assert.AreEqual(0, Count(desktop, "Dateien"), "ein einzelnes E nach dem Vollbild ist kein Win+E");
    }

    [TestMethod]
    public void WinHeldIntoLock_LaterEDoesNotOpenFiles()
    {
        var scenario = new DesktopScenario(withLogin: true);
        scenario.Line(DesktopScenario.AdminPassword);
        scenario.WaitForPassword();
        var identity = scenario.Identity!;
        var admin = identity.Snapshot();
        Down(scenario.Desktop, Win);
        identity.Logout();
        Up(scenario.Desktop, Win);
        identity.LoginAs(admin);
        Down(scenario.Desktop, E);
        Up(scenario.Desktop, E);
        Assert.AreEqual(0, Count(scenario.Desktop, "Dateien"), "ein einzelnes E nach Sperre und Anmeldung ist kein Win+E");
    }

    [TestMethod]
    public void WinUnknownKey_KeyDownPassesButNoText()
    {
        var (desktop, _, app) = WithWindow();
        const byte A = 30;
        WinChord(desktop, A, 'a');
        Assert.IsTrue(app.Events.Any(e => e.Type == InputEventType.KeyDown && e.KeyCode == A), "DE3: KeyDown laeuft weiter");
        Assert.IsFalse(app.Events.Any(e => e.Type == InputEventType.Text), "Win+A tippt kein a");
    }

    [TestMethod]
    public void AltF1_StillTogglesMenu()
    {
        var desktop = Create();
        Down(desktop, (byte)PhysicalKey.Alt);
        Down(desktop, (byte)PhysicalKey.F1);
        Up(desktop, (byte)PhysicalKey.F1);
        Up(desktop, (byte)PhysicalKey.Alt);
        Assert.IsTrue(desktop.CloseMenu());
    }
}
