using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class TrashTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 15, 30, DateTimeKind.Utc);
    private string root = "";
    private string home = "";

    [TestInitialize]
    public void Create()
    {
        root = Path.Combine(Path.GetTempPath(), "zehos-trash-" + Guid.NewGuid().ToString("N"));
        home = Path.Combine(root, "home");
        Directory.CreateDirectory(home);
    }

    [TestCleanup]
    public void Remove() => Directory.Delete(root, true);

    private Trash Open(FileService? files = null) => new(files ?? new FileService(home), home) { UtcNow = () => Now };

    private string Index => Path.Combine(home, Trash.FolderName, Trash.IndexName);

    private string Write(string name, string text = "x")
    {
        string path = Path.Combine(home, name);
        File.WriteAllText(path, text);
        return path;
    }

    [TestMethod]
    public void Put_WritesIndexLine_ThenMovesFile()
    {
        string path = Write("a.txt", "inhalt");
        Assert.IsTrue(Open().Put(path).IsOK());
        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual("inhalt", File.ReadAllText(Path.Combine(home, ".Papierkorb", "a.txt")));
        Assert.AreEqual($"a.txt|{path}|2026-12-09T10:15:30Z\n", File.ReadAllText(Index));
    }

    [TestMethod]
    public void Put_MoveFails_RemovesIndexLine_FileStays()
    {
        string path = Path.Combine(home, "fehlt.txt");
        var trash = Open();
        Assert.IsFalse(trash.Put(path).IsOK());
        Assert.AreEqual("", File.ReadAllText(Index), "Die Zeile muss nach dem gescheiterten Verschieben wieder fehlen.");
        Assert.AreEqual(0, trash.List().Value!.Length);
    }

    [TestMethod]
    public void Put_PathWithoutRoundTrip_Rejected_NoIndexLine()
    {
        // Die Pruefung laeuft vor dem Verschieben; die Dateien muessen dafuer nicht existieren (Windows kennt | und \n nicht im Namen).
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("a.txt")).IsOK());
        foreach (string name in new[] { "a|b.txt", "a\nb.txt" })
        {
            string path = Path.Combine(home, name);
            Assert.IsFalse(Trash.Storable(path), name);
            var put = trash.Put(path);
            Assert.AreEqual(ResultCode.InvalidArgument, put.Code, name);
            Assert.AreEqual(Trash.NotStorableMessage, put.Message);
        }
        Assert.IsTrue(Trash.Storable(Path.Combine(home, "a (2).txt")));
        Assert.AreEqual(1, File.ReadAllText(Index).Count(c => c == '\n'), "Nur die Zeile von a.txt.");
    }

    [TestMethod]
    public void Put_SameNameTwice_SecondGetsFreeName()
    {
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("a.txt", "1")).IsOK());
        Assert.IsTrue(trash.Put(Write("a.txt", "2")).IsOK());
        Assert.AreEqual("2", File.ReadAllText(Path.Combine(trash.Directory, "a (2).txt")));
        CollectionAssert.AreEqual(new[] { "a.txt", "a (2).txt" }, Array.ConvertAll(trash.List().Value!, entry => entry.Name));
    }

    [TestMethod]
    public void Put_NameDiffersOnlyInCase_GetsFreeName()
    {
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("Notiz.txt", "1")).IsOK());
        Assert.IsTrue(trash.Put(Write("notiz.txt", "2")).IsOK());
        Assert.AreEqual("2", File.ReadAllText(Path.Combine(trash.Directory, "notiz (2).txt")));
    }

    [TestMethod]
    public void Put_FileNamedLikeIndex_DoesNotReplaceIndex()
    {
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("index.txt", "meins")).IsOK());
        Assert.AreEqual("meins", File.ReadAllText(Path.Combine(trash.Directory, "index (2).txt")));
        Assert.AreEqual("index (2).txt", trash.List().Value!.Single().Name);
    }

    [TestMethod]
    public void Put_OutsideHome_NotCovered()
    {
        var trash = Open();
        Assert.IsFalse(trash.Covers(Path.Combine(root, "b.txt")));
        Assert.IsFalse(trash.Covers(home + "x" + Path.DirectorySeparatorChar + "b.txt"), "Ein Nachbarordner mit gleichem Anfang zaehlt nicht.");
        Assert.IsTrue(trash.Covers(Path.Combine(home, "sub", "b.txt")));
    }

    [TestMethod]
    public void Put_FileInsideTrash_NotCovered()
    {
        var trash = Open();
        Assert.IsFalse(trash.Covers(Path.Combine(trash.Directory, "a.txt")));
        Assert.IsFalse(trash.Covers(trash.Directory));
    }

    [TestMethod]
    public void Put_At400Entries_FailsWithFullMessage()
    {
        var trash = Open();
        Directory.CreateDirectory(trash.Directory);
        var lines = new System.Text.StringBuilder();
        for (int index = 0; index < Trash.MaximumEntries; index++) lines.Append(System.Globalization.CultureInfo.InvariantCulture, $"f{index}|{home}/f{index}|2026-12-09T10:15:30Z\n");
        File.WriteAllText(Index, lines.ToString());
        string path = Write("a.txt");
        var result = trash.Put(path);
        Assert.IsFalse(result.IsOK());
        Assert.AreEqual("Papierkorb voll, bitte leeren.", result.Message);
        Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public void Restore_MovesBack_RemovesIndexLine()
    {
        string path = Write("a.txt", "inhalt");
        var trash = Open();
        Assert.IsTrue(trash.Put(path).IsOK());
        Assert.IsTrue(trash.Restore("a.txt").IsOK());
        Assert.AreEqual("inhalt", File.ReadAllText(path));
        Assert.AreEqual("", File.ReadAllText(Index));
    }

    [TestMethod]
    public void Restore_OriginalPlaceTaken_Rejected_FileStaysInTrash()
    {
        string path = Write("a.txt", "alt");
        var trash = Open();
        Assert.IsTrue(trash.Put(path).IsOK());
        Write("a.txt", "neu");
        Assert.IsFalse(trash.Restore("a.txt").IsOK());
        Assert.AreEqual("neu", File.ReadAllText(path));
        Assert.AreEqual("alt", File.ReadAllText(Path.Combine(trash.Directory, "a.txt")));
        Assert.AreEqual(1, trash.List().Value!.Length);
    }

    [TestMethod]
    public void Restore_OriginalFolderGone_Rejected()
    {
        Directory.CreateDirectory(Path.Combine(home, "sub"));
        string path = Write(Path.Combine("sub", "a.txt"));
        var trash = Open();
        Assert.IsTrue(trash.Put(path).IsOK());
        Directory.Delete(Path.Combine(home, "sub"));
        Assert.IsFalse(trash.Restore("a.txt").IsOK());
        Assert.IsTrue(File.Exists(Path.Combine(trash.Directory, "a.txt")));
        Assert.AreEqual(1, trash.List().Value!.Length);
    }

    [TestMethod]
    public void List_SkipsEntriesWithMissingFile()
    {
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("a.txt")).IsOK());
        Assert.IsTrue(trash.Put(Write("b.txt")).IsOK());
        File.Delete(Path.Combine(trash.Directory, "a.txt"));
        Assert.AreEqual("b.txt", trash.List().Value!.Single().Name);
    }

    [TestMethod]
    public void List_WithoutFolder_IsEmpty_CreatesNothing()
    {
        var trash = Open();
        Assert.AreEqual(0, trash.List().Value!.Length);
        Assert.IsFalse(Directory.Exists(trash.Directory));
    }

    [TestMethod]
    public void Empty_DeletesAll_ReturnsCount()
    {
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("a.txt")).IsOK());
        Assert.IsTrue(trash.Put(Write("b.txt")).IsOK());
        var emptied = trash.Empty();
        Assert.IsTrue(emptied.IsOK());
        Assert.AreEqual(2, emptied.Value);
        CollectionAssert.AreEqual(new[] { Trash.IndexName }, Array.ConvertAll(Directory.GetFiles(trash.Directory), Path.GetFileName));
        Assert.AreEqual("", File.ReadAllText(Index));
    }

    [TestMethod]
    public void Delete_RemovesFileAndLine()
    {
        var trash = Open();
        Assert.IsTrue(trash.Put(Write("a.txt")).IsOK());
        Assert.IsTrue(trash.Delete("a.txt").IsOK());
        Assert.IsFalse(File.Exists(Path.Combine(trash.Directory, "a.txt")));
        Assert.AreEqual("", File.ReadAllText(Index));
        Assert.IsFalse(trash.Delete("a.txt").IsOK(), "Ein zweites Loeschen findet keinen Eintrag mehr.");
    }

    [TestMethod]
    public void ParseLine_Defective_ReturnsNull()
    {
        Assert.IsNull(Trash.ParseLine(""));
        Assert.IsNull(Trash.ParseLine("a.txt|/home/a.txt"));
        Assert.IsNull(Trash.ParseLine("a.txt|/home/a.txt|gestern"));
        Assert.IsNull(Trash.ParseLine("a.txt|/home/a.txt|2026-12-09T10:15:30Z|x"));
        Assert.IsNull(Trash.ParseLine("../a.txt|/home/a.txt|2026-12-09T10:15:30Z"));
        Assert.IsNull(Trash.ParseLine("|/home/a.txt|2026-12-09T10:15:30Z"));
        var entry = Trash.ParseLine("a.txt|/home/a.txt|2026-12-09T10:15:30Z");
        Assert.AreEqual(new TrashEntry("a.txt", "/home/a.txt", Now), entry);
        Assert.AreEqual(DateTimeKind.Utc, entry!.Value.DeletedUtc.Kind);
    }

    [TestMethod]
    public void Put_KeepsOwnerRights()
    {
        var access = new FileAccessControl(root);
        access.Initialize();
        access.Assign(root, "1");
        access.Grant(root, "*", FilePermission.Read | FilePermission.Write);
        access.Persist = ResultErr.CreateSuccess;
        var alice = new FileService(root, access: access, session: new UserSession("2", "alice", false, home));
        Directory.Delete(home);
        Assert.IsTrue(alice.CreateDirectory(home).IsOK());
        Assert.IsTrue(alice.WriteText(Path.Combine(home, "a.txt"), "x").IsOK());
        var trash = Open(alice);
        Assert.IsTrue(trash.Put(Path.Combine(home, "a.txt")).IsOK());
        string moved = Path.Combine(trash.Directory, "a.txt");
        Assert.IsTrue(access.IsOwner(moved, "2"));
        Assert.IsTrue(access.IsOwner(Index, "2"));
        var bob = new FileService(root, access: access, session: new UserSession("3", "bob", false, root));
        Assert.IsFalse(Open(bob).Restore("a.txt").IsOK(), "Ein anderes Konto darf nicht fremd wiederherstellen.");
        Assert.IsTrue(trash.Restore("a.txt").IsOK());
        Assert.IsTrue(access.IsOwner(Path.Combine(home, "a.txt"), "2"));
    }
}
