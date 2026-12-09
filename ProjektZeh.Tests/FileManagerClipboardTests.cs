using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit F3: Kopieren, Ausschneiden und Einfuegen im Dateimanager (Strg+C/X/V und Rechtsklickmenue).</summary>
[TestClass]
[DoNotParallelize]
public sealed class FileManagerClipboardTests
{
    // Standardlayout 796 x 526 mit 8 x 16-Schrift wie in FileManagerTests: erste Zeile ab y 140, Zeilenhoehe 24.
    private const int FirstRowY = 148;
    private const int ListRow = 24;
    private const byte C = 46, X = 45, V = 47, A = 30;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private string directory = "";

    [TestInitialize]
    public void Create()
    {
        directory = Path.Combine(Path.GetTempPath(), "zehos-clip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        // Die Ablage ist statisch und gilt fensteruebergreifend; jeder Test beginnt leer.
        FileClipboard.Clear();
    }

    [TestCleanup]
    public void Remove()
    {
        FileClipboard.Clear();
        DesktopClipboard.Clear();
        Directory.Delete(directory, true);
    }

    private FileManagerApp Start(FileService files)
    {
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

    private static void Control(FileManagerApp app, byte letter)
    {
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        app.Handle(new(InputEventType.KeyDown, KeyCode: letter));
        app.Handle(new(InputEventType.KeyUp, KeyCode: letter));
        app.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
    }

    private static void SelectRow(FileManagerApp app, int row) => Click(app, 300, FirstRowY + row * ListRow);

    private static void RightClick(FileManagerApp app, int x, int y) =>
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Right));

    private static void ClickMenuItem(FileManagerApp app, int menuX, int menuY, int index) => Click(app, menuX + 10, menuY + 4 + index * 36 + 10);

    private string In(params string[] parts) => Path.Combine([directory, .. parts]);

