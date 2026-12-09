using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FileManagerTests
{
    // Standardlayout 796 x 526 mit 8 x 16-Schrift: Werkzeugleiste y 8..52, Aktionen y 60..104, erste Zeile ab y 140.
    private const int ActionY = 80;
    private const int FirstRowY = 148;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private string directory = "";

    [TestInitialize]
    public void Create()
    {
        directory = Path.Combine(Path.GetTempPath(), "zehos-explorer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Remove() => Directory.Delete(directory, true);

    private static void Click(FileManagerApp app, int x, int y)
    {
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    private static void Type(FileManagerApp app, string text)
    {
        foreach (char c in text) app.Handle(new(InputEventType.Text, Character: c));
    }

    private static void Key(FileManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    private FileManagerApp Start(FileService files)
    {
        var app = new FileManagerApp(files, painter, _ => true);
        app.Start();
        return app;
    }

    [TestMethod]
    public void History_BackAndForward_FollowOpenedFolder()
    {
        Directory.CreateDirectory(Path.Combine(directory, "sub"));
        var files = new FileService(directory);
        var app = Start(files);
        app.Update(1000);
        Click(app, 300, FirstRowY);
        app.Update(1100);
        Click(app, 300, FirstRowY);
        Assert.AreEqual(Path.Combine(directory, "sub"), files.CurrentDirectory);
        Click(app, 30, 30);
        Assert.AreEqual(directory, files.CurrentDirectory);
        Click(app, 80, 30);
        Assert.AreEqual(Path.Combine(directory, "sub"), files.CurrentDirectory);
        Click(app, 130, 30);
        Assert.AreEqual(directory, files.CurrentDirectory, "Hoch fuehrt zum uebergeordneten Ordner.");
        // Hoch ist ein eigener Schritt im Verlauf: Zurueck fuehrt danach wieder nach "sub". Waere Hoch nur ein Zurueck,
        // bliebe es hier beim Startordner. Der Test verlaesst den eigenen Ordner bewusst nicht: im echten Temp-Ordner
        // liegen unter Linux benannte Pipes, an denen die Vorschau haengen bleibt.
        Click(app, 30, 30);
        Assert.AreEqual(Path.Combine(directory, "sub"), files.CurrentDirectory);
    }

    [TestMethod]
    public void NewFolder_AndRename_UseInlineNameField()
    {
        File.WriteAllText(Path.Combine(directory, "x.txt"), "inhalt");
        var app = Start(new FileService(directory));
        Click(app, 400, ActionY);
        Type(app, "projekte");
        Key(app, PhysicalKey.Enter);
        Assert.IsTrue(Directory.Exists(Path.Combine(directory, "projekte")));

        Directory.Delete(Path.Combine(directory, "projekte"));
        Key(app, PhysicalKey.F5);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.F2);
        Type(app, "y.txt");
        Key(app, PhysicalKey.Enter);
        Assert.IsTrue(File.Exists(Path.Combine(directory, "y.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(directory, "x.txt")));
    }

    [TestMethod]
    public void Delete_NeedsSecondConfirmation_AndEscapeCancelsNaming()
    {
        string target = Path.Combine(directory, "weg.txt");
        File.WriteAllText(target, "x");
        var app = Start(new FileService(directory));
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target), "Der erste Druck fragt nur nach.");
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));

        Click(app, 400, ActionY);
        Key(app, PhysicalKey.Escape);
        Type(app, "nichts");
        Key(app, PhysicalKey.Enter);
        Assert.AreEqual(0, Directory.GetDirectories(directory).Length);
    }

    [TestMethod]
    public void Delete_AsksAgainAfterNamingReplacedTheQuestion()
    {
        string target = Path.Combine(directory, "bleibt.txt");
        File.WriteAllText(target, "x");
        var app = Start(new FileService(directory));
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Click(app, 400, ActionY);
        Click(app, 400, ActionY);
        Assert.AreEqual("Abgebrochen.", app.Status);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target), "Nach der Namenseingabe fragt Entf neu.");
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));
    }

    [TestMethod]
    public void Naming_IsCancelledBySelectionChangeOrSecondClick_AndKeepsRenameTarget()
    {
        File.WriteAllText(Path.Combine(directory, "a.txt"), "a");
        File.WriteAllText(Path.Combine(directory, "b.txt"), "b");
        var app = Start(new FileService(directory));
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.F2);
        // Andere Zeile waehlen bricht ab; Esc erreicht die App im Desktop nicht.
        Click(app, 300, FirstRowY + 24);
        Type(app, "x.txt");
        Key(app, PhysicalKey.Enter);
        CollectionAssert.AreEquivalent(new[] { "a.txt", "b.txt" }, Array.ConvertAll(Directory.GetFiles(directory), Path.GetFileName));

        Click(app, 400, ActionY);
        Click(app, 400, ActionY);
        Type(app, "kein");
        Key(app, PhysicalKey.Enter);
        Assert.AreEqual(0, Directory.GetDirectories(directory).Length, "Zweiter Klick auf Ordner neu bricht ab.");
    }

    [TestMethod]
    public void Navigation_EndsOpenRename_SoFileIsNotMovedIntoOtherFolder()
    {
        Directory.CreateDirectory(Path.Combine(directory, "sub"));
        var files = new FileService(directory);
        var app = Start(files);
        Click(app, 300, FirstRowY);
        Click(app, 400, ActionY);
        // Ordner wechseln, waehrend die Eingabe offen ist; der Index der Auswahl bleibt dabei 0.
        Click(app, 300, FirstRowY);
        app.Update(100);
        Click(app, 300, FirstRowY);
        Assert.AreEqual(Path.Combine(directory, "sub"), files.CurrentDirectory);
        Type(app, "verirrt");
        Key(app, PhysicalKey.Enter);
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "sub", "verirrt")));
    }

    [TestMethod]
    public void Row_FormatsNameSizeAndType()
    {
        Assert.AreEqual("1.5 KB", FileManagerApp.FormatSize(1536));
        Assert.AreEqual("", FileManagerApp.FormatSize(-1));
        string row = FileManagerApp.Row(new FileEntry("/data/bericht.txt", false), 12, 40);
        Assert.AreEqual(40, row.Length);
        StringAssert.StartsWith(row, "bericht.txt");
        StringAssert.EndsWith(row, "12 B TXT   ");
        StringAssert.Contains(FileManagerApp.Row(new FileEntry("/data/ordner", true), -1, 40), "Ordner");
    }

    // Zeile der Liste 16 + 8 = 24 px hoch; Menuezeile 16 + 20 = 36 px mit 4 px Rand oben.
    private const int ListRow = 24;
    // Die Zeilenhoehe der Liste steht erst nach dem ersten Zeichnen fest; erst dann trifft ein Klick die zweite Zeile.
    private FileManagerApp StartDrawn(FileService files)
    {
        var app = Start(files);
        app.Update(1000);
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        return app;
    }

    private static void RightClick(FileManagerApp app, int x, int y) =>
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Right));

    private static void ClickMenuItem(FileManagerApp app, int menuX, int menuY, int index) => Click(app, menuX + 10, Math.Min(menuY, 526 - (app.MenuLabels.Length * 36 + 8)) + 4 + index * 36 + 10);

    [TestMethod]
    public void RightClick_OnEntry_SelectsItAndOpensMenu()
    {
        File.WriteAllText(Path.Combine(directory, "a.txt"), "a");
        File.WriteAllText(Path.Combine(directory, "b.txt"), "b");
        var app = StartDrawn(new FileService(directory));
        RightClick(app, 300, FirstRowY + ListRow);
        Assert.IsTrue(app.IsMenuOpen);
        Assert.AreEqual(Path.Combine(directory, "b.txt"), app.SelectedPath);
        CollectionAssert.AreEqual(new[] { "Oeffnen", "Bearbeiten", "Umbenennen", "Loeschen" }, app.MenuLabels[..4]);
    }

    [TestMethod]
    public void RightClick_OnEmptyArea_OpensMenuWithoutSelectionActions()
    {
        File.WriteAllText(Path.Combine(directory, "a.txt"), "a");
        var app = StartDrawn(new FileService(directory));
        RightClick(app, 300, FirstRowY + 5 * ListRow);
        Assert.IsTrue(app.IsMenuOpen);
        Assert.IsNull(app.SelectedPath);
        foreach (string label in new[] { "Oeffnen", "Bearbeiten", "Umbenennen", "Loeschen" })
            CollectionAssert.DoesNotContain(app.MenuLabels, label);
        CollectionAssert.Contains(app.MenuLabels, "Ordner neu");
    }

    [TestMethod]
    public void RightClick_WithFocusInPathBox_StillHitsList()
    {
        File.WriteAllText(Path.Combine(directory, "a.txt"), "a");
        var app = StartDrawn(new FileService(directory));
        Click(app, 300, 30);
        RightClick(app, 300, FirstRowY);
        Assert.IsTrue(app.IsMenuOpen);
        Assert.AreEqual(Path.Combine(directory, "a.txt"), app.SelectedPath);
    }

    [TestMethod]
    public void RightClick_OutsideList_OpensNoMenu()
    {
        var app = StartDrawn(new FileService(directory));
        RightClick(app, 300, 30);
        Assert.IsFalse(app.IsMenuOpen);
    }

    [TestMethod]
    public void Menu_Escape_ClosesMenu_NotWindow()
    {
        File.WriteAllText(Path.Combine(directory, "a.txt"), "a");
        var app = StartDrawn(new FileService(directory));
        Assert.IsFalse(app.CapturesEscape);
        RightClick(app, 300, FirstRowY);
        Assert.IsTrue(app.CapturesEscape, "Esc darf das Fenster nicht verlassen, solange das Menue offen ist.");
        Key(app, PhysicalKey.Escape);
        Assert.IsFalse(app.IsMenuOpen);
        Assert.IsFalse(app.CapturesEscape);
        Assert.IsTrue(File.Exists(Path.Combine(directory, "a.txt")));
    }

    [TestMethod]
    public void Menu_Delete_UsesExistingTwoStepPrompt()
    {
        string target = Path.Combine(directory, "weg.txt");
        File.WriteAllText(target, "x");
        var app = StartDrawn(new FileService(directory));
        RightClick(app, 300, FirstRowY);
        ClickMenuItem(app, 300, FirstRowY, 3);
        Assert.IsFalse(app.IsMenuOpen);
        Assert.IsTrue(File.Exists(target), "Der erste Aufruf fragt nur nach.");
        StringAssert.Contains(app.Status, "wirklich loeschen");
        RightClick(app, 300, FirstRowY);
        ClickMenuItem(app, 300, FirstRowY, 3);
        Assert.IsFalse(File.Exists(target));
    }

    [TestMethod]
    public void Menu_DrawnAtWindowOrigin_HitsRowsRelativeToContent()
    {
        string target = Path.Combine(directory, "weg.txt");
        File.WriteAllText(target, "x");
        var app = StartDrawn(new FileService(directory));
        // Fensterinhalt bei (100, 50): Zeiger kommen relativ dazu, das Menue lebt in Bildschirmkoordinaten.
        var surface = new PixelSurface(1000, 700, new int[1000 * 700]);
        app.Draw(surface, 100, 50, 796, 526, true);
        RightClick(app, 300, FirstRowY);
        app.Draw(surface, 100, 50, 796, 526, true);
        Assert.IsTrue(app.IsMenuOpen);
        ClickMenuItem(app, 300, FirstRowY, 3);
        StringAssert.Contains(app.Status, "wirklich loeschen");
        RightClick(app, 300, FirstRowY);
        app.Draw(surface, 140, 50, 796, 526, true);
        Assert.IsFalse(app.IsMenuOpen, "Wandert der Fensterinhalt, schliesst das Menue.");
    }

    [TestMethod]
    public void UiList_IndexAt_RespectsScrollOffset()
    {
        var list = new UiList { Bounds = new(10, 20, 200, 100) };
        list.SetItems(["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"]);
        var painter = new UiPainter(new byte[4096], 8, 16);
        list.Draw(new PixelSurface(300, 200, new int[300 * 200]), painter, 0, 0, true);
        // Zeile 24 px, Rand 4 px: oben beginnt Eintrag 0.
        Assert.AreEqual(0, list.IndexAt(50, 20 + 4 + 1));
        Assert.AreEqual(1, list.IndexAt(50, 20 + 4 + 24));
        Assert.AreEqual(-1, list.IndexAt(50, 20 + 2), "Der Rand oben gehoert zu keiner Zeile.");
        Assert.AreEqual(-1, list.IndexAt(5, 40), "Links ausserhalb.");
        list.Handle(new(InputEventType.PointerScroll, X: 50, Y: 50, ScrollDelta: -1));
        list.Draw(new PixelSurface(300, 200, new int[300 * 200]), painter, 0, 0, true);
        Assert.AreEqual(3, list.IndexAt(50, 20 + 4 + 1), "Drei Zeilen weitergerollt.");
        list.SetItems(["a", "b"]);
        Assert.AreEqual(-1, list.IndexAt(50, 20 + 4 + 2 * 24), "Hinter dem letzten Eintrag.");
    }
}
