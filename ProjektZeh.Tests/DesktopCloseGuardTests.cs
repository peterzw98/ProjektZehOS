using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit G1: Abmelden und Energieaktionen aus dem Startmenue fragen vorher ein Fenster mit ungespeicherter Arbeit.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopCloseGuardTests
{
    private int reboots;
    private int shutdowns;

    [TestInitialize]
    public void Reset()
    {
        reboots = 0;
        shutdowns = 0;
    }

    [TestMethod]
    public void Logout_WithDirtyEditor_StaysLoggedIn_ShowsEditorPrompt()
    {
        using var scenario = LoggedIn();
        var editor = DirtyEditor(scenario);
        PowerItem(scenario, 0);
        Assert.AreEqual("admin", scenario.Identity!.UserName, "Die Sitzung bleibt, solange der Editor ungespeicherte Arbeit hat.");
        Assert.IsTrue(editor.CloseConfirmationVisible, "Der Editor zeigt seine Rueckfrage.");
        Assert.IsFalse(scenario.Desktop.CloseMenu(), "Das Startmenue ist zu, damit die Rueckfrage sichtbar ist.");
        Assert.AreSame(editor, scenario.Desktop.Windows.ActiveWindow!.Application);
        Assert.AreEqual(1, scenario.Desktop.Windows.Count);

        // "Zurueck" bricht ab; der Entwurf bleibt, ein neues Abmelden fragt wieder.
        scenario.Key(PhysicalKey.Enter);
        Assert.IsFalse(editor.CloseConfirmationVisible);
        Assert.IsTrue(editor.IsDirty);
        PowerItem(scenario, 0);
        Assert.AreEqual("admin", scenario.Identity.UserName);
        Assert.IsTrue(editor.CloseConfirmationVisible);
    }

    [TestMethod]
    public void Logout_AfterDiscard_LogsOut()
    {
        using var scenario = LoggedIn();
        var editor = DirtyEditor(scenario);
        PowerItem(scenario, 0);
        Assert.IsTrue(editor.CloseConfirmationVisible);
        // Zurueck -> Verwerfen; kein automatisches Fortsetzen des Abmeldens.
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Enter);
        Assert.AreEqual(0, scenario.Desktop.Windows.Count, "Verwerfen schliesst den Editor.");
        Assert.AreEqual("admin", scenario.Identity!.UserName, "Verwerfen meldet nicht selbst ab.");
        PowerItem(scenario, 0);
        Assert.IsNull(scenario.Identity.UserId);
    }

    [TestMethod]
    public void Logout_WithoutDirtyWindows_LogsOutAsBefore()
    {
        using var scenario = LoggedIn();
        Assert.IsTrue(scenario.Desktop.OpenEditor());
        scenario.Frame();
        Assert.IsTrue(scenario.Desktop.OpenTerminal());
        scenario.Frame();
        PowerItem(scenario, 0);
        Assert.IsNull(scenario.Identity!.UserId);
        Assert.AreEqual(0, scenario.Desktop.Windows.Count, "Wie bisher schliesst der Sitzungswechsel alle Fenster.");
    }

    [TestMethod]
    public void Shutdown_WithDirtyEditor_DoesNotRunPowerCommand()
    {
        using var scenario = LoggedIn();
        var editor = DirtyEditor(scenario);
        PowerItem(scenario, 2);
        Assert.AreEqual(0, shutdowns);
        Assert.AreEqual(0, reboots);
        Assert.IsTrue(editor.CloseConfirmationVisible);
        Assert.IsFalse(scenario.Desktop.CloseMenu(), "Das Startmenue ist zu, damit die Rueckfrage sichtbar ist.");
        Assert.AreEqual("admin", scenario.Identity!.UserName);

        // Nach "Verwerfen" laeuft das naechste Herunterfahren.
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Enter);
        PowerItem(scenario, 2);
        Assert.AreEqual(1, shutdowns);
    }

    [TestMethod]
    public void Reboot_WithoutDirtyWindows_RunsPowerCommandOnce()
    {
        using var scenario = LoggedIn();
        Assert.IsTrue(scenario.Desktop.OpenEditor());
        scenario.Frame();
        PowerItem(scenario, 1);
        Assert.AreEqual(1, reboots);
        Assert.AreEqual(0, shutdowns);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DesktopRebootIgnoresPersistedAliasesAndStorageContention(bool holdStorage)
    {
        var home = Directory.CreateTempSubdirectory("zehos-power-alias-");
        try
        {
            File.WriteAllText(Path.Combine(home.FullName, ".aliases"), "reboot=echo verdeckt\n");
            var files = new FileService(home.FullName, session: new UserSession("1", "admin", true, home.FullName));
            using var scenario = LoggedIn(files);
            using var held = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var blocker = new Thread(() => StorageLock.Run(() => { held.Set(); release.Wait(); })) { IsBackground = true };
            if (holdStorage) blocker.Start();
            try
            {
                if (holdStorage) Assert.IsTrue(held.Wait(5000));
                PowerItem(scenario, 1);
                Assert.AreEqual(1, reboots);
            }
            finally
            {
                release.Set();
                if (holdStorage) blocker.Join();
            }
        }
        finally { home.Delete(recursive: true); }
    }

    [TestMethod]

    public void KontoLogout_WithDirtyEditor_AsksLikeStartMenu()
    {
        using var scenario = LoggedIn();
        var editor = DirtyEditor(scenario);
        Assert.IsTrue(scenario.Desktop.OpenSettings());
        scenario.Frame();
        var settings = (ProjektZeh.Apps.Settings.SettingsApp)scenario.Desktop.Windows.ActiveWindow!.Application;
        var konto = settings.PageOf<ProjektZeh.Apps.Settings.KontoPage>();
        Assert.IsTrue(konto.Visible, "Mit Benutzersitzung hat Einstellungen die Seite Konto.");
        // Der Knopf ist nur auf der Seite Konto freigegeben, Draw setzt den Zustand.
        settings.Select("konto");
        settings.Draw(new PixelSurface(1024, 720, new int[1024 * 720]), 0, 0, 1024, 720, true);
        Assert.IsTrue(konto.logout.Enabled);
        konto.logout.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter));
        Assert.AreEqual("admin", scenario.Identity!.UserName, "Abmelden auf der Seite Konto laeuft ueber dieselbe Rueckfrage.");
        Assert.IsTrue(editor.CloseConfirmationVisible);
        Assert.AreSame(editor, scenario.Desktop.Windows.ActiveWindow!.Application);

        // Nach Verwerfen meldet derselbe Knopf ab.
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Enter);
        konto.logout.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter));
        Assert.IsNull(scenario.Identity.UserId);
    }

    private DesktopScenario LoggedIn(FileService? files = null)
    {
        var scenario = new DesktopScenario(withLogin: true, createShell: () => new ShellService(
            new PowerShellCommands((_, _) => ResultErr.CreateSuccess(), () => reboots++, () => shutdowns++).Commands, files: files));
        scenario.Line(DesktopScenario.AdminPassword);
        scenario.WaitForPassword();
        Assert.AreEqual("admin", scenario.Identity!.UserName);
        return scenario;
    }

    private static TextEditorApp DirtyEditor(DesktopScenario scenario)
    {
        Assert.IsTrue(scenario.Desktop.OpenEditor());
        scenario.Frame();
        var editor = (TextEditorApp)scenario.Desktop.Windows.ActiveWindow!.Application;
        // Der Fokus liegt zuerst auf dem Pfadfeld; Tab ueber Oeffnen, Speichern und Neu ins Dokument.
        for (int step = 0; step < 4; step++) scenario.Key(PhysicalKey.Tab);
        scenario.Text("Entwurf");
        Assert.IsTrue(editor.IsDirty, "Getippter Text ist ungespeicherte Arbeit.");
        return editor;
    }

    /// <summary>Startmenue, Ein/Aus und Eintrag index (0 Abmelden, 1 Neu starten, 2 Herunterfahren) nur ueber die Tastatur.</summary>
    private static void PowerItem(DesktopScenario scenario, int index)
    {
        scenario.Chord(PhysicalKey.Alt, PhysicalKey.F1);
        // Suche -> Kacheln -> Ein/Aus; Enter oeffnet das Untermenue.
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Enter);
        for (int step = 0; step < index; step++) scenario.Key(PhysicalKey.Down);
        scenario.Key(PhysicalKey.Enter);
    }
}