    [TestMethod]
    public void Copy_ThenPaste_SameFolder_CreatesKopie()
    {
        File.WriteAllText(In("a.txt"), "inhalt");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, C);
        Assert.IsTrue(File.Exists(In("a.txt")), "Kopieren aendert nichts auf der Platte.");
        Control(app, V);
        Assert.AreEqual("inhalt", File.ReadAllText(In("a (Kopie).txt")));
        Assert.AreEqual("inhalt", File.ReadAllText(In("a.txt")));
        StringAssert.Contains(app.Status, "Eingefuegt");
    }

    [TestMethod]
    public void Paste_Twice_CreatesKopie2()
    {
        File.WriteAllText(In("a.txt"), "x");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, C);
        Control(app, V);
        Control(app, V);
        Assert.IsTrue(File.Exists(In("a (Kopie).txt")));
        Assert.IsTrue(File.Exists(In("a (Kopie 2).txt")));
        Assert.AreEqual(3, Directory.GetFiles(directory).Length);
    }

    [TestMethod]
    public void Paste_HeldKey_RepeatsAreIgnored()
    {
        File.WriteAllText(In("a.txt"), "x");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, C);
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        app.Handle(new(InputEventType.KeyDown, KeyCode: V));
        app.Handle(new(InputEventType.KeyDown, KeyCode: V, IsRepeat: true));
        app.Handle(new(InputEventType.KeyDown, KeyCode: V, IsRepeat: true));
        Assert.AreEqual(2, Directory.GetFiles(directory).Length, "Nur der erste Druck fuegt ein.");
    }

    [TestMethod]
    public void Cut_ThenPaste_MovesFile_ClearsClipboard()
    {
        Directory.CreateDirectory(In("ziel"));
        File.WriteAllText(In("b.txt"), "verschoben");
        var app = Start(new FileService(directory));
        // Ordner stehen vor Dateien: Zeile 0 ist "ziel", Zeile 1 "b.txt".
        SelectRow(app, 1);
        Assert.AreEqual(In("b.txt"), app.SelectedPath);
        Control(app, X);
        Assert.IsTrue(File.Exists(In("b.txt")), "Ausschneiden allein verschiebt nichts.");
        app.LoadDirectory(In("ziel"), true);
        Control(app, V);
        Assert.IsFalse(File.Exists(In("b.txt")));
        Assert.AreEqual("verschoben", File.ReadAllText(In("ziel", "b.txt")));
        Assert.IsNull(FileClipboard.Get(0));
        Control(app, V);
        Assert.AreEqual("Nichts zum Einfuegen.", app.Status);
    }

    [TestMethod]
    public void Cut_PasteInSameFolder_ChangesNothing()
    {
        File.WriteAllText(In("b.txt"), "x");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, X);
        Control(app, V);
        CollectionAssert.AreEqual(new[] { In("b.txt") }, Directory.GetFiles(directory));
        Assert.IsNotNull(FileClipboard.Get(0), "Der Eintrag bleibt fuer einen anderen Ordner.");
    }

    [TestMethod]
    public void Cut_OnFolder_Rejected()
    {
        Directory.CreateDirectory(In("ordner"));
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, X);
        Assert.IsNull(FileClipboard.Get(0));
        StringAssert.Contains(app.Status, "nicht ausschneiden");
        RightClick(app, 300, FirstRowY);
        CollectionAssert.DoesNotContain(app.MenuLabels, "Ausschneiden");
        CollectionAssert.Contains(app.MenuLabels, "Kopieren");
    }

    [TestMethod]
    public void Copy_Folder_PasteUsesCopyTree()
    {
        Directory.CreateDirectory(In("ordner", "innen"));
        File.WriteAllText(In("ordner", "innen", "x.txt"), "tief");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, C);
        Control(app, V);
        Assert.AreEqual("tief", File.ReadAllText(In("ordner (Kopie)", "innen", "x.txt")));
        Assert.IsTrue(File.Exists(In("ordner", "innen", "x.txt")));
    }

    [TestMethod]
    public void Copy_Folder_PasteIntoItself_ShowsServiceError()
    {
        Directory.CreateDirectory(In("ordner"));
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, C);
        app.LoadDirectory(In("ordner"), true);
        Control(app, V);
        Assert.AreEqual(0, Directory.GetFileSystemEntries(In("ordner")).Length, "CopyTree lehnt ein Ziel in der Quelle ab.");
        Assert.IsFalse(app.Status.StartsWith("Eingefuegt", StringComparison.Ordinal), app.Status);
    }

    [TestMethod]
    public void Paste_AfterRelogin_NothingToPaste()
    {
        File.WriteAllText(In("a.txt"), "x");
        var session = new UserSession("alice", "alice", false, directory);
        var app = Start(new FileService(directory, session: session));
        SelectRow(app, 0);
        Control(app, C);
        session.Logout();
        session.Login("alice", "alice", false, directory);
        Control(app, V);
        Assert.AreEqual("Nichts zum Einfuegen.", app.Status);
        Assert.AreEqual(1, Directory.GetFiles(directory).Length);
    }

    [TestMethod]
    public void Paste_FromSecondWindow_SameLogin()
    {
        Directory.CreateDirectory(In("ziel"));
        File.WriteAllText(In("a.txt"), "x");
        var session = new UserSession("alice", "alice", false, directory);
        var first = Start(new FileService(directory, session: session));
        SelectRow(first, 1);
        Control(first, C);
        var second = Start(new FileService(directory, session: session));
        second.LoadDirectory(In("ziel"), true);
        // Kuerzel wirken nur mit Fokus in der Liste; ein Klick auf die leere Liste genuegt.
        Click(second, 300, FirstRowY);
        Control(second, V);
        Assert.IsTrue(File.Exists(In("ziel", "a.txt")), second.Status);
    }

    [TestMethod]
    public void Paste_InVirtualLocation_Rejected()
    {
        File.WriteAllText(In("a.txt"), "x");
        // Virtuelle Orte brauchen eine Anmeldung und eine Quelle fuer Inhalte (wie VirtualFileManagerTests).
        var app = Start(new FileService(directory, session: new UserSession("2", "bob", false, directory),
            virtualSource: _ => ResultObjectFactory.CreateSuccess(Encoding.UTF8.GetBytes("inhalt\n"))));
        SelectRow(app, 0);
        Control(app, C);
        app.LoadDirectory("/proc", true);
        Assert.AreEqual("/proc", app.Location);
        Control(app, V);
        Assert.AreEqual("/proc, /sys und /dev sind nur lesbar.", app.Status);
        RightClick(app, 300, FirstRowY + 20 * ListRow);
        CollectionAssert.DoesNotContain(app.MenuLabels, "Einfuegen");
    }

    [TestMethod]
    public void Paste_SourceGone_ShowsServiceError()
    {
        File.WriteAllText(In("a.txt"), "x");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Control(app, C);
        File.Delete(In("a.txt"));
        Control(app, V);
        Assert.AreEqual(0, Directory.GetFiles(directory).Length);
        Assert.IsTrue(app.Status.Length > 0 && !app.Status.StartsWith("Eingefuegt", StringComparison.Ordinal), app.Status);
    }

    [TestMethod]
    public void CtrlC_WithFocusInPathBox_CopiesTextNotFile()
    {
        File.WriteAllText(In("a.txt"), "x");
        DesktopClipboard.Clear();
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        Click(app, 400, 30);
        Control(app, A);
        Control(app, C);
        Assert.AreEqual(directory, DesktopClipboard.Text);
        Assert.IsNull(FileClipboard.Get(0), "Im Pfadfeld kopiert Strg+C Text, keine Datei.");
        Control(app, V);
        Assert.AreEqual(1, Directory.GetFiles(directory).Length);
    }

    [TestMethod]
    public void Menu_CopyAndPaste_WorkLikeShortcuts()
    {
        File.WriteAllText(In("a.txt"), "x");
        var app = Start(new FileService(directory));
        RightClick(app, 300, FirstRowY);
        int copy = Array.IndexOf(app.MenuLabels, "Kopieren");
        Assert.IsTrue(copy >= 0);
        CollectionAssert.DoesNotContain(app.MenuLabels, "Einfuegen", "Ohne gemerkten Eintrag gibt es nichts einzufuegen.");
        ClickMenuItem(app, 300, FirstRowY, copy);
        Assert.IsFalse(app.IsMenuOpen);
        // Freie Flaeche: nur Ordner neu, Aktualisieren, Einfuegen.
        RightClick(app, 300, FirstRowY + 2 * ListRow);
        int paste = Array.IndexOf(app.MenuLabels, "Einfuegen");
        Assert.IsTrue(paste >= 0, string.Join(",", app.MenuLabels));
        ClickMenuItem(app, 300, FirstRowY + 2 * ListRow, paste);
        Assert.IsTrue(File.Exists(In("a (Kopie).txt")));
    }

    [TestMethod]
    public void FreeName_CountsUpAndStopsAt99()
    {
        string folder = Path.Combine("x", "y");
        Assert.AreEqual("n.txt", FileManagerApp.FreeName(folder, "n.txt", _ => false));
        Assert.AreEqual("n (Kopie).txt", FileManagerApp.FreeName(folder, "n.txt", path => path.EndsWith("n.txt", StringComparison.Ordinal)));
        Assert.AreEqual(".profil (Kopie)", FileManagerApp.FreeName(folder, ".profil", path => path.EndsWith(".profil", StringComparison.Ordinal)));
        Assert.AreEqual("Ordner (Kopie 3)", FileManagerApp.FreeName(folder, "Ordner",
            path => !path.EndsWith("(Kopie 3)", StringComparison.Ordinal)));
        Assert.IsNull(FileManagerApp.FreeName(folder, "n.txt", _ => true));
    }
}
