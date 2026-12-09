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

    private static void ClickMenuItem(FileManagerApp app, int menuX, int menuY, int index) => Click(app, menuX + 10, app.MenuBounds.Y + 4 + index * 36 + 10);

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
        StringAssert.Contains(app.Status, "Eingefügt");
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
        Assert.AreEqual("Nichts zum Einfügen.", app.Status);
    }

    // Review F3 P2: Scheitert das Verschieben, bleiben Quelle und Ablage; der Benutzer kann es erneut versuchen.
    [TestMethod]
    public void Cut_TargetTakenAtMove_SourceAndClipboardStay()
    {
        Directory.CreateDirectory(In("ziel"));
        File.WriteAllText(In("b.txt"), "bleibt");
        // Ziel entsteht zwischen Auflistung und Verschieben (anderes Fenster, Prozess): MoveFile meldet es erst beim Rename.
        var app = Start(new FileService(directory, (_, _, _) => throw new IOException("Das Ziel existiert bereits.")));
        SelectRow(app, 1);
        Control(app, X);
        app.LoadDirectory(In("ziel"), true);
        Control(app, V);
        Assert.AreEqual("bleibt", File.ReadAllText(In("b.txt")));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(In("ziel")).Length);
        StringAssert.Contains(app.Status, "existiert bereits");
        Assert.IsTrue(FileClipboard.Get(0) is { Cut: true } clip && clip.Path == In("b.txt"), "Der Eintrag bleibt fuer einen zweiten Versuch.");
    }

    // Gesicherte Wurzel wie in SecuredFileServiceTests: Besitzer "1", alle duerfen lesen und schreiben; "ziel" und "fremd.txt"
    // gehoeren "1" und sind fuer andere nur lesbar, "eigen" und "b.txt" gehoeren alice.
    private (FileService Alice, FileAccessControl Access) Secured()
    {
        var access = new FileAccessControl(directory);
        access.Initialize();
        access.Assign(directory, "1");
        access.Grant(directory, "*", FilePermission.Read | FilePermission.Write);
        access.Persist = ResultErr.CreateSuccess;
        var owner = new FileService(directory, access: access, session: new UserSession("1", "owner", false, directory));
        Assert.IsTrue(owner.CreateDirectory("ziel").IsOK());
        Assert.IsTrue(owner.WriteText("fremd.txt", "fremd").IsOK());
        access.Grant(In("ziel"), "*", FilePermission.Read);
        access.Grant(In("fremd.txt"), "*", FilePermission.Read);
        var alice = new FileService(directory, access: access, session: new UserSession("2", "alice", false, directory));
        Assert.IsTrue(alice.CreateDirectory("eigen").IsOK());
        Assert.IsTrue(alice.WriteText("b.txt", "meins").IsOK());
        return (alice, access);
    }

    private static void SelectNamed(FileManagerApp app, string path)
    {
        for (int row = 0; row < 6; row++)
        {
            SelectRow(app, row);
            if (app.SelectedPath == path) return;
        }
        Assert.Fail("Nicht in der Liste: " + path);
    }

    [TestMethod]
    public void Cut_IntoReadOnlyFolder_Denied_SourceAndClipboardStay()
    {
        var (alice, access) = Secured();
        var app = Start(alice);
        SelectNamed(app, In("b.txt"));
        Control(app, X);
        app.LoadDirectory(In("ziel"), true);
        Control(app, V);
        Assert.AreEqual("meins", File.ReadAllText(In("b.txt")));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(In("ziel")).Length);
        Assert.IsFalse(access.Contains(In("ziel", "b.txt")), "Kein Rechteeintrag ohne Datei.");
        StringAssert.Contains(app.Status, "Zugriff verweigert");
        Assert.IsNotNull(FileClipboard.Get(alice.Session!.Generation));
    }

    [TestMethod]
    public void Cut_ReadOnlySource_Denied_SourceAndClipboardStay()
    {
        var (alice, access) = Secured();
        var app = Start(alice);
        SelectNamed(app, In("fremd.txt"));
        Control(app, X);
        app.LoadDirectory(In("eigen"), true);
        Control(app, V);
        Assert.AreEqual("fremd", File.ReadAllText(In("fremd.txt")));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(In("eigen")).Length);
        Assert.IsTrue(access.IsOwner(In("fremd.txt"), "1"), "Die Quelle behaelt ihren Besitzer.");
        StringAssert.Contains(app.Status, "Zugriff verweigert");
        Assert.IsNotNull(FileClipboard.Get(alice.Session!.Generation));
    }

    [TestMethod]
    public void Copy_ReadOnlySource_IntoOwnFolder_Allowed()
    {
        var (alice, access) = Secured();
        var app = Start(alice);
        SelectNamed(app, In("fremd.txt"));
        Control(app, C);
        app.LoadDirectory(In("eigen"), true);
        Control(app, V);
        Assert.AreEqual("fremd", File.ReadAllText(In("eigen", "fremd.txt")), app.Status);
        Assert.IsTrue(access.IsOwner(In("eigen", "fremd.txt"), "2"), "Die Kopie gehoert dem, der sie anlegt.");
        Assert.AreEqual("fremd", File.ReadAllText(In("fremd.txt")));
    }

    [TestMethod]
    public void Copy_IntoReadOnlyFolder_Denied_NothingCreated()
    {
        var (alice, access) = Secured();
        var app = Start(alice);
        SelectNamed(app, In("b.txt"));
        Control(app, C);
        app.LoadDirectory(In("ziel"), true);
        Control(app, V);
        Assert.AreEqual(0, Directory.GetFileSystemEntries(In("ziel")).Length, "Auch keine Temp-Datei.");
        Assert.IsFalse(access.Contains(In("ziel", "b.txt")));
        StringAssert.Contains(app.Status, "Zugriff verweigert");
    }

    // Review F3 P3: Auf ext2 (Rechteverwaltung mit Ordinal) sind „A“ und „a“ verschiedene Ordner; Ausschneiden dorthin verschiebt.
    [TestMethod]
    public void Cut_IntoFolderDifferingOnlyInCase_CaseSensitiveVolume_Moves()
    {
        // Der Test braucht zwei echte Ordner „A“ und „a“; auf case-insensitiven Host-Dateisystemen (Windows, macOS) gibt es sie nicht.
        if (!HostIsCaseSensitive()) Assert.Inconclusive("Braucht ein Host-Dateisystem mit Gross-/Kleinschreibung (wie ext2).");
        var access = new FileAccessControl(directory, StringComparison.Ordinal);
        access.Initialize();
        access.Assign(directory, "1");
        access.Grant(directory, "*", FilePermission.Read | FilePermission.Write);
        access.Persist = ResultErr.CreateSuccess;
        var alice = new FileService(directory, access: access, session: new UserSession("2", "alice", false, directory));
        Assert.IsTrue(alice.CreateDirectory("A").IsOK());
        Assert.IsTrue(alice.CreateDirectory("a").IsOK());
        Assert.IsTrue(alice.WriteText("A/b.txt", "x").IsOK());
        var app = Start(alice);
        app.LoadDirectory(In("A"), true);
        SelectRow(app, 0);
        Control(app, X);
        app.LoadDirectory(In("a"), true);
        Control(app, V);
        Assert.IsTrue(File.Exists(In("a", "b.txt")), app.Status);
        Assert.IsFalse(File.Exists(In("A", "b.txt")));
    }

    // Probe am Testordner selbst statt am Betriebssystem: entscheidend ist das Dateisystem unter dem Temp-Pfad.
    private bool HostIsCaseSensitive()
    {
        string probe = In("probe-Gross");
        File.WriteAllText(probe, "");
        bool sensitive = !File.Exists(In("PROBE-GROSS"));
        File.Delete(probe);
        return sensitive;
    }

    // Gegenprobe ohne Rechteverwaltung (FAT): gleicher Ordner in anderer Schreibweise bleibt „schon in diesem Ordner“.
    [TestMethod]
    public void Cut_SameFolderOtherCase_WithoutAccessControl_ChangesNothing()
    {
        File.WriteAllText(In("b.txt"), "x");
        var app = Start(new FileService(directory));
        SelectRow(app, 0);
        // Gemerkt unter anderer Schreibweise des Ordners (FAT liefert beide Namen fuer denselben Ordner).
        FileClipboard.Set(In("b.txt").Replace("zehos-clip-", "ZEHOS-CLIP-", StringComparison.Ordinal), false, true, 0);
        Control(app, V);
        Assert.AreEqual("Die Datei liegt schon in diesem Ordner.", app.Status);
        Assert.IsTrue(File.Exists(In("b.txt")));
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
        Assert.IsFalse(app.Status.StartsWith("Eingefügt", StringComparison.Ordinal), app.Status);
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
        Assert.AreEqual("Nichts zum Einfügen.", app.Status);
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
        CollectionAssert.DoesNotContain(app.MenuLabels, "Einfügen");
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
        Assert.IsTrue(app.Status.Length > 0 && !app.Status.StartsWith("Eingefügt", StringComparison.Ordinal), app.Status);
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
        CollectionAssert.DoesNotContain(app.MenuLabels, "Einfügen", "Ohne gemerkten Eintrag gibt es nichts einzufuegen.");
        ClickMenuItem(app, 300, FirstRowY, copy);
        Assert.IsFalse(app.IsMenuOpen);
        // Freie Flaeche: nur Ordner neu, Aktualisieren, Einfuegen.
        RightClick(app, 300, FirstRowY + 2 * ListRow);
        int paste = Array.IndexOf(app.MenuLabels, "Einfügen");
        Assert.IsTrue(paste >= 0, string.Join(",", app.MenuLabels));
        ClickMenuItem(app, 300, FirstRowY + 2 * ListRow, paste);
        Assert.IsTrue(File.Exists(In("a (Kopie).txt")));
    }

    // Fensterinhalt mit der 16x32-Schrift des Kernels: Standardfenster bei 1920x1080 und das Fenster bei 1024x768.
    [TestMethod]
    [DataRow(1098, 658)]
    [DataRow(1006, 655)]
    public void Menu_AfterCopy_FitsWindow_AndReachesPropertiesByMouse(int width, int height)
    {
        const int menuRow = 52;
        File.WriteAllText(In("a.txt"), "x");
        var app = new FileManagerApp(new FileService(directory), new UiPainter(new byte[256 * 64], 16, 32), _ => true);
        app.Start();
        app.Update(1000);
        app.Draw(new PixelSurface(width, height, new int[width * height]), 0, 0, width, height, true);
        Click(app, 590, 176);
        Control(app, C);
        RightClick(app, 590, 176);
        Assert.AreEqual("Eigenschaften", app.MenuLabels[^1]);
        CollectionAssert.Contains(app.MenuLabels, "Einfügen");
        var menu = app.MenuBounds;
        Assert.IsTrue(menu.Y >= 0 && menu.Y + menu.Height <= height, menu.ToString());
        // Pfeilzeile unten, danach steht Eigenschaften direkt darueber.
        Click(app, menu.X + 20, menu.Y + menu.Height - 4 - menuRow / 2);
        Assert.IsTrue(app.IsMenuOpen);
        Click(app, menu.X + 20, menu.Y + menu.Height - 4 - menuRow - menuRow / 2);
        Assert.IsFalse(app.IsMenuOpen);
        StringAssert.Contains(app.Status, "a.txt | Datei | ");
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
