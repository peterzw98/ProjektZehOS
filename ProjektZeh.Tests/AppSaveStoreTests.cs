using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Runtime.Wasm;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

/// <summary>Etappe 13.4 (Spec 2026-11-17-app-storage-13-4.md): App-Speicher /save einer Paket-App.</summary>
[TestClass]
public sealed class AppSaveStoreTests
{
    private string root = "";
    private bool blocked;

    [TestInitialize]
    public void Create() => root = Directory.CreateTempSubdirectory("zehos-save-").FullName;

    [TestCleanup]
    public void Delete()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private AppSaveStore Store(AppSaveLimits? limits = null, long available = long.MaxValue) =>
        new(root, () => blocked, diskSpace: _ => ResultObjectFactory.CreateSuccess((long.MaxValue, available)), limits: limits);

    [TestMethod]
    public void FstatReportsUnknownTimeForOpenHandlesAndBadFileOtherwise()
    {
        var store = new AppSaveStore(root, () => blocked, diskSpace: _ => ResultObjectFactory.CreateSuccess((long.MaxValue, long.MaxValue)));
        Assert.AreEqual(AppSaveErrno.BadFile, store.Fstat(99, out _), "unbekanntes Handle");
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "zeit.dat", out int handle));
        Assert.AreEqual(AppSaveErrno.Success, store.Fstat(handle, out ulong modified));
        Assert.AreEqual(0UL, modified, "Cosmos liefert keine Zeit: 0 = unbekannt");
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        Assert.AreEqual(AppSaveErrno.BadFile, store.Fstat(handle, out _), "geschlossenes Handle");
    }

    // Audit Speicher: Grow und das Laden einer vorhandenen Datei pruefen den Puffer vor jeder Zustandsaenderung.
    [TestMethod]
    public void MissingBufferReportsNoSpaceAndKeepsStateAndFile()
    {
        int allowed = int.MaxValue;
        var store = new AppSaveStore(root, () => blocked, diskSpace: _ => ResultObjectFactory.CreateSuccess((long.MaxValue, long.MaxValue)),
            allocate: length => allowed-- > 0 ? new byte[length] : null);
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "welt.dat", out int handle));
        Assert.AreEqual(AppSaveErrno.Success, Write(store, handle, "alt"));
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        long buffered = store.BufferedBytes;

        allowed = 1; // Laden der vorhandenen Datei bekommt noch einen Puffer, das Wachsen nicht mehr.
        Assert.AreEqual(AppSaveErrno.Success, store.Open("welt.dat", create: false, exclusive: false, truncate: false, directory: false, write: true, out handle));
        buffered = store.BufferedBytes;
        Assert.AreEqual(AppSaveErrno.NoSpace, Write(store, handle, "neu und laenger"), "Grow ohne Puffer");
        Assert.AreEqual(buffered, store.BufferedBytes, "Zaehler unveraendert");
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        Assert.AreEqual("alt", File.ReadAllText(Path.Combine(root, "welt.dat")), "Alte Fassung bleibt, nichts Halbes geschrieben.");

        allowed = 0;
        Assert.AreNotEqual(AppSaveErrno.Success, store.Open("welt.dat", create: false, exclusive: false, truncate: false, directory: false, write: true, out _),
            "Laden der vorhandenen Datei ohne Puffer ist ein Fehler, kein leerer Erfolg.");
    }

    [TestMethod]
    public void GrowFallsBackToExactSizeWhenDoublingHasNoBuffer()
    {
        int limit = int.MaxValue;
        var store = new AppSaveStore(root, () => blocked, diskSpace: _ => ResultObjectFactory.CreateSuccess((long.MaxValue, long.MaxValue)),
            allocate: length => length <= limit ? new byte[length] : null);
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "welt.dat", out int handle));
        Assert.AreEqual(AppSaveErrno.Success, Write(store, handle, new string('a', 1000)));
        long buffered = store.BufferedBytes;

        limit = 1500; // Verdopplung auf 2000 scheitert, die exakte Groesse 1200 nicht
        Assert.AreEqual(AppSaveErrno.Success, Write(store, handle, new string('b', 200), offset: 1000), "Rueckfall auf exakte Groesse");
        Assert.AreEqual(buffered + 200, store.BufferedBytes, "Puffer genau so gross wie die Datei");

        limit = 0; // weder Verdopplung noch exakte Groesse: ENOSPC, Zaehler und Laenge bleiben
        buffered = store.BufferedBytes;
        Assert.AreEqual(AppSaveErrno.NoSpace, Write(store, handle, "c", offset: 1200));
        Assert.AreEqual(buffered, store.BufferedBytes, "Zaehler unveraendert");
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        Assert.AreEqual(new string('a', 1000) + new string('b', 200), Disk("welt.dat"), "Laenge unveraendert, kein Byte von c");
    }

    [TestMethod]
    public void WriteMitOffsetNahLongMaxLiefertFileTooLargeStattUeberlauf()
    {
        // Review #862 P14: offset + Länge lief über, AsSpan((int)offset) warf.
        AppSaveStore store = Store();
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "gross.dat", out int handle));
        Assert.AreEqual(AppSaveErrno.FileTooLarge, store.Write(handle, long.MaxValue - 8, new byte[16], out int written));
        Assert.AreEqual(0, written);
    }

    private static int Create(AppSaveStore store, string path, out int handle) =>
        store.Open(path, create: true, exclusive: false, truncate: true, directory: false, write: true, out handle);

    private static int Write(AppSaveStore store, int handle, string text, long offset = 0) =>
        store.Write(handle, offset, Encoding.UTF8.GetBytes(text), out _);

    private string Disk(string relative) => File.ReadAllText(Path.Combine(root, relative));

    [TestMethod]
    public void WrittenFileAppearsOnlyAfterSyncOrCloseAndSurvivesANewStore()
    {
        var store = Store();
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "welt.cw", out int handle));
        Assert.AreEqual("", Disk("welt.cw"), "O_CREAT legt die Datei sofort an");
        Assert.AreEqual(AppSaveErrno.Success, Write(store, handle, "Hallo Welt"));
        Assert.AreEqual("", Disk("welt.cw"), "vor Sync bleibt die alte Fassung");
        Assert.AreEqual(AppSaveErrno.Success, store.Sync(handle));
        Assert.AreEqual("Hallo Welt", Disk("welt.cw"));
        Assert.AreEqual(AppSaveErrno.Success, Write(store, handle, "!", 10));
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        Assert.AreEqual(0, store.BufferedBytes);

        // Neuer Lauf (Neustart der App): die Datei ist da und lesbar.
        var again = Store();
        Assert.AreEqual(AppSaveErrno.Success, again.Open("welt.cw", false, false, false, false, false, out int reading));
        var buffer = new byte[64];
        Assert.AreEqual(AppSaveErrno.Success, again.Read(reading, 0, buffer, out int read));
        Assert.AreEqual("Hallo Welt!", Encoding.UTF8.GetString(buffer, 0, read));
        Assert.AreEqual(11, again.Size(reading));
        Assert.AreEqual(AppSaveErrno.BadFile, again.Write(reading, 0, [1], out _), "nur lesend geoeffnet");
    }

    [TestMethod]
    public void TemporaryFileAndRenameReplaceAtomically()
    {
        var store = Store();
        Create(store, "welt.cw", out int first);
        Write(store, first, "alt");
        store.Close(first);
        Create(store, "welt.cw.tmp", out int temporary);
        Write(store, temporary, "neu");
        store.Close(temporary);
        Assert.AreEqual(AppSaveErrno.Success, store.Rename("welt.cw.tmp", "welt.cw"));
        Assert.AreEqual("neu", Disk("welt.cw"));
        Assert.IsFalse(File.Exists(Path.Combine(root, "welt.cw.tmp")));
        Assert.IsFalse(Directory.EnumerateFiles(root).Any(path => Path.GetFileName(path).StartsWith(".zehos-", StringComparison.Ordinal)), "keine Reste");
    }

    [TestMethod]
    public void PathsStayInsideSaveAndSystemNamesAreHidden()
    {
        var store = Store();
        foreach (string path in new[] { "../x", "a/../b", "/abs", "", ".zehos-x", "a//b", "a:b", "a\\b", "x." })
            Assert.AreEqual(AppSaveErrno.Access, store.Open(path, true, false, false, false, true, out _), path);
        Assert.AreEqual(AppSaveErrno.Access, store.Rename("../x", "y"));
        Assert.AreEqual(AppSaveErrno.Access, store.CreateDirectory("a/.."));

        File.WriteAllText(Path.Combine(root, ".zehos-intern.tmp"), "x");
        Assert.AreEqual(AppSaveErrno.Success, store.CreateDirectory("maps"));
        Create(store, "maps/a.cw", out int handle);
        store.Close(handle);
        Assert.AreEqual(AppSaveErrno.Success, store.Open("maps", false, false, false, true, false, out int directory));
        Assert.AreEqual(AppSaveErrno.Success, store.List(directory, out var entries));
        CollectionAssert.AreEqual(new[] { "a.cw" }, entries.Select(entry => entry.Name).ToArray());

        // opendir("/save") der WASI-libc oeffnet "."; die Wurzel ist lesbar, aber nicht veraenderbar.
        Assert.AreEqual(AppSaveErrno.Success, store.Open(".", false, false, false, true, false, out int rootDirectory));
        Assert.AreEqual(AppSaveErrno.Success, store.List(rootDirectory, out entries));
        CollectionAssert.AreEqual(new[] { "maps" }, entries.Select(entry => entry.Name).ToArray(), ".zehos- bleibt verborgen");
        Assert.AreEqual(AppSaveErrno.IsDirectory, store.Open(".", true, false, true, false, true, out _));
        Assert.AreEqual(AppSaveErrno.Access, store.RemoveDirectory("."));
        Assert.AreEqual(AppSaveErrno.Access, store.Rename(".", "x"));
        Assert.AreEqual(AppSaveErrno.IsDirectory, store.Unlink("."));
        Assert.AreEqual(AppSaveErrno.Success, store.Stat(".", out _, out bool isDirectory));
        Assert.IsTrue(isDirectory);
    }

    [TestMethod]
    public void OpenFlagsBehaveLikeWasi()
    {
        var store = Store();
        Assert.AreEqual(AppSaveErrno.NotFound, store.Open("fehlt", false, false, false, false, false, out _));
        Create(store, "da", out int handle);
        store.Close(handle);
        Assert.AreEqual(AppSaveErrno.Exists, store.Open("da", true, true, false, false, true, out _), "O_EXCL");
        Assert.AreEqual(AppSaveErrno.NotDirectory, store.Open("da", false, false, false, true, false, out _));
        store.CreateDirectory("ordner");
        Assert.AreEqual(AppSaveErrno.IsDirectory, store.Open("ordner", true, false, false, false, true, out _));
        Assert.AreEqual(AppSaveErrno.Exists, store.CreateDirectory("ordner"));
        Assert.AreEqual(AppSaveErrno.NotFound, store.CreateDirectory("nicht/da"));
        Assert.AreEqual(AppSaveErrno.Invalid, store.Open("ordner", true, false, false, true, false, out _));
    }

    [TestMethod]
    public void RemoveAndUnlinkCheckTheEntryType()
    {
        var store = Store();
        store.CreateDirectory("ordner");
        Create(store, "ordner/datei", out int handle);
        store.Close(handle);
        Assert.AreEqual(AppSaveErrno.NotEmpty, store.RemoveDirectory("ordner"));
        Assert.AreEqual(AppSaveErrno.IsDirectory, store.Unlink("ordner"));
        Assert.AreEqual(AppSaveErrno.NotDirectory, store.RemoveDirectory("ordner/datei"));
        Assert.AreEqual(AppSaveErrno.Success, store.Unlink("ordner/datei"));
        Assert.AreEqual(AppSaveErrno.Success, store.RemoveDirectory("ordner"));
        Assert.AreEqual(AppSaveErrno.NotFound, store.Unlink("ordner/datei"));
        Assert.AreEqual(AppSaveErrno.NotFound, store.Stat("x", out _, out _));
    }

    [TestMethod]
    public void LimitsAreCheckedBeforeAllocationAndWriting()
    {
        var limits = new AppSaveLimits(TotalBytes: 100, Entries: 3, FileBytes: 64, BufferBytes: 96, WritableFiles: 2);
        var store = Store(limits);
        Create(store, "a", out int a);
        Assert.AreEqual(AppSaveErrno.FileTooLarge, store.Write(a, 0, new byte[65], out _), "Datei ueber 64 Byte");
        Assert.AreEqual(AppSaveErrno.FileTooLarge, store.SetSize(a, 65));
        Assert.AreEqual(AppSaveErrno.Success, store.Write(a, 0, new byte[64], out _));
        Create(store, "b", out int b);
        Assert.AreEqual(AppSaveErrno.NoSpace, store.Write(b, 0, new byte[64], out _), "Pufferbudget 96 Byte");
        Assert.IsTrue(store.BufferedBytes <= 96);
        Assert.AreEqual(AppSaveErrno.TooManyFiles, Create(store, "c", out _), "hoechstens zwei beschreibbare");
        Assert.AreEqual(AppSaveErrno.Success, store.Close(a));
        Assert.AreEqual(AppSaveErrno.Success, store.Write(b, 0, new byte[40], out _));
        Assert.AreEqual(AppSaveErrno.NoSpace, store.Close(b), "Quote 100 Byte: 64 + 40");
        Assert.AreEqual(0, store.BufferedBytes, "Close gibt den Puffer auch bei Fehler frei");
        Assert.AreEqual(0, new FileInfo(Path.Combine(root, "b")).Length, "alte Fassung bleibt");
        Create(store, "c", out int c);
        store.Close(c);
        Assert.AreEqual(AppSaveErrno.NoSpace, Create(store, "d", out _), "hoechstens drei Eintraege");
        Assert.AreEqual(AppSaveErrno.NoSpace, store.CreateDirectory("e"));
    }

    [TestMethod]
    public void FullDiskReportsNoSpaceAndKeepsTheOldFile()
    {
        var store = Store(available: 64 * 1024 + 10);
        Create(store, "welt", out int handle);
        Write(store, handle, "kurz");
        Assert.AreEqual(AppSaveErrno.Success, store.Sync(handle));
        Assert.AreEqual(AppSaveErrno.Success, store.Write(handle, 0, new byte[100], out _), "der Puffer im Kernel waechst noch");
        Assert.AreEqual(AppSaveErrno.NoSpace, store.Sync(handle), "erst das Schreiben scheitert am vollen Datentraeger");
        Assert.AreEqual("kurz", Disk("welt"));
    }

    [TestMethod]
    public void BlockedWritesReportBusyButReadsWork()
    {
        var store = Store();
        Create(store, "welt", out int handle);
        Write(store, handle, "x");
        blocked = true;
        Assert.AreEqual(AppSaveErrno.Busy, store.Sync(handle));
        Assert.AreEqual(AppSaveErrno.Busy, store.Write(handle, 0, [1], out _));
        Assert.AreEqual(AppSaveErrno.Busy, Create(store, "neu", out _));
        Assert.AreEqual(AppSaveErrno.Busy, store.Rename("welt", "x"));
        Assert.AreEqual(AppSaveErrno.Busy, store.Unlink("welt"));
        Assert.AreEqual(AppSaveErrno.Busy, store.CreateDirectory("d"));
        Assert.AreEqual(AppSaveErrno.Success, store.Open("welt", false, false, false, false, false, out _), "Lesen bleibt erlaubt");
        blocked = false;
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        Assert.AreEqual("x", Disk("welt"));
    }

    [TestMethod]
    public void MissingDriveReportsNotFound()
    {
        var store = Store();
        Create(store, "welt", out int handle);
        Write(store, handle, "x");
        Directory.Delete(root, true);
        Assert.AreEqual(AppSaveErrno.NotFound, store.Close(handle));
        Assert.AreEqual(AppSaveErrno.NotFound, Create(store, "neu", out _));
        Assert.AreEqual(AppSaveErrno.NotFound, store.CreateDirectory("d"));
    }

    [TestMethod]
    public void DirectoryEntriesUseTheWasiLayoutAndResumeAtTheCookie()
    {
        (string, bool)[] entries = [("a.cw", false), ("maps", true)];
        var buffer = new byte[256];
        int used = WasiDirectoryEntries.Write(entries, 0, buffer);
        Assert.AreEqual(24 + 4 + 24 + 4, used);
        Assert.AreEqual(1UL, BitConverter.ToUInt64(buffer, 0), "d_next des ersten Eintrags");
        Assert.AreEqual(4U, BitConverter.ToUInt32(buffer, 16), "d_namlen");
        Assert.AreEqual(4, buffer[20], "regulaere Datei");
        Assert.AreEqual("a.cw", Encoding.UTF8.GetString(buffer, 24, 4));
        Assert.AreEqual(2UL, BitConverter.ToUInt64(buffer, 28));
        Assert.AreEqual(3, buffer[28 + 20], "Ordner");

        Assert.AreEqual(28, WasiDirectoryEntries.Write(entries, 1, buffer), "Fortsetzung ab Cookie 1");
        Assert.AreEqual("maps", Encoding.UTF8.GetString(buffer, 24, 4));
        Assert.AreEqual(0, WasiDirectoryEntries.Write(entries, 2, buffer), "Ende");
        Assert.AreEqual(30, WasiDirectoryEntries.Write(entries, 0, buffer.AsSpan(0, 30)), "abgeschnitten, Puffer voll");
    }

    [TestMethod]
    public void TruncateKeepsTheOldVersionUntilTheNewOneIsWritten()
    {
        var store = Store();
        Create(store, "welt.cw", out int first);
        Write(store, first, "alte Welt");
        store.Close(first);

        // fopen("w") = O_CREAT|O_TRUNC: bis Close bleibt die alte Fassung, ein gescheitertes Speichern zerstoert nichts.
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "welt.cw", out int second));
        Assert.AreEqual("alte Welt", Disk("welt.cw"));
        Write(store, second, "neu");
        blocked = true;
        Assert.AreEqual(AppSaveErrno.Busy, store.Close(second));
        Assert.AreEqual("alte Welt", Disk("welt.cw"), "gescheitertes Speichern laesst die alte Fassung");
        blocked = false;

        Create(store, "welt.cw", out int third);
        Assert.AreEqual(AppSaveErrno.Success, store.Close(third), "leeres Speichern ist ein gewolltes Leeren");
        Assert.AreEqual("", Disk("welt.cw"));
    }

    [TestMethod]
    public void RenameOntoItselfKeepsTheFile()
    {
        var store = Store();
        Create(store, "welt.cw", out int handle);
        Write(store, handle, "Welt");
        store.Close(handle);
        Assert.AreEqual(AppSaveErrno.Success, store.Rename("welt.cw", "welt.cw"));
        Assert.AreEqual("Welt", Disk("welt.cw"));
        Assert.AreEqual(AppSaveErrno.Success, store.Rename("welt.cw", "WELT.CW"), "nur andere Schreibweise");
        Assert.IsTrue(File.Exists(Path.Combine(root, "welt.cw")) || File.Exists(Path.Combine(root, "WELT.CW")));
        Assert.AreEqual("Welt", File.ReadAllText(Directory.GetFiles(root).Single()));
        Assert.AreEqual(AppSaveErrno.NotFound, store.Rename("fehlt", "fehlt"));
    }

    [TestMethod]
    public void CaseSensitiveProfileRenamesByCase()
    {
        if (!OperatingSystem.IsLinux()) Assert.Inconclusive("Braucht ein Dateisystem mit Gross-/Kleinschreibung (ext2-Profil).");
        var store = new AppSaveStore(root, () => false, comparison: StringComparison.Ordinal);
        Create(store, "Welt", out int handle);
        Write(store, handle, "x");
        store.Close(handle);
        Assert.AreEqual(AppSaveErrno.Success, store.Rename("Welt", "welt"));
        Assert.IsTrue(File.Exists(Path.Combine(root, "welt")) && !File.Exists(Path.Combine(root, "Welt")));
        store.CreateDirectory("a");
        store.CreateDirectory("A");
        Assert.AreEqual(AppSaveErrno.Success, store.Rename("a", "A/x"), "a ist kein Elter von A/x");
    }

    [TestMethod]
    public void DirectoryCannotMoveIntoItself()
    {
        var store = Store();
        store.CreateDirectory("a");
        Assert.AreEqual(AppSaveErrno.Invalid, store.Rename("a", "a/b"));
        Assert.IsTrue(Directory.Exists(Path.Combine(root, "a")));
    }

    [TestMethod]
    public void CreateWithoutWriteRightGivesAReadOnlyDescriptor()
    {
        var store = Store();
        Assert.AreEqual(AppSaveErrno.Success, store.Open("neu", true, false, false, false, false, out int handle));
        Assert.IsTrue(File.Exists(Path.Combine(root, "neu")), "O_CREAT legt die Datei trotzdem an");
        Assert.AreEqual(AppSaveErrno.BadFile, store.Write(handle, 0, [1], out _));
        Assert.AreEqual(AppSaveErrno.BadFile, store.SetSize(handle, 4));
    }

    [TestMethod]
    public void DirectoriesCountAgainstTheByteQuota()
    {
        // Je Ordner 32 KiB (ein FAT-Cluster): bei 100 KiB Quote passen drei Ordner, der vierte nicht.
        var store = Store(new AppSaveLimits(TotalBytes: 100 * 1024));
        for (int index = 0; index < 3; index++) Assert.AreEqual(AppSaveErrno.Success, store.CreateDirectory("d" + index));
        Assert.AreEqual(AppSaveErrno.NoSpace, store.CreateDirectory("d3"));
    }

    [TestMethod]
    public void DiskOperationsRunThroughTheGate()
    {
        int calls = 0;
        bool busy = false;
        var store = new AppSaveStore(root, () => false, disk: operation => { calls++; return busy ? AppSaveErrno.Busy : operation(); });
        Assert.AreEqual(AppSaveErrno.Success, Create(store, "a", out int handle));
        Write(store, handle, "x");
        busy = true;
        Assert.AreEqual(AppSaveErrno.Busy, store.Sync(handle), "Aushaengen laeuft: kein Plattenzugriff");
        Assert.AreEqual(AppSaveErrno.Busy, store.CreateDirectory("d"));
        Assert.AreEqual(AppSaveErrno.Busy, store.Unlink("a"));
        busy = false;
        Assert.AreEqual(AppSaveErrno.Success, store.Close(handle));
        Assert.AreEqual("x", Disk("a"));
        Assert.IsTrue(calls >= 5);
    }

    [TestMethod]
    public void AppStorageGateBlocksNewWritersAndReleases()
    {
        try
        {
            Assert.AreEqual(1, ProjektZeh.Storage.AppStorageGate.Run(() => 1, 10));
            ProjektZeh.Storage.AppStorageGate.Block();
            Assert.IsTrue(ProjektZeh.Storage.AppStorageGate.IsBlocked);
            Assert.AreEqual(10, ProjektZeh.Storage.AppStorageGate.Run(() => 1, 10));
        }
        finally { ProjektZeh.Storage.AppStorageGate.Release(); }
        Assert.IsFalse(ProjektZeh.Storage.AppStorageGate.IsBlocked);
    }

    [TestMethod]
    public void SaveRootIsCreatedLevelByLevelUnderAStrictGuard()
    {
        // Wie CosmosPathGuard: beim Anlegen darf nur das Blatt fehlen. PathGuard prueft Kernelpfade ("/data/..."); der Test
        // uebersetzt Hostpfade unter root dorthin und zurueck, damit er auf Linux- und Windows-Hosts gleich laeuft.
        string Kernel(string host)
        {
            string relative = Path.GetRelativePath(root, host).Replace(Path.DirectorySeparatorChar, '/');
            return relative == "." ? "/data" : "/data/" + relative;
        }
        string Host(string kernel) => kernel == "/data" ? root : Path.Combine(root, kernel["/data/".Length..].Replace('/', Path.DirectorySeparatorChar));
        string mount = root;
        Func<string, bool, ResultErr> guard = (path, creating) => ProjektZeh.Security.PathGuard.Check("/data", Kernel(path), ["/data"],
            (parent, name) =>
            {
                string host = Path.Combine(Host(parent), name);
                return Directory.Exists(host) ? ProjektZeh.Security.PathNodeKind.Directory
                    : File.Exists(host) ? ProjektZeh.Security.PathNodeKind.File : ProjektZeh.Security.PathNodeKind.Missing;
            }, creating);
        var files = new ProjektZeh.Storage.FileService(root, pathGuard: guard);
        string target = mount + "/.zehos-apps/classicube/" + new string('a', 32);

        Assert.IsFalse(files.CreateDirectory(target).IsOK(), "Gegenprobe: in einem Schritt lehnt der Waechter ab (cc-lead-Befund)");
        var created = ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount, target);
        Assert.IsTrue(created.IsOK(), created.Message);
        Assert.IsTrue(Directory.Exists(target));
        Assert.IsTrue(ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount, target).IsOK(), "vorhandener Ordner ist kein Fehler");
        Assert.IsFalse(ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount, "/anderswo/x").IsOK());
        Assert.IsFalse(ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount, mount).IsOK(), "die Wurzel selbst ist kein App-Speicher");

        // Eine Ebene, die als Datei existiert, scheitert sauber statt etwas anzulegen.
        string blocked = mount + "/.zehos-apps/datei";
        File.WriteAllText(blocked, "x");
        Assert.IsFalse(ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount, blocked + "/konto").IsOK());
        Assert.IsFalse(ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount + "/", mount + "/.zehos-apps/datei").IsOK(), "Blatt als Datei");
        Assert.IsTrue(ProjektZeh.Storage.AppSave.AppSaveEnvironment.CreateRoot(files, mount + "/", mount + "/.zehos-apps/zweite").IsOK(), "Wurzel mit abschliessendem /");
    }

    [TestMethod]
    public void RenameStaysInsideAndRefusesDirectoryClashes()
    {
        var store = Store();
        store.CreateDirectory("a");
        store.CreateDirectory("b");
        Create(store, "f", out int handle);
        store.Close(handle);
        Assert.AreEqual(AppSaveErrno.IsDirectory, store.Rename("f", "a"));
        Assert.AreEqual(AppSaveErrno.Exists, store.Rename("a", "b"));
        Assert.AreEqual(AppSaveErrno.Success, store.Rename("a", "c"));
        Assert.AreEqual(AppSaveErrno.NotFound, store.Rename("fehlt", "x"));
        Assert.AreEqual(AppSaveErrno.NotFound, store.Rename("f", "nicht/da"));
    }
}
