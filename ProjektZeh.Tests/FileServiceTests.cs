using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class FileServiceTests
{
    private string directory = null!;
    private FileService files = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        files = new FileService(directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        Directory.Delete(directory, true);
    }

    [TestMethod]
    public void Touch_CreateNew_ExistingFilePreservesContent()
    {
        string path = Path.Combine(directory, "vorhanden.txt");
        File.WriteAllText(path, "bestehend");

        Assert.IsFalse(files.Touch(path, createNew: true).IsOK());
        Assert.AreEqual("bestehend", File.ReadAllText(path));
    }

    // Audit Speicher: Cosmos lieferte fuer grosse Allokationen null; das darf nie als gelesene Datei durchgehen.
    [TestMethod]
    public void ReadBytes_MissingBuffer_ReportsOutOfMemoryInsteadOfData()
    {
        File.WriteAllBytes(Path.Combine(directory, "bild.raw"), [1, 2, 3]);
        var starved = new FileService(directory) { AllocateBuffer = _ => null };

        var read = starved.ReadBytes("bild.raw", 16);

        Assert.IsFalse(read.IsOK());
        StringAssert.Contains(read.Status.Message, "OutOfMemory");
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, files.ReadBytes("bild.raw", 16).Value);
    }

    // Laenge 0 (virtuelle/unbekannte Laenge) liest blockweise; auch dieser Pfad darf ohne Puffer nicht abstuerzen.
    [TestMethod]
    public void ReadUntilEnd_MissingBuffer_ReportsOutOfMemory()
    {
        byte[] content = new byte[10000];
        for (int index = 0; index < content.Length; index++) content[index] = (byte)index;
        int allowed = 2; // zwei Lesebloecke gelingen, der dritte nicht
        using (var stream = new MemoryStream(content))
        {
            var read = FileService.ReadUntilEnd(stream, 64 * 1024, length => allowed-- > 0 ? new byte[length] : null);
            Assert.IsFalse(read.IsOK());
            StringAssert.Contains(read.Status.Message, "OutOfMemory");
        }

        int calls = 0; // Bloecke gelingen, der Ergebnispuffer nicht
        using (var stream = new MemoryStream(content))
        {
            var read = FileService.ReadUntilEnd(stream, 64 * 1024, length => ++calls <= 3 ? new byte[length] : null);
            Assert.IsFalse(read.IsOK());
            StringAssert.Contains(read.Status.Message, "OutOfMemory");
        }

        using (var stream = new MemoryStream(content))
            CollectionAssert.AreEqual(content, FileService.ReadUntilEnd(stream, content.Length).Value, "Inhalt ueber Blockgrenzen");
        using (var stream = new ShortReadStream(content))
            CollectionAssert.AreEqual(content, FileService.ReadUntilEnd(stream, content.Length).Value, "Teil-Reads fuellen die Bloecke");
        using (var stream = new MemoryStream())
            Assert.AreEqual(0, FileService.ReadUntilEnd(stream, 16).Value!.Length, "leerer Strom");
        using (var stream = new MemoryStream(new byte[8192]))
            Assert.AreEqual(8192, FileService.ReadUntilEnd(stream, 8192).Value!.Length, "genau zwei volle Bloecke bis zur Grenze");
        using (var stream = new MemoryStream(new byte[8193]))
            Assert.IsFalse(FileService.ReadUntilEnd(stream, 8192).IsOK(), "ein Byte ueber der Grenze");
    }

    [TestMethod]
    public void BufferAllocation_ReturnsBufferOfRequestedLength()
    {
        Assert.AreEqual(5, BufferAllocation.TryAllocate(5)!.Length);
        Assert.AreEqual(0, BufferAllocation.TryAllocate(0)!.Length);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => BufferAllocation.TryAllocate(-1));
        Assert.AreEqual(5, BufferAllocation.TryAllocate(5, collectFirst: true)!.Length);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => BufferAllocation.TryAllocate(-1, collectFirst: true));
    }

    [TestMethod]
    public void WriteText_NewService_ReadsPreviouslySavedContent()
    {
        var written = files.WriteText("hallo.txt", "Hallo ZehOS! äöü");
        var reopened = new FileService(directory).ReadText("hallo.txt");

        Assert.IsTrue(written.IsOK(), written.ToString());
        Assert.IsTrue(reopened.IsOK(), reopened.ToString());
        Assert.AreEqual("Hallo ZehOS! äöü", reopened.Value, "Gespeicherter Inhalt muss unveraendert lesbar sein.");
    }

    [TestMethod]
    public void WriteText_ExistingFile_ReplacesContentWithoutTrailingBytes()
    {
        files.WriteText("test.txt", "Langer bisheriger Inhalt");

        var result = files.WriteText("test.txt", "kurz");

        Assert.IsTrue(result.IsOK(), result.ToString());
        Assert.AreEqual("kurz", File.ReadAllText(Path.Combine(directory, "test.txt")),
            "Write muss die Datei ersetzen und den Stream schliessen.");
    }

    [TestMethod]
    public void WriteText_CosmosBackupNameExists_ReplacesOnlyTarget()
    {
        File.WriteAllText(Path.Combine(directory, "test.txt"), "vorher");
        File.WriteAllText(Path.Combine(directory, "test.txt.~replace"), "Nachbardatei");
        files = new FileService(directory, MoveLikeCosmos);

        var result = files.WriteText("test.txt", "nachher");

        Assert.IsTrue(result.IsOK(), result.ToString());
        Assert.AreEqual("nachher", files.ReadText("test.txt").Value);
        Assert.AreEqual("Nachbardatei", files.ReadText("test.txt.~replace").Value);
        Assert.AreEqual(2, Directory.GetFileSystemEntries(directory).Length,
            "Ein erfolgreicher Austausch darf keine Hilfsdateien hinterlassen.");
    }

    [DataTestMethod]
    [DataRow(247)]
    [DataRow(255)]
    public void WriteText_LongFatName_ReplacesExistingFile(int nameLength)
    {
        string name = new('a', nameLength);
        File.WriteAllText(Path.Combine(directory, name), "vorher");
        files = new FileService(directory, MoveLikeCosmos);

        var result = files.WriteText(name, "nachher");

        Assert.IsTrue(result.IsOK(), result.ToString());
        Assert.AreEqual("nachher", files.ReadText(name).Value);
        Assert.AreEqual(1, Directory.GetFileSystemEntries(directory).Length);
    }

    [TestMethod]
    public void WriteText_FinalRenameFails_RestoresOriginalAndRemovesTemporaryFiles()
    {
        string target = Path.Combine(directory, "test.txt");
        File.WriteAllText(target, "vorher");
        bool originalMoved = false;
        files = new FileService(directory, (source, destination, overwrite) =>
        {
            if (source.EndsWith(".tmp", StringComparison.Ordinal))
            {
                throw new IOException("Austausch fehlgeschlagen");
            }

            MoveLikeCosmos(source, destination, overwrite);
            if (source == target)
            {
                originalMoved = true;
            }
        });

        var result = files.WriteText("test.txt", "nachher");

        Assert.IsFalse(result.IsOK());
        Assert.IsTrue(originalMoved, "Der Fehler muss nach dem Sichern der Originaldatei auftreten.");
        Assert.AreEqual("vorher", File.ReadAllText(target));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(directory).Length);
    }

    [TestMethod]
    public void WriteText_RestoreFails_KeepsOriginalBackupAndReportsItsPath()
    {
        string target = Path.Combine(directory, "test.txt");
        File.WriteAllText(target, "vorher");
        string? backupPath = null;
        files = new FileService(directory, (source, destination, overwrite) =>
        {
            if (source == target)
            {
                MoveLikeCosmos(source, destination, overwrite);
                backupPath = destination;
                return;
            }

            throw new IOException("Umbenennung fehlgeschlagen");
        });

        var result = files.WriteText("test.txt", "nachher");

        Assert.IsFalse(result.IsOK());
        Assert.IsNotNull(backupPath, "Vor dem Austausch muss die Originaldatei gesichert werden.");
        Assert.AreEqual("vorher", File.ReadAllText(backupPath));
        StringAssert.Contains(result.Message, backupPath,
            "Der Fehler muss den Pfad zur erhaltenen Originaldatei nennen.");
        Assert.AreEqual(1, Directory.GetFileSystemEntries(directory).Length,
            "Nur die Sicherung darf zur manuellen Wiederherstellung bleiben.");
    }

    [TestMethod]
    public void WriteText_ReportsWhatTheTargetHoldsAfterAFailedReplace()
    {
        // Review #862, Befund 4: Aufrufer, die Speicher und Platte gleich halten, brauchen den Zustand des Ziels.
        string target = Path.Combine(directory, "test.txt");
        File.WriteAllText(target, "vorher");
        files.ReplaceDelete = path => throw new IOException("Sicherung nicht loeschbar");
        Assert.IsFalse(files.WriteText("test.txt", "nachher", FileService.MaximumTextLength, out ReplaceState state).IsOK());
        Assert.AreEqual(ReplaceState.Committed, state);
        Assert.AreEqual("nachher", File.ReadAllText(target));

        files = new FileService(directory, (source, destination, overwrite) =>
        {
            if (source.EndsWith(".tmp", StringComparison.Ordinal)) throw new IOException("Austausch fehlgeschlagen");
            MoveLikeCosmos(source, destination, overwrite);
        });
        Assert.IsFalse(files.WriteText("test.txt", "drittens", FileService.MaximumTextLength, out state).IsOK());
        Assert.AreEqual(ReplaceState.Unchanged, state);
        Assert.AreEqual("nachher", File.ReadAllText(target));

        files = new FileService(directory, (source, destination, overwrite) =>
        {
            if (source != target) throw new IOException("Umbenennung fehlgeschlagen");
            MoveLikeCosmos(source, destination, overwrite);
        });
        var result = files.WriteText("test.txt", "viertens", FileService.MaximumTextLength, out state);
        Assert.IsFalse(result.IsOK());
        Assert.AreEqual(ReplaceState.Unclear, state);
        Assert.IsFalse(File.Exists(target));
        StringAssert.Contains(result.Message, ".bak");
    }

    private static void MoveLikeCosmos(string source, string destination, bool overwrite)
    {
        if (overwrite && File.Exists(destination))
        {
            string backupPath = destination + ".~replace";
            if (Path.GetFileName(backupPath).Length > 255 || File.Exists(backupPath))
            {
                throw new IOException("Cosmos-Sicherungsname nicht verfuegbar");
            }
        }

        File.Move(source, destination, overwrite);
    }

    [TestMethod]
    public void ChangeDirectory_ParentAndRelativePaths_ResolveFromShellDirectory()
    {
        Assert.IsTrue(files.CreateDirectory("texte").IsOK(), "Der Unterordner muss angelegt werden.");
        Assert.IsTrue(files.ChangeDirectory("texte").IsOK(), "Cd muss in den Unterordner wechseln.");
        Assert.IsTrue(files.WriteText("brief.txt", "Inhalt").IsOK(), "Relative Pfade muessen schreibbar sein.");
        Assert.IsTrue(files.ChangeDirectory("..").IsOK(), "Cd muss den Elternordner erreichen.");

        Assert.AreEqual(directory, files.CurrentDirectory, "Das Arbeitsverzeichnis muss wieder der Ausgangsordner sein.");
        Assert.AreEqual("Inhalt", files.ReadText(Path.Combine("texte", "brief.txt")).Value,
            "Relative Dateipfade muessen vom Arbeitsverzeichnis ausgehen.");
    }

    [TestMethod]
    public void ChangeDirectory_MissingDirectory_PreservesWorkingDirectory()
    {
        var result = files.ChangeDirectory("fehlt");

        Assert.IsFalse(result.IsOK(), "Ein nicht vorhandenes Ziel muss einen Fehler liefern.");
        Assert.AreEqual(directory, files.CurrentDirectory, "Ein fehlgeschlagener Wechsel darf das Arbeitsverzeichnis nicht veraendern.");
        Assert.IsNotNull(result.ExceptionDetails, "Die tatsaechliche IO-Ursache muss erhalten bleiben.");
    }

    [TestMethod]
    public void ChangeDirectory_File_RejectsTarget()
    {
        files.WriteText("datei.txt", "Inhalt");

        var result = files.ChangeDirectory("datei.txt");

        Assert.IsFalse(result.IsOK(), "Cd darf keine Datei als Verzeichnis akzeptieren.");
        Assert.AreEqual(directory, files.CurrentDirectory, "Der vorherige Pfad muss erhalten bleiben.");
    }

    [TestMethod]
    public void ListEntries_FilesAndDirectories_ReturnsBothKinds()
    {
        files.CreateDirectory("ordner");
        files.WriteText("datei.txt", "Inhalt");

        var result = files.ListEntries(".");

        Assert.IsTrue(result.IsOK(), result.ToString());
        CollectionAssert.AreEquivalent(new[] { Path.Combine(directory, "ordner"), Path.Combine(directory, "datei.txt") },
            result.Value, "Ls muss Ordner und Dateien anzeigen.");
    }

    [TestMethod]
    public void ReadText_MissingFile_ReturnsActualFailureAndRemainsUsable()
    {
        var missing = files.ReadText("fehlt.txt");
        var next = files.WriteText("weiter.txt", "weiter");

        Assert.IsFalse(missing.IsOK(), "Eine fehlende Datei darf keinen Erfolg liefern.");
        Assert.IsNotNull(missing.Status.ExceptionDetails, "Die IO-Diagnose muss weitergegeben werden.");
        Assert.IsTrue(next.IsOK(), "Ein Lesefehler darf nachfolgende Operationen nicht blockieren.");
    }

    // Liefert wie /proc-Dateien Daten in kleinen Stuecken, ohne je eine Laenge zu melden.
    private sealed class TrickleReader(string content) : TextReader
    {
        private int position;

        public override int Read(char[] buffer, int index, int count)
        {
            if (position >= content.Length || count == 0)
            {
                return 0;
            }

            buffer[index] = content[position++];
            return 1;
        }
    }

    [TestMethod]
    public void ReadToEnd_StreamWithoutLength_ReadsUntilEof()
    {
        Assert.AreEqual("abc\ndef", FileService.ReadToEnd(new TrickleReader("abc\ndef"), 100));
    }

    [TestMethod]
    public void ReadToEnd_ExactlyAtLimit_Succeeds()
    {
        Assert.AreEqual(5, FileService.ReadToEnd(new TrickleReader("12345"), 5)!.Length);
    }

    [TestMethod]
    public void ReadToEnd_OverLimit_ReturnsNull()
    {
        Assert.IsNull(FileService.ReadToEnd(new TrickleReader("123456"), 5));
        Assert.IsNull(FileService.ReadToEnd(new StringReader(new string('x', 70000)), FileService.MaximumTextLength));
    }

    [TestMethod]
    public void ReadText_TooLargeFile_ReturnsFailureAndClosesStream()
    {
        string path = Path.Combine(directory, "gross.txt");
        File.WriteAllText(path, new string('x', FileService.MaximumTextLength + 1));

        var result = files.ReadText("gross.txt");

        Assert.IsFalse(result.IsOK(), "Cat darf keine beliebig grosse Datei in den Speicher lesen.");
        StringAssert.Contains(result.Status.Message, "TextTooLarge", "Die Groessenbegrenzung muss erkennbar sein.");
        File.Delete(path);
        Assert.IsFalse(File.Exists(path), "Auch im Fehlerfall muss der Dateihandle geschlossen werden.");
    }

    [TestMethod]
    public void WriteText_TooLargeContent_PreservesExistingFile()
    {
        files.WriteText("test.txt", "vorher");

        var result = files.WriteText("test.txt", new string('x', FileService.MaximumTextLength + 1));

        Assert.IsFalse(result.IsOK(), "Zu grosse Texte muessen vor dem Oeffnen abgelehnt werden.");
        Assert.AreEqual("vorher", files.ReadText("test.txt").Value, "Eine abgelehnte Eingabe darf die Datei nicht leeren.");
    }

    [TestMethod]
    public void WriteText_EncodingFailure_PreservesExistingFileAndRemovesTemporaryFile()
    {
        files.WriteText("test.txt", "vorher");

        var result = files.WriteText("test.txt", "\uD800");

        Assert.IsFalse(result.IsOK(), "Ein einzelnes UTF-16-Surrogat muss einen Schreibfehler liefern.");
        Assert.AreEqual("vorher", files.ReadText("test.txt").Value,
            "Ein Schreibfehler darf den bisherigen Dateiinhalt nicht veraendern.");
        Assert.AreEqual(1, Directory.GetFileSystemEntries(directory).Length,
            "Eine fehlgeschlagene temporaere Datei muss entfernt werden.");
    }

    [TestMethod]
    public void WriteText_TargetIsDirectory_PreservesDirectoryAndRemovesTemporaryFile()
    {
        files.CreateDirectory("ordner");

        var result = files.WriteText("ordner", "Inhalt");

        Assert.IsFalse(result.IsOK(), "Ein Verzeichnis darf nicht durch eine Datei ersetzt werden.");
        Assert.IsTrue(Directory.Exists(Path.Combine(directory, "ordner")), "Das Zielverzeichnis muss erhalten bleiben.");
        Assert.AreEqual(1, Directory.GetFileSystemEntries(directory).Length,
            "Bei einem fehlgeschlagenen Ersetzen darf keine temporaere Datei verbleiben.");
    }

    [TestMethod]
    public void WriteText_MaximumLength_RoundTripsWithoutTruncation()
    {
        string text = new('x', FileService.MaximumTextLength);

        var written = files.WriteText("grenze.txt", text);
        var read = files.ReadText("grenze.txt");

        Assert.IsTrue(written.IsOK(), written.ToString());
        Assert.IsTrue(read.IsOK(), read.ToString());
        Assert.AreEqual(text, read.Value, "Der Grenzwert muss erlaubt sein und vollstaendig gelesen werden.");
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    public void WriteText_MissingPath_ReturnsFailure(string? path)
    {
        var result = files.WriteText(path, "Inhalt");

        Assert.IsFalse(result.IsOK(), "Ein leerer Pfad darf keine Datei erzeugen.");
        Assert.AreEqual(0, Directory.GetFileSystemEntries(directory).Length, "Ungueltige Eingaben duerfen nichts schreiben.");
    }

    // E5-H l2: Cosmos kuerzt Schreibzugriffe bei vollem ext2 still; das Original darf dann nicht durch die Kurzfassung ersetzt werden.
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WriteBytes_SilentShortWrite_KeepsOriginalAndLeavesNoTemporary(bool keepBackup)
    {
        string path = Path.Combine(directory, "ziel.bin");
        byte[] original = [1, 2, 3, 4];
        File.WriteAllBytes(path, original);
        var full = new FileService(directory) { OpenTemporary = p => new SilentlyTruncatingStream(p) };

        var result = full.WriteBytes("ziel.bin", new byte[100], keepBackup);

        Assert.IsFalse(result.IsOK(), "Eine gekuerzte Temp-Datei darf nicht als Erfolg gelten.");
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(new[] { path }, Directory.GetFileSystemEntries(directory));
    }

    // Echtes Teilschreiben: nur die erste Haelfte landet im Speicher, Length bleibt kleiner als geschrieben.
    [TestMethod]
    public void WriteBytes_PartialWrite_ThrowsIOExceptionKeepsOriginalAndBackup()
    {
        string path = Path.Combine(directory, "ziel.bin"), backup = path + ".bak";
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        File.WriteAllBytes(backup, [9, 9]);
        var full = new FileService(directory) { OpenTemporary = p => new HalfWritingStream(p) };

        var result = full.WriteBytes("ziel.bin", new byte[100], true);

        Assert.IsFalse(result.IsOK());
        StringAssert.StartsWith(result.ExceptionDetails, "System.IO.IOException");
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(new byte[] { 9, 9 }, File.ReadAllBytes(backup));
        Assert.AreEqual(2, Directory.GetFileSystemEntries(directory).Length, "Die Temp-Datei muss entfernt sein.");
    }

    [TestMethod]
    public void WriteAllBytesCompleteStorageLocked_ReplacesContent_AndRequireCompleteRejectsShort()
    {
        string path = Path.Combine(directory, "m.bin");
        File.WriteAllBytes(path, new byte[50]);

        FileService.WriteAllBytesCompleteStorageLocked(path, [1, 2, 3]);

        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.ThrowsException<IOException>(() => FileService.RequireComplete(1, 3));
    }

    [TestMethod]
    public void WriteChunkComplete_AppendsAndRejectsPartialWrite()
    {
        string path = Path.Combine(directory, "c.bin");
        File.WriteAllBytes(path, new byte[10]);
        using (var ok = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None, 1))
            FileService.WriteChunkCompleteStorageLocked(ok, new byte[8], 0, 8);
        Assert.AreEqual(18, new FileInfo(path).Length);

        using var half = new HalfWritingStream(Path.Combine(directory, "h.bin"));
        Assert.ThrowsException<IOException>(() => FileService.WriteChunkCompleteStorageLocked(half, new byte[8], 0, 8));
    }

    [TestMethod]
    public void CopyFile_SilentShortWrite_FailsWithoutTarget()
    {
        File.WriteAllBytes(Path.Combine(directory, "quelle.bin"), new byte[100]);
        var full = new FileService(directory) { OpenTemporary = p => new SilentlyTruncatingStream(p) };

        var result = full.CopyFile("quelle.bin", "kopie.bin");

        Assert.IsFalse(result.IsOK());
        Assert.IsFalse(File.Exists(Path.Combine(directory, "kopie.bin")));
        CollectionAssert.AreEqual(new[] { Path.Combine(directory, "quelle.bin") }, Directory.GetFileSystemEntries(directory));
    }

    // F1: rekursives Zaehlen, Kopieren, Loeschen. Baum: baum/a/, baum/a/b/, baum/a/x.txt, baum/a/b/y.txt, baum/z.txt.
    private string CreateTree(string name = "baum")
    {
        string root = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.Combine(root, "a", "b"));
        File.WriteAllText(Path.Combine(root, "a", "x.txt"), "x");
        File.WriteAllText(Path.Combine(root, "a", "b", "y.txt"), "yy");
        File.WriteAllText(Path.Combine(root, "z.txt"), "zzz");
        return root;
    }

    private static int CountEntries(string root) => Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Length;

    private sealed class Lease : IDisposable { public void Dispose() { } }

    [TestMethod]
    public void CountTree_NestedFolders_CountsFilesAndFolders()
    {
        CreateTree();

        var counted = files.CountTree("baum");

        Assert.IsTrue(counted.IsOK(), counted.Status.Message);
        Assert.AreEqual(5, counted.Value);
        Assert.IsFalse(files.CountTree("baum/a/b/y.txt").IsOK(), "Eine Datei ist kein Baum.");
    }

    [TestMethod]
    public void CountTree_OverLimit_Fails()
    {
        string root = Path.Combine(directory, "voll");
        Directory.CreateDirectory(root);
        Assert.AreEqual(300, FileService.MaximumTreeEntries, "Grenze aus der 60-s-Vorgabe (F2-Gastmessung).");
        for (int index = 0; index < FileService.MaximumTreeEntries; index++) File.WriteAllText(Path.Combine(root, $"{index}.txt"), "");
        Assert.AreEqual(FileService.MaximumTreeEntries, files.CountTree("voll").Value, "Genau an der Grenze gilt noch.");

        File.WriteAllText(Path.Combine(root, "eine-zu-viel.txt"), "");
        var counted = files.CountTree("voll");

        Assert.IsFalse(counted.IsOK());
        StringAssert.Contains(counted.Status.Message, "TreeTooLarge");
    }

    // Verknuepfungen anzulegen braucht unter Windows besondere Rechte; ohne sie ist der Test nicht aussagekraeftig statt rot.
    private static void CreateLinkOrSkip(string link, string target)
    {
        try { File.CreateSymbolicLink(link, target); }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("Symlinks sind hier nicht erlaubt: " + exception.Message);
        }
    }

    [TestMethod]
    public void CountTree_MissingRootReportsSameErrorBeforeNonRecursiveDelete()
    {
        string missing = Path.Combine(directory, "verschwunden");
        var regular = files.CountTree(missing);
        var deletion = files.CountTree(missing, countLinkRootAsEmpty: true);
        Assert.IsFalse(regular.IsOK());
        Assert.AreEqual(regular.Status.Code, deletion.Status.Code);
        Assert.AreEqual(regular.Status.Message, deletion.Status.Message);
    }

    [TestMethod]
    public void CountTree_WithSymlink_Fails()
    {
        string root = CreateTree();
        string outside = Path.Combine(directory, "draussen");
        Directory.CreateDirectory(outside);
        CreateLinkOrSkip(Path.Combine(root, "a", "link"), outside);

        var counted = files.CountTree("baum");

        Assert.IsFalse(counted.IsOK());
        StringAssert.Contains(counted.Status.Message, "Symlink");
    }

    [TestMethod]
    public void CopyTree_CopiesStructureAndContent()
    {
        CreateTree();

        var copied = files.CopyTree("baum", "kopie");

        Assert.IsTrue(copied.IsOK(), copied.Status.Message);
        Assert.AreEqual(6, copied.Value, "Zielordner und fuenf Eintraege");
        string target = Path.Combine(directory, "kopie");
        Assert.AreEqual(5, CountEntries(target));
        Assert.AreEqual("x", File.ReadAllText(Path.Combine(target, "a", "x.txt")));
        Assert.AreEqual("yy", File.ReadAllText(Path.Combine(target, "a", "b", "y.txt")));
        Assert.AreEqual("zzz", File.ReadAllText(Path.Combine(target, "z.txt")));
        Assert.AreEqual(5, CountEntries(Path.Combine(directory, "baum")), "Die Quelle bleibt.");
    }

    [TestMethod]
    public void CopyTree_TargetExists_Rejected_NothingCreated()
    {
        CreateTree();
        Directory.CreateDirectory(Path.Combine(directory, "kopie"));
        File.WriteAllText(Path.Combine(directory, "datei"), "");

        var copied = files.CopyTree("baum", "kopie");
        var onFile = files.CopyTree("baum", "datei");

        Assert.IsFalse(copied.IsOK());
        Assert.IsFalse(onFile.IsOK());
        Assert.AreEqual(0, CountEntries(Path.Combine(directory, "kopie")));
        Assert.AreEqual("", File.ReadAllText(Path.Combine(directory, "datei")));
    }

    [TestMethod]
    public void CopyTree_TargetInsideSource_Rejected()
    {
        CreateTree();

        var inside = files.CopyTree("baum", "baum/a/kopie");
        var same = files.CopyTree("baum", "baum/../baum");

        Assert.IsFalse(inside.IsOK());
        StringAssert.Contains(inside.Status.Message, "TargetInsideSource");
        Assert.IsFalse(same.IsOK());
        Assert.AreEqual(5, CountEntries(Path.Combine(directory, "baum")));
    }

    [TestMethod]
    public void CopyTree_SourceIsFile_Rejected()
    {
        CreateTree();

        var copied = files.CopyTree("baum/z.txt", "kopie");

        Assert.IsFalse(copied.IsOK());
        StringAssert.Contains(copied.Status.Message, "NotDirectory");
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "kopie")));
        Assert.IsFalse(File.Exists(Path.Combine(directory, "kopie")));
    }

    [TestMethod]
    public void CopyTree_MissingTargetParent_Rejected_NothingCreated()
    {
        CreateTree();

        var copied = files.CopyTree("baum", "fehlt/kopie");

        Assert.IsFalse(copied.IsOK());
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "fehlt")), "Kein mkdir -p fuer das Ziel.");
    }

    [TestMethod]
    public void CopyTree_TrailingSeparators_SameAsWithout()
    {
        CreateTree();

        // Review F1: "cp -r baum kopie/" meldete einen fehlenden Zielordner, weil GetDirectoryName("…/kopie/") "…/kopie" liefert.
        var copied = files.CopyTree("baum/", "kopie/");

        Assert.IsTrue(copied.IsOK(), copied.Status.Message);
        Assert.AreEqual(6, copied.Value);
        Assert.AreEqual(5, CountEntries(Path.Combine(directory, "kopie")));
    }

    [TestMethod]
    public void CopyTree_FromFileSystemRoot_TargetInsideSource()
    {
        // Fuer "/" ist das Kindpraefix "/" selbst; mit "//" griffe die Pruefung nicht, und erst die Eintragsgrenze haelte den Auftrag an.
        var copied = files.CopyTree(Path.GetPathRoot(directory), "kopie");

        Assert.IsFalse(copied.IsOK());
        StringAssert.Contains(copied.Status.Message, "TargetInsideSource");
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "kopie")));
    }

    [TestMethod]
    public void CopyTree_Cancelled_ReportsCount_LeavesPartialTarget()
    {
        CreateTree();
        using var cancel = new System.Threading.CancellationTokenSource();
        int leases = 0;
        var service = new FileService(directory, tryBeginWrite: () =>
        {
            if (++leases == 3) cancel.Cancel();
            return new Lease();
        });
        service.BeginOperation(null, cancel.Token);

        var copied = service.CopyTree("baum", "kopie");

        Assert.IsFalse(copied.IsOK());
        StringAssert.Contains(copied.Status.Message, "Cancelled");
        string target = Path.Combine(directory, "kopie");
        int present = CountEntries(target) + 1;
        Assert.IsTrue(present is > 1 and < 6, $"Teilstand erwartet, gefunden {present}.");
        StringAssert.Contains(copied.Status.Message, $"nach {present} Eintraegen");
        Assert.AreEqual(0, Directory.GetFiles(target, ".zehos-*", SearchOption.AllDirectories).Length, "Keine Temp-Datei bleibt liegen.");
    }

    [TestMethod]
    public void CopyTree_RelativePaths_ResolvedOnce()
    {
        CreateTree();
        string elsewhere = Path.Combine(directory, "anderswo");
        Directory.CreateDirectory(elsewhere);
        FileService? service = null;
        // Wechselt das Arbeitsverzeichnis mitten im Auftrag, darf das weder Quelle noch Ziel verschieben.
        service = new FileService(directory, tryBeginWrite: () =>
        {
            service!.ResetDirectory(elsewhere);
            return new Lease();
        });

        var copied = service.CopyTree("baum", "kopie");

        Assert.IsTrue(copied.IsOK(), copied.Status.Message);
        Assert.AreEqual(5, CountEntries(Path.Combine(directory, "kopie")));
        Assert.AreEqual(0, CountEntries(elsewhere));
    }

    [TestMethod]
    public void DeleteTree_RemovesEverything_ReturnsCount()
    {
        CreateTree();

        var deleted = files.DeleteTree("baum");

        Assert.IsTrue(deleted.IsOK(), deleted.Status.Message);
        Assert.AreEqual(6, deleted.Value);
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "baum")));
        Assert.IsFalse(files.DeleteTree("baum/../fehlt").IsOK());
    }

    [TestMethod]
    public void DeleteTree_ContainsWorkingDirectory_Rejected_NothingDeleted()
    {
        string root = CreateTree();
        Assert.IsTrue(files.ChangeDirectory("baum/a/b").IsOK());

        var parent = files.DeleteTree(root);
        var self = files.DeleteTree(".");

        Assert.IsFalse(parent.IsOK());
        Assert.IsFalse(self.IsOK());
        Assert.AreEqual(5, CountEntries(root));
    }

    [TestMethod]
    public void DeleteTree_DepthOverLimit_Rejected()
    {
        string root = Path.Combine(directory, "tief");
        string deepest = root;
        for (int level = 1; level <= FileService.MaximumTreeDepth; level++) deepest = Path.Combine(deepest, $"e{level}");
        Directory.CreateDirectory(deepest);
        File.WriteAllText(Path.Combine(root, "oben.txt"), "");
        Assert.AreEqual(FileService.MaximumTreeDepth + 1, files.CountTree("tief").Value, "Genau an der Grenze gilt noch.");

        Directory.CreateDirectory(Path.Combine(deepest, "zu-tief"));
        var deleted = files.DeleteTree("tief");

        Assert.IsFalse(deleted.IsOK());
        StringAssert.Contains(deleted.Status.Message, "TreeTooDeep");
        Assert.IsTrue(File.Exists(Path.Combine(root, "oben.txt")));
        Assert.IsTrue(Directory.Exists(Path.Combine(deepest, "zu-tief")));
    }

    [TestMethod]
    public void DeleteTree_WithSymlink_Rejected_NothingDeleted()
    {
        string root = CreateTree();
        string outside = Path.Combine(directory, "draussen");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "wichtig.txt"), "bleibt");
        CreateLinkOrSkip(Path.Combine(root, "a", "b", "link"), outside);
        // Ob GetFileSystemEntries der Verknuepfung folgt, haengt vom Betriebssystem ab (Linux ja, Windows nein): vorher/nachher vergleichen.
        int before = CountEntries(root);

        var deleted = files.DeleteTree("baum");

        Assert.IsFalse(deleted.IsOK());
        Assert.AreEqual(before, CountEntries(root), "Es darf nichts geloescht worden sein.");
        Assert.AreEqual("bleibt", File.ReadAllText(Path.Combine(outside, "wichtig.txt")));
    }

    [TestMethod]
    public void DeleteTree_Cancelled_LeavesRest()
    {
        string root = CreateTree();
        using var cancel = new System.Threading.CancellationTokenSource();
        int leases = 0;
        var service = new FileService(directory, tryBeginWrite: () =>
        {
            if (++leases == 2) cancel.Cancel();
            return new Lease();
        });
        service.BeginOperation(null, cancel.Token);

        var deleted = service.DeleteTree("baum");

        Assert.IsFalse(deleted.IsOK());
        StringAssert.Contains(deleted.Status.Message, "Abgebrochen nach 2 Eintraegen");
        Assert.AreEqual(3, CountEntries(root), "Zwei der fuenf Eintraege sind geloescht, der Rest bleibt.");
    }

    [TestMethod]
    public void DeleteTree_Root_Rejected()
    {
        // Sicherheitsnetz, falls die Pruefung versagt: Ohne Schreiblease scheitert jede Loeschung.
        var guarded = new FileService(directory, tryBeginWrite: () => null);

        var deleted = guarded.DeleteTree("/");

        Assert.IsFalse(deleted.IsOK());
        StringAssert.Contains(deleted.Status.Message, "ProtectedTree");
        Assert.IsFalse(guarded.DeleteTree(Path.GetPathRoot(directory)).IsOK());
    }
}

/// <summary>Liefert je Read hoechstens sieben Bytes, wie Geraete- oder Netzstroeme.</summary>
internal sealed class ShortReadStream(byte[] content) : MemoryStream(content)
{
    public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 7));
}

/// <summary>Verwirft Schreibzugriffe ohne Fehler, wie Cosmos bei vollem ext2.</summary>
internal sealed class SilentlyTruncatingStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1)
{
    public override void Write(byte[] buffer, int offset, int count) { }
    public override void Write(ReadOnlySpan<byte> buffer) { }
}

/// <summary>Schreibt nur die erste Haelfte jedes Blocks, ohne Fehler.</summary>
internal sealed class HalfWritingStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1)
{
    public override void Write(byte[] buffer, int offset, int count) => base.Write(buffer, offset, count / 2);
    public override void Write(ReadOnlySpan<byte> buffer) => base.Write(buffer[..(buffer.Length / 2)]);
}
