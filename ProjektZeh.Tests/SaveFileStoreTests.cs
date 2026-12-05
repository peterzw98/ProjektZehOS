using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

/// <summary>N5-B: /save eines nativen Laufs (SaveFileStore, SaveMountStore) auf dem App-Speicher von Wasm.</summary>
[TestClass]
public sealed class SaveFileStoreTests
{
    private string root = "";

    [TestInitialize]
    public void Create() => root = Directory.CreateTempSubdirectory("zehos-nsave-").FullName;

    [TestCleanup]
    public void Delete()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private SaveFileStore Save(AppSaveLimits? limits = null) =>
        new(new AppSaveStore(root, () => false, diskSpace: _ => ResultObjectFactory.CreateSuccess((long.MaxValue, long.MaxValue)), limits: limits));

    private static void Put(ILinuxFileStore store, string path, string text)
    {
        Assert.AreEqual(0, store.CreateFile(path, 0x1A4, out var file));
        Assert.AreEqual(text.Length, file!.WriteAt(0, Encoding.UTF8.GetBytes(text)));
        Assert.AreEqual(0, file.Close());
    }

    private static string Get(ILinuxFileStore store, string path)
    {
        Assert.AreEqual(0, store.OpenFile(path, false, out var file), path);
        var buffer = new byte[(int)file!.Length()];
        Assert.AreEqual(buffer.Length, file.ReadAt(0, buffer));
        file.Close();
        return Encoding.UTF8.GetString(buffer);
    }

    [TestMethod]
    public void SyncWritesBufferedSaveBeforeClose()
    {
        // Review #862 P2-7: fsync muss den Schreibpuffer von /save auf die Platte bringen, nicht erst close.
        var save = Save();
        Assert.AreEqual(0, save.CreateFile("welt.dat", 0x1A4, out var file));
        Assert.AreEqual(6, file!.WriteAt(0, Encoding.UTF8.GetBytes("sechss")));
        Assert.AreEqual(0, file.SetLength(3));
        Assert.AreEqual(0, file.Sync());
        Assert.AreEqual("sec", File.ReadAllText(Path.Combine(root, "welt.dat")));
        Assert.AreEqual(0, file.Close());
        Assert.AreEqual(-LinuxErrno.EBADF, file.Sync());
    }

    [TestMethod]
    public void WriteReplaceAndReadRoundtrip()
    {
        var save = Save();
        Put(save, "welt.dat", "alt");
        Put(save, "welt.tmp", "neu");
        Assert.AreEqual(0, save.Rename("welt.tmp", "welt.dat"), "Ersetzen");
        Assert.AreEqual("neu", Get(save, "welt.dat"));
        Assert.AreEqual(0, save.Lookup("welt.tmp", out var node));
        Assert.AreEqual(LinuxNodeKind.Missing, node.Kind);
        Assert.AreEqual(0, save.List("", out var names));
        CollectionAssert.AreEqual(new[] { "welt.dat" }, names);
    }

    [TestMethod]
    public void ExistingWasmSaveIsReadable()
    {
        File.WriteAllText(Path.Combine(root, "maps.txt"), "vom Wasm");
        Assert.AreEqual("vom Wasm", Get(Save(), "maps.txt"));
    }

    [TestMethod]
    public void QuotasReportErrno()
    {
        var save = Save(new AppSaveLimits(TotalBytes: 1 << 20, Entries: 2, FileBytes: 100, BufferBytes: 1 << 20, WritableFiles: 2));
        Assert.AreEqual(0, save.CreateFile("a", 0x1A4, out var a));
        Assert.AreEqual(-LinuxErrno.EFBIG, a!.WriteAt(0, new byte[101]), "Datei zu gross");
        Assert.AreEqual(0, save.CreateFile("b", 0x1A4, out var b));
        Assert.AreEqual(-LinuxErrno.EMFILE, save.CreateFile("c", 0x1A4, out _), "mehr als 2 zum Schreiben offen");
        a.Close();
        b!.Close();
        Assert.AreEqual(-LinuxErrno.EDQUOT, save.CreateFile("c", 0x1A4, out _), "mehr als 2 Eintraege");
    }

    [TestMethod]
    public void NamesOutsideAndLinksAreRefused()
    {
        var save = Save();
        Assert.AreEqual(0, save.Lookup(".zehos-x", out var node));
        Assert.AreEqual(LinuxNodeKind.Missing, node.Kind);
        Assert.AreEqual(-LinuxErrno.EACCES, save.CreateFile("../x", 0x1A4, out _));
        Assert.AreEqual(-LinuxErrno.EPERM, save.CreateSymlink("l", "/etc"));
    }

