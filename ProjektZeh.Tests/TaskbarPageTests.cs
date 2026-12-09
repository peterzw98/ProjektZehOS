using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S10: Seite „Desktop &amp; Taskleiste“.</summary>
[TestClass]
[DoNotParallelize]
public sealed class TaskbarPageTests
{
    private static readonly string[] Apps = ["Terminal", "Dateien", "Texteditor", "Einstellungen", "Taskmanager", "Pong", "Probe"];
    private string directory = "";

    [TestInitialize]
    public void Create()
    {
        directory = Path.Combine(Path.GetTempPath(), "zehos-taskbar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Remove()
    {
        Directory.Delete(directory, true);
        UiPainter.SetTheme(true, 0);
    }

    private (SettingsApp App, TaskbarPage Page, DesktopPreferences Preferences) Open(string[]? pins = null, string[]? apps = null)
    {
        var preferences = new DesktopPreferences(new FileService(directory));
        if (pins != null) preferences.Apply(preferences.Settings with { Pins = pins });
        var app = new SettingsApp(Golden.Painter(), preferences, null, () => 0, new SettingsServices { TaskbarApps = () => apps ?? Apps }, "desktop");
        return (app, app.PageOf<TaskbarPage>(), preferences);
    }

    private static void Click(SettingsApp app, UiRect bounds)
    {
        app.Handle(new(InputEventType.PointerDown, X: bounds.X + 12, Y: bounds.Y + bounds.Height / 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: bounds.X + 12, Y: bounds.Y + bounds.Height / 2, Button: PointerButtons.Left));
    }

    [TestMethod]
    public void Page_WithoutDesktop_Hidden()
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(directory)), null, () => 0);
        CollectionAssert.DoesNotContain(app.SidebarIds(), "desktop");
    }

    [TestMethod]
    public void Page_Default_ChecksFilesTerminalSettings()
    {
        var (app, page, _) = Open();
        Assert.AreEqual("desktop", app.PageId);
        Assert.AreEqual(Apps.Length, page.boxes.Length);
        for (int index = 0; index < Apps.Length; index++)
            Assert.AreEqual(Apps[index] is "Dateien" or "Terminal" or "Einstellungen", page.boxes[index].Checked, Apps[index]);
    }

    [TestMethod]
    public void Page_Toggle_AppendsAndRemoves_AndSaves()
    {
        var (app, page, preferences) = Open();
        Click(app, page.boxes[5].Bounds);
        CollectionAssert.AreEqual(new[] { "Dateien", "Terminal", "Einstellungen", "Pong" }, preferences.Settings.Pins);
        Click(app, page.boxes[0].Bounds);
        CollectionAssert.AreEqual(new[] { "Dateien", "Einstellungen", "Pong" }, preferences.Settings.Pins);
        Assert.IsFalse(preferences.StatusIsError);
        var saved = DesktopSettings.Parse(File.ReadAllText(Path.Combine(directory, DesktopPreferences.FileName)));
        CollectionAssert.AreEqual(preferences.Settings.Pins, saved.Pins);
        // Alle geloest: eine leere Wahl bleibt leer und faellt nicht auf den Standard zurueck.
        Click(app, page.boxes[1].Bounds);
        Click(app, page.boxes[3].Bounds);
        Click(app, page.boxes[5].Bounds);
        Assert.AreEqual(0, preferences.Settings.Pins!.Length);
        Assert.AreEqual(0, DesktopSettings.Parse(preferences.Settings.Serialize()).Pins!.Length);
    }

    [TestMethod]
    public void Pins_Seventh_CheckboxReadOnly()
    {
        var (app, page, preferences) = Open(["Terminal", "Dateien", "Texteditor", "Einstellungen", "Taskmanager", "Pong"]);
        Assert.IsTrue(page.boxes[6].ReadOnly, "Die siebte App ist bei sechs angehefteten schreibgeschuetzt.");
        for (int index = 0; index < 6; index++) Assert.IsFalse(page.boxes[index].ReadOnly);
        Click(app, page.boxes[6].Bounds);
        Assert.AreEqual(6, preferences.Settings.Pins!.Length);
        Assert.IsFalse(page.boxes[6].Checked);
        // Nach dem Loesen einer App ist die siebte wieder waehlbar.
        Click(app, page.boxes[0].Bounds);
        Assert.IsFalse(page.boxes[6].ReadOnly);
        Click(app, page.boxes[6].Bounds);
        Assert.AreEqual("Probe", preferences.Settings.Pins![^1]);
    }

    // G8: Ein vor den Umlauten gespeicherter Pin "Einfuehrung" ist dieselbe App wie "Einführung", kein "(nicht installiert)"-Duplikat.
    [TestMethod]
    public void Page_LegacyPinWithoutUmlaut_IsTheSameAppAndRemovable()
    {
        var (app, page, preferences) = Open(["Terminal", "Einfuehrung"], ["Terminal", "Einführung"]);
        Assert.AreEqual(2, page.boxes.Length);
        Assert.AreEqual("Einführung", page.boxes[1].Label);
        Assert.IsTrue(page.boxes[1].Checked);
        Click(app, page.boxes[1].Bounds);
        CollectionAssert.AreEqual(new[] { "Terminal" }, preferences.Settings.Pins);
    }

    [TestMethod]
    public void Page_UnknownSavedPin_ShownAndRemovable()
    {
        var (app, page, preferences) = Open(["Alt", "Dateien"]);
        Assert.AreEqual(Apps.Length + 1, page.boxes.Length);
        var unknown = page.boxes[^1];
        Assert.AreEqual("Alt (nicht installiert)", unknown.Label);
        Assert.IsTrue(unknown.Checked);
        Click(app, unknown.Bounds);
        CollectionAssert.AreEqual(new[] { "Dateien" }, preferences.Settings.Pins);
    }

    [TestMethod]
    public void Page_Inactive_DisablesBoxes()
    {
        var (app, page, _) = Open();
        app.Select("anzeige");
        foreach (var box in page.boxes) Assert.IsFalse(box.Enabled);
    }

    [TestMethod]
    public void Page_TenApps_StayInsideSmallestWindow()
    {
        var preferences = new DesktopPreferences(new FileService(directory));
        // Sechs Programme und vier Paket-Apps passen auch in das kleinste Fenster; mehr braucht die rollende Ansicht aus G6.
        string[] many = [.. Apps[..6], "Paket 1", "Paket 2", "Paket 3", "Paket 4"];
        var app = new SettingsApp(Golden.Painter(), preferences, null, () => 0, new SettingsServices { TaskbarApps = () => many }, "desktop");
        app.Resize(640, 440);
        foreach (var box in app.PageOf<TaskbarPage>().boxes)
            Assert.IsTrue(box.Bounds.X + box.Bounds.Width <= 640 && box.Bounds.Y + box.Bounds.Height <= 440, box.Label);
    }
}
