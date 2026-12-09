using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FileManagerTrashTests
{
    // Layout wie FileManagerTests: erste Zeile ab y 148 bei 796 x 526 und 8 x 16-Schrift.
    private const int FirstRowY = 148;
    private const int ListRow = 24;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private string root = "";
    private string home = "";

    [TestInitialize]
    public void Create()
    {
        root = Path.Combine(Path.GetTempPath(), "zehos-fm-trash-" + Guid.NewGuid().ToString("N"));
        home = Path.Combine(root, "home");
        Directory.CreateDirectory(home);
    }

    [TestCleanup]
    public void Remove() => Directory.Delete(root, true);

    private string TrashFolder => Path.Combine(home, Trash.FolderName);

    private FileManagerApp Start(string start, bool withHome = true)
    {
        var files = new FileService(start, session: withHome ? new UserSession("1", "u", false, home) : null);
        var app = new FileManagerApp(files, painter, _ => true);
        app.Start();
        app.Update(1000);
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        return app;
    }

    private static void Click(FileManagerApp app, int x, int y)
    {
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    private static void Key(FileManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));
    private static void Release(FileManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyUp, KeyCode: (byte)key));

    // Rechtsklick auf die erste Zeile und den Eintrag mit dieser Beschriftung waehlen.
    private static void Menu(FileManagerApp app, string label)
    {
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Right));
        int index = Array.IndexOf(app.MenuLabels, label);
        Assert.IsTrue(index >= 0, $"Menue ohne \"{label}\": {string.Join(", ", app.MenuLabels)}");
        Click(app, 310, app.MenuBounds.Y + 4 + index * 36 + 10);
    }

    // Rueckfrage bestaetigen: Fokus liegt auf "Abbrechen", Tab wechselt zum bestaetigenden Knopf.
    private static void Confirm(FileManagerApp app)
    {
        Assert.IsTrue(app.ConfirmOpen);
        Key(app, PhysicalKey.Tab);
        Key(app, PhysicalKey.Enter);
    }

    [TestMethod]
    public void Delete_FileInHome_GoesToTrash_NoPrompt()
    {
        string target = Path.Combine(home, "a.txt");
        File.WriteAllText(target, "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));
        Assert.IsTrue(File.Exists(Path.Combine(TrashFolder, "a.txt")));
        Assert.AreEqual("In den Papierkorb gelegt: a.txt", app.Status);
        Assert.IsFalse(app.ConfirmOpen);
    }

    [TestMethod]
    public void ShiftDelete_AsksTwice_DeletesPermanently()
    {
        string target = Path.Combine(home, "a.txt");
        File.WriteAllText(target, "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.LeftShift);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target), "Der erste Druck fragt nur nach.");
        StringAssert.Contains(app.Status, "wirklich loeschen");
        Release(app, PhysicalKey.LeftShift);
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));
        Assert.IsFalse(Directory.Exists(TrashFolder), "Endgueltig geloescht, nichts im Papierkorb.");
    }

    [TestMethod]
    public void Delete_FileOutsideHome_UsesTwoStepPrompt()
    {
        string other = Path.Combine(root, "anders");
        Directory.CreateDirectory(other);
        string target = Path.Combine(other, "a.txt");
        File.WriteAllText(target, "x");
        var app = Start(other);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target));
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));
        Assert.IsFalse(Directory.Exists(TrashFolder));
    }

    [TestMethod]
    public void Delete_WithoutHome_UsesTwoStepPrompt_NoTrashPlace()
    {
        string target = Path.Combine(home, "a.txt");
        File.WriteAllText(target, "x");
        var app = Start(home, withHome: false);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target));
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));
    }

    [TestMethod]
    public void TrashPlace_ListsEntries()
    {
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        app.LoadDirectory(TrashFolder, true);
        Assert.AreEqual(TrashFolder, app.Location);
        Assert.AreEqual(Path.Combine(TrashFolder, "a.txt"), app.SelectedPath, "index.txt erscheint nicht, nur der Eintrag.");
        Menu(app, "Wiederherstellen");
        Assert.IsTrue(File.Exists(Path.Combine(home, "a.txt")));
        Assert.AreEqual("Wiederhergestellt: a.txt", app.Status);
        Assert.IsNull(app.SelectedPath, "Nach dem Wiederherstellen ist der Papierkorb leer.");
    }

    [TestMethod]
    public void TrashPlace_Menu_HasOnlyTrashActions()
    {
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        app.LoadDirectory(TrashFolder, true);
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Right));
        foreach (string label in new[] { "Bearbeiten", "Umbenennen", "Loeschen", "Ordner neu" })
            CollectionAssert.DoesNotContain(app.MenuLabels, label);
        foreach (string label in new[] { "Wiederherstellen", "Endgueltig loeschen", "Papierkorb leeren" })
            CollectionAssert.Contains(app.MenuLabels, label);
    }

    // FE-Gastpruefung: Im Papierkorb boten Menue und Strg+X/V Ausschneiden, Einfuegen und Neue Datei an; das umging den Index
    // (eingefuegte Dateien unsichtbar im Papierkorb, ausgeschnittene ohne Wiederherstellen-Zeile).
    [TestMethod]
    public void TrashPlace_NoCutPasteOrNewFile()
    {
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        File.WriteAllText(Path.Combine(home, "b.txt"), "y");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Click(app, 300, FirstRowY + ListRow);
        Assert.AreEqual(Path.Combine(home, "b.txt"), app.SelectedPath, "Zeile 0 ist der Ordner .Papierkorb.");
        Ctrl(app, 46);
        app.LoadDirectory(TrashFolder, true);
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Right));
        foreach (string label in new[] { "Neue Datei", "Ausschneiden", "Einfuegen" })
            CollectionAssert.DoesNotContain(app.MenuLabels, label);
        Key(app, PhysicalKey.Escape);
        Ctrl(app, 47);
        app.Update(1000);
        Assert.IsFalse(File.Exists(Path.Combine(TrashFolder, "b.txt")), "Strg+V legt nichts am Index vorbei in den Papierkorb.");
        Ctrl(app, 45);
        app.LoadDirectory(home, true);
        Ctrl(app, 47);
        app.Update(1000);
        Assert.IsTrue(File.Exists(Path.Combine(TrashFolder, "a.txt")), "Strg+X im Papierkorb nimmt die Datei nicht heraus.");
        FileClipboard.Clear();
    }

    private static void Ctrl(FileManagerApp app, byte letter)
    {
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        app.Handle(new(InputEventType.KeyDown, KeyCode: letter));
        app.Handle(new(InputEventType.KeyUp, KeyCode: letter));
        app.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
    }

    [TestMethod]
    public void TrashPlace_Delete_AsksThenDeletesPermanently()
    {
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        app.LoadDirectory(TrashFolder, true);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(app.CapturesEscape);
        Confirm(app);
        Assert.IsFalse(File.Exists(Path.Combine(TrashFolder, "a.txt")));
        Assert.AreEqual("Endgueltig geloescht: a.txt", app.Status);
    }

    [TestMethod]
    public void Empty_Cancelled_KeepsFiles()
    {
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        app.LoadDirectory(TrashFolder, true);
        Menu(app, "Papierkorb leeren");
        Assert.IsTrue(app.ConfirmOpen);
        Key(app, PhysicalKey.Escape);
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsTrue(File.Exists(Path.Combine(TrashFolder, "a.txt")));

        Menu(app, "Papierkorb leeren");
        Confirm(app);
        Assert.IsFalse(File.Exists(Path.Combine(TrashFolder, "a.txt")));
        Assert.AreEqual("Papierkorb geleert.", app.Status);
    }

    [TestMethod]
    public void Put_Fails_ShowsError_FileStays()
    {
        string target = Path.Combine(home, "a.txt");
        File.WriteAllText(target, "x");
        // Ein Datei statt des Ordners .Papierkorb laesst Put scheitern; ersatzweise darf nichts endgueltig geloescht werden.
        File.WriteAllText(TrashFolder, "kein Ordner");
        var app = Start(home);
        // Reihenfolge der Liste folgt dem Dateisystem: die Zeile mit a.txt suchen.
        for (int row = 0; row < 2 && app.SelectedPath != target; row++) Click(app, 300, FirstRowY + row * ListRow);
        Assert.AreEqual(target, app.SelectedPath);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target));
        Assert.IsFalse(string.IsNullOrEmpty(app.Status));
        StringAssert.DoesNotMatch(app.Status, new System.Text.RegularExpressions.Regex("In den Papierkorb gelegt|wirklich loeschen"));
    }

    [TestMethod]
    public void Delete_PathNotStorable_AsksTwice_DeletesPermanently()
    {
        if (OperatingSystem.IsWindows()) Assert.Inconclusive("Windows kennt | nicht im Dateinamen.");
        string target = Path.Combine(home, "a|b.txt");
        File.WriteAllText(target, "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(target), "Der erste Druck fragt nur nach.");
        StringAssert.Contains(app.Status, Trash.NotStorableMessage);
        Key(app, PhysicalKey.Delete);
        Assert.IsFalse(File.Exists(target));
        Assert.IsFalse(Directory.Exists(TrashFolder), "Nichts ohne Indexzeile im Papierkorb.");
    }

    [TestMethod]
    public void TrashPlace_UnnormalizedPath_ShowsIndexView()
    {
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        app.LoadDirectory(home + Path.DirectorySeparatorChar + "." + Path.DirectorySeparatorChar + Trash.FolderName, true);
        Assert.AreEqual(TrashFolder, app.Location);
        Assert.AreEqual(Path.Combine(TrashFolder, "a.txt"), app.SelectedPath);
        // Nur die Indexansicht hat die Papierkorb-Aktionen; der rohe Ordner zeigte index.txt als loeschbare Datei.
        Menu(app, "Wiederherstellen");
        Assert.IsTrue(File.Exists(Path.Combine(home, "a.txt")));
    }

    [TestMethod]
    public void Delete_IndexInRawTrashFolder_Refused()
    {
        // Ein Ordner gleichen Namens, der nicht als Papierkorb angezeigt wird (anderer Ort oder auf FAT andere Schreibweise).
        string raw = Path.Combine(root, "anders", Trash.FolderName);
        Directory.CreateDirectory(raw);
        string index = Path.Combine(raw, Trash.IndexName);
        File.WriteAllText(index, "x");
        var app = Start(raw);
        Click(app, 300, FirstRowY);
        Assert.AreEqual(index, app.SelectedPath);
        Key(app, PhysicalKey.Delete);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(File.Exists(index));
        StringAssert.Contains(app.Status, "Index des Papierkorbs");
    }

    [TestMethod]
    public void TrashPlace_OpenConfirm_EscapeOrClose_KeepsFile()
    {
        string kept = Path.Combine(TrashFolder, "a.txt");
        File.WriteAllText(Path.Combine(home, "a.txt"), "x");
        var app = Start(home);
        Click(app, 300, FirstRowY);
        Key(app, PhysicalKey.Delete);
        app.LoadDirectory(TrashFolder, true);
        Key(app, PhysicalKey.Delete);
        Assert.IsTrue(app.ConfirmOpen);
        Key(app, PhysicalKey.Escape);
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsTrue(File.Exists(kept));

        Menu(app, "Papierkorb leeren");
        Assert.IsTrue(app.ConfirmOpen);
        app.Close();
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsTrue(File.Exists(kept), "Schliessen bricht die Rueckfrage ab.");
    }
}
