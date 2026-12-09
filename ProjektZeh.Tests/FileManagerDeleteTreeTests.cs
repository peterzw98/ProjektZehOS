using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FileManagerDeleteTreeTests
{

    // Verknuepfungen anzulegen braucht unter Windows besondere Rechte; ohne sie ist der Test nicht aussagekraeftig statt rot.
    private static void CreateDirLinkOrSkip(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("Symlinks sind hier nicht erlaubt: " + exception.Message);
        }
    }

    // Layout wie FileManagerTests: erste Zeile ab y 148 bei 796 x 526 und 8 x 16-Schrift.
    private const int FirstRowY = 148;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private string root = "";

    [TestInitialize]
    public void Create()
    {
        root = Path.Combine(Path.GetTempPath(), "zehos-fm-tree-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    [TestCleanup]
    public void Remove() => Directory.Delete(root, true);

    private sealed class Lease : IDisposable { public void Dispose() { } }

    private FileManagerApp Start(FileService? files = null)
    {
        var app = new FileManagerApp(files ?? new FileService(root), painter, _ => true);
        app.Start();
        app.Update(1000);
        app.Draw(new PixelSurface(796, 526, new int[796 * 526]), 0, 0, 796, 526, true);
        return app;
    }

    private static void Key(FileManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    // Ersten Eintrag waehlen und Entf druecken; Auftraege laufen ohne Hintergrunddienst sofort.
    private static void DeleteFirst(FileManagerApp app)
    {
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: 300, Y: FirstRowY, Button: PointerButtons.Left));
        Key(app, PhysicalKey.Delete);
        app.Update(2000);
    }

    // Fokus liegt auf "Abbrechen", Tab wechselt zum bestaetigenden Knopf.
    private static void Confirm(FileManagerApp app)
    {
        Assert.IsTrue(app.ConfirmOpen);
        Key(app, PhysicalKey.Tab);
        Key(app, PhysicalKey.Enter);
        app.Update(3000);
    }

    // Ordner "baum" mit a/, a/x.txt, a/y.txt, b.txt: vier Eintraege.
    private string CreateTree()
    {
        string tree = Path.Combine(root, "baum");
        Directory.CreateDirectory(Path.Combine(tree, "a"));
        File.WriteAllText(Path.Combine(tree, "a", "x.txt"), "x");
        File.WriteAllText(Path.Combine(tree, "a", "y.txt"), "y");
        File.WriteAllText(Path.Combine(tree, "b.txt"), "b");
        return tree;
    }

    [TestMethod]
    public void Delete_EmptyFolder_AsBefore()
    {
        string folder = Path.Combine(root, "leer");
        Directory.CreateDirectory(folder);
        var app = Start();
        DeleteFirst(app);
        Assert.IsFalse(app.ConfirmOpen, "Ein leerer Ordner braucht keine Rueckfrage mit Zahl.");
        Assert.IsTrue(Directory.Exists(folder), "Der erste Druck fragt nur nach.");
        StringAssert.Contains(app.Status, "wirklich löschen");
        Key(app, PhysicalKey.Delete);
        app.Update(2000);
        Assert.IsFalse(Directory.Exists(folder));
        Assert.AreEqual("Gelöscht: leer", app.Status);
    }

    [TestMethod]
    public void Delete_FullFolder_AsksWithCount()
    {
        string tree = CreateTree();
        var app = Start();
        DeleteFirst(app);
        Assert.IsTrue(app.ConfirmOpen);
        Assert.IsTrue(app.CapturesEscape, "Esc schliesst die Rueckfrage, nicht das Fenster.");
        StringAssert.Contains(app.TreePrompt, "Ordner baum mit 4 Einträgen endgültig löschen?");
        StringAssert.Contains(app.TreePrompt, "nicht rückgängig");
        Assert.IsTrue(Directory.Exists(tree));
    }

    [TestMethod]
    public void Delete_FullFolder_Confirmed_RemovesTree()
    {
        string tree = CreateTree();
        var app = Start();
        DeleteFirst(app);
        Confirm(app);
        Assert.IsFalse(Directory.Exists(tree));
        Assert.AreEqual("Gelöscht: baum mit 4 Einträgen", app.Status, "Dieselbe Zahl wie in der Rueckfrage.");
        Assert.IsNull(app.SelectedPath, "Die Liste ist neu geladen und leer.");
    }

    [TestMethod]
    public void Delete_FullFolder_Cancelled_KeepsTree()
    {
        string tree = CreateTree();
        var app = Start();
        DeleteFirst(app);
        Key(app, PhysicalKey.Escape);
        app.Update(3000);
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsTrue(File.Exists(Path.Combine(tree, "a", "x.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(tree, "b.txt")));
        // Ein erneutes Entf fragt wieder mit Zahl, statt ueber die alte zweite Stufe zu loeschen.
        DeleteFirst(app);
        Assert.IsTrue(app.ConfirmOpen);
        Assert.IsTrue(Directory.Exists(tree));
    }

    [TestMethod]
    public void Delete_FullFolder_PartialFailure_ShowsCountAndError()
    {
        string tree = CreateTree();
        int leases = 0;
        // Der dritte Schreibzugriff scheitert: zwei Eintraege sind dann geloescht.
        var files = new FileService(root, tryBeginWrite: () => ++leases == 3 ? null : new Lease());
        var app = Start(files);
        DeleteFirst(app);
        Confirm(app);
        StringAssert.Contains(app.Status, "nach 2 Eintraegen");
        StringAssert.Contains(app.Status, "Quelllaufwerk ist");
        Assert.IsTrue(Directory.Exists(tree), "Der Rest bleibt (FE2).");
        Assert.AreEqual(2, Directory.GetFileSystemEntries(tree, "*", SearchOption.AllDirectories).Length);
        Assert.AreEqual(tree, app.SelectedPath, "Nach dem Teilerfolg ist die Liste neu geladen.");
    }

    [TestMethod]
    public void Delete_FolderOverLimit_ShowsLimitMessage_NoPrompt()
    {
        string tree = Path.Combine(root, "voll");
        Directory.CreateDirectory(tree);
        for (int index = 0; index <= FileService.MaximumTreeEntries; index++) File.WriteAllText(Path.Combine(tree, $"{index}.txt"), "");
        var app = Start();
        DeleteFirst(app);
        Assert.IsFalse(app.ConfirmOpen);
        StringAssert.Contains(app.Status, $"hoechstens {FileService.MaximumTreeEntries} Eintraege");
        Assert.AreEqual(FileService.MaximumTreeEntries + 1, Directory.GetFiles(tree).Length);
    }

    [TestMethod]
    public void Delete_FolderGrewAfterCount_DeleteTreeStillChecksLimit()
    {
        string tree = CreateTree();
        var app = Start();
        DeleteFirst(app);
        Assert.IsTrue(app.ConfirmOpen);
        for (int index = 0; index < FileService.MaximumTreeEntries; index++) File.WriteAllText(Path.Combine(tree, $"{index}.txt"), "");
        Confirm(app);
        StringAssert.Contains(app.Status, $"hoechstens {FileService.MaximumTreeEntries} Eintraege");
        Assert.AreEqual(FileService.MaximumTreeEntries + 4, Directory.GetFileSystemEntries(tree, "*", SearchOption.AllDirectories).Length,
            "Nichts geloescht.");
    }

    [TestMethod]
    public void Delete_FullFolder_FromMenu_AsksWithCount()
    {
        CreateTree();
        var app = Start();
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Right));
        int index = Array.IndexOf(app.MenuLabels, "Löschen");
        Assert.IsTrue(index >= 0);
        app.Handle(new(InputEventType.PointerDown, X: 310, Y: app.MenuBounds.Y + 4 + index * 36 + 10, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: 310, Y: app.MenuBounds.Y + 4 + index * 36 + 10, Button: PointerButtons.Left));
        app.Update(2000);
        Assert.IsTrue(app.ConfirmOpen);
        StringAssert.Contains(app.TreePrompt, "4 Einträgen");
    }

    [TestMethod]
    public void Delete_FolderThatIsLink_RemovesOnlyLink_AsBefore()
    {
        // "link" sortiert vor "ziel" und steht damit in der ersten Zeile.
        string target = Path.Combine(root, "ziel"), link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "x.txt"), "x");
        CreateDirLinkOrSkip(link, target);
        var app = Start();
        DeleteFirst(app);
        Assert.IsFalse(app.ConfirmOpen, "Eine Verknuepfung wird nicht gezaehlt, sondern geht den bisherigen Weg.");
        StringAssert.Contains(app.Status, "wirklich löschen");
        Assert.IsTrue(Directory.Exists(link));
        Key(app, PhysicalKey.Delete);
        app.Update(2000);
        Assert.IsFalse(Directory.Exists(link) || File.Exists(link), "Die Verknuepfung ist weg.");
        Assert.IsTrue(File.Exists(Path.Combine(target, "x.txt")), "Ihr Ziel bleibt unberuehrt.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Delete_PathGuardRefusalDoesNotFallBackToSimpleDelete(bool fullPathInMessage)
    {
        string folder = Path.Combine(root, "link");
        Directory.CreateDirectory(folder);
        string child = Path.Combine(folder, "x.txt");
        File.WriteAllText(child, "x");
        string report = $"cause='Symlink' message='Symlink im Pfad: {(fullPathInMessage ? folder : "link")}'";
        bool reject = false;
        var files = new FileService(root, pathGuard: (candidate, _) => reject && candidate == folder
            ? ResultErr.CreateFailure(ResultCode.Failure, report) : ResultErr.CreateSuccess());
        var app = Start(files);
        reject = true;

        DeleteFirst(app);
        Assert.IsFalse(app.ConfirmOpen);
        StringAssert.Contains(app.Status, "cause='Symlink'");
        DeleteFirst(app);
        Assert.AreEqual("x", File.ReadAllText(child));
    }

    [TestMethod]
    public void Delete_FolderWithLinkInside_StaysRefused()
    {
        string tree = CreateTree(), outside = Path.Combine(root, "zz");
        Directory.CreateDirectory(outside);
        CreateDirLinkOrSkip(Path.Combine(tree, "link"), outside);
        var app = Start();
        DeleteFirst(app);
        Assert.IsFalse(app.ConfirmOpen);
        StringAssert.Contains(app.Status, "Verknuepfungen");
        // Kein Rueckfall auf den bisherigen Weg: Auch ein zweites Entf zaehlt wieder und meldet dasselbe.
        DeleteFirst(app);
        StringAssert.Contains(app.Status, "Verknuepfungen");
        Assert.IsTrue(File.Exists(Path.Combine(tree, "b.txt")));
        Assert.IsTrue(Directory.Exists(outside));
    }

    [TestMethod]
    public void Delete_TrashFolderWithContent_Refused()
    {
        string trash = Path.Combine(root, Trash.FolderName);
        Directory.CreateDirectory(trash);
        File.WriteAllText(Path.Combine(trash, Trash.IndexName), "");
        File.WriteAllText(Path.Combine(trash, "brief.txt"), "b");
        var app = Start();
        DeleteFirst(app);
        Assert.IsFalse(app.ConfirmOpen, "Keine Rueckfrage: Den Papierkorb leert nur \"Papierkorb leeren\".");
        StringAssert.Contains(app.Status, "Papierkorb leeren");
        Key(app, PhysicalKey.Delete);
        app.Update(2000);
        Assert.IsTrue(File.Exists(Path.Combine(trash, Trash.IndexName)), "Auch ein zweites Entf laesst Index und Inhalt.");
        Assert.IsTrue(File.Exists(Path.Combine(trash, "brief.txt")));
    }
}