    [TestMethod]
    public void MountRoutesAndHidesBelow()
    {
        var below = new MemoryFileStore();
        Assert.AreEqual(0, below.CreateFile("save", 0x1A4, out var shadow));
        shadow!.Close();
        Assert.AreEqual(0, below.CreateDirectory("tmp", 0x1ED));
        var mount = new SaveMountStore(below, Save());
        Put(mount, "save/spiel.dat", "stand");
        Assert.AreEqual("stand", Get(mount, "save/spiel.dat"));
        Assert.AreEqual("stand", File.ReadAllText(Path.Combine(root, "spiel.dat")), "landet im App-Ordner");
        Assert.AreEqual(0, mount.Lookup("save", out var node));
        Assert.AreEqual(LinuxNodeKind.Directory, node.Kind, "verdeckt die gleichnamige Datei darunter");
        Assert.AreEqual(0, mount.List("", out var names));
        CollectionAssert.AreEqual(new[] { "save", "tmp" }, names);
        Assert.AreEqual(-LinuxErrno.EXDEV, mount.Rename("save/spiel.dat", "tmp/x"));
        Assert.AreEqual(-LinuxErrno.EBUSY, mount.Rename("save", "tmp/save"));
        Assert.AreEqual(-LinuxErrno.EBUSY, mount.DeleteDirectory("save"));
        Assert.AreEqual(0, mount.Lookup("savex", out var other), "Namensanfang ist kein Mount");
        Assert.AreEqual(LinuxNodeKind.Missing, other.Kind);
    }

    [TestMethod]
    public void MissingDataRootMeansNoFiles()
    {
        Directory.Delete(root, true);
        var save = Save();
        Assert.AreEqual(0, save.Lookup("", out var node));
        Assert.AreEqual(LinuxNodeKind.Missing, node.Kind);
        Assert.AreEqual(-LinuxErrno.ENOENT, save.CreateFile("x", 0x1A4, out _));
        Directory.CreateDirectory(root);
    }
    // Review #862 Befund 8: Ein offener Deskriptor gehoert zur Datei, nicht zum Namen (POSIX). Kuerzen, Umbenennen, Schliessen
    // darf den alten Namen nicht wiederherstellen; die umbenannte Datei traegt den neuen Inhalt.
    [TestMethod]
    public void OpenFileFollowsRename()
    {
        var save = Save();
        Put(save, "a.sav", "sechs!");
        Assert.AreEqual(0, save.OpenFile("a.sav", true, out var file));
        Assert.AreEqual(0, file!.SetLength(0));
        Assert.AreEqual(3, file.WriteAt(0, Encoding.UTF8.GetBytes("neu")));
        Assert.AreEqual(0, save.Rename("a.sav", "b.sav"));
        Assert.AreEqual(0, file.Close());
        Assert.IsFalse(File.Exists(Path.Combine(root, "a.sav")), "alter Name taucht nicht wieder auf");
        Assert.AreEqual("neu", Get(save, "b.sav"));
    }

    [TestMethod]
    public void OpenFileFollowsDirectoryRename()
    {
        var save = Save();
        Assert.AreEqual(0, save.CreateDirectory("d", 0x1ED));
        Put(save, "d/x", "alt");
        Assert.AreEqual(0, save.OpenFile("d/x", true, out var file));
        Assert.AreEqual(3, file!.WriteAt(0, Encoding.UTF8.GetBytes("neu")));
        Assert.AreEqual(0, save.Rename("d", "e"));
        Assert.AreEqual(0, file.Close());
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "d")), "alter Ordner entsteht nicht neu");
        Assert.AreEqual("neu", Get(save, "e/x"));
    }

    // Nach unlink lebt der Inhalt fuer den Deskriptor bis close weiter, schreibt aber nie mehr an den Namen; eine neue
    // Datei unter demselben Namen bleibt unberuehrt.
    [TestMethod]
    public void UnlinkedOpenFileNeverOverwritesReusedName()
    {
        var save = Save();
        Put(save, "s.sav", "alt");
        Assert.AreEqual(0, save.OpenFile("s.sav", true, out var file));
        Assert.AreEqual(0, save.DeleteFile("s.sav"));
        Assert.AreEqual(4, file!.WriteAt(0, Encoding.UTF8.GetBytes("weg!")));
        Put(save, "s.sav", "fremd");
        var buffer = new byte[4];
        Assert.AreEqual(4, file.ReadAt(0, buffer), "lesbar bis close");
        Assert.AreEqual("weg!", Encoding.UTF8.GetString(buffer));
        Assert.AreEqual(0, file.Close());
        Assert.AreEqual("fremd", Get(save, "s.sav"));
    }

    // Ersetzt rename ein Ziel, ist dessen alte Datei fuer offene Deskriptoren geloescht: close ueberschreibt das neue Ziel nicht.
    [TestMethod]
    public void RenameOverOpenTargetDetachesIt()
    {
        var save = Save();
        Put(save, "ziel.sav", "alt");
        Put(save, "neu.tmp", "neu");
        Assert.AreEqual(0, save.OpenFile("ziel.sav", true, out var file));
        Assert.AreEqual(4, file!.WriteAt(0, Encoding.UTF8.GetBytes("spae")));
        Assert.AreEqual(0, save.Rename("neu.tmp", "ziel.sav"));
        Assert.AreEqual(0, file.Close());
        Assert.AreEqual("neu", Get(save, "ziel.sav"));
        Assert.IsFalse(File.Exists(Path.Combine(root, "neu.tmp")));
    }
}
