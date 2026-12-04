using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Vfs;
using E = ProjektZeh.Processes.Vfs.LinuxErrno;

namespace ProjektZeh.Tests.Processes;

/// <summary>Kosten je angelegtem Eintrag (<see cref="DirectoryFileStore.EntryCostBytes"/>) und Zugriff auf Ordner, die unter einem offenen Deskriptor ersetzt wurden.</summary>
[TestClass]
public sealed class DirectoryFileStoreEntryTests
{
    private const long Cost = DirectoryFileStore.EntryCostBytes;

    private static (string Tmp, DirectoryFileStore Store) Disk(long quota)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "zehos-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        var store = DirectoryFileStore.Open(Path.Combine(tmp, "root"), new HostLinuxDiskLinks(), StringComparison.Ordinal, quotaBytes: quota).Value!;
        return (tmp, store);
    }

    [TestMethod]
    public void EveryCreatedEntryKindCostsAndRemovalCreditsOnce()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(1L << 20);
        try
        {
            Assert.AreEqual(0L, store.CreateFile("f", 0x1A4, out ILinuxStoreFile? f));
            Assert.AreEqual(Cost, store.GrownBytes);
            Assert.AreEqual(0L, f!.Close());
            Assert.AreEqual(Cost, store.GrownBytes, "Schließen gibt die Kosten eines benannten Eintrags nicht zurück");
            Assert.AreEqual(0L, store.CreateDirectory("d", 0x1ED));
            Assert.AreEqual(2 * Cost, store.GrownBytes);
            Assert.AreEqual(0L, store.CreateSymlink("l", "f"));
            Assert.AreEqual(3 * Cost, store.GrownBytes);

            Assert.AreEqual(0L, store.DeleteFile("f"));
            Assert.AreEqual(2 * Cost, store.GrownBytes);
            Assert.AreEqual(0L, store.DeleteDirectory("d"));
            Assert.AreEqual(Cost, store.GrownBytes);
            Assert.AreEqual(0L, store.DeleteFile("l"));
            Assert.AreEqual(0L, store.GrownBytes);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [TestMethod]
    public void CreationFailsAtTheLimitWithEnospcAndLeavesNothing()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(2 * Cost + Cost / 2); // Platz für zwei Einträge, der dritte passt nicht
        try
        {
            Assert.AreEqual(0L, store.CreateDirectory("a", 0x1ED));
            Assert.AreEqual(0L, store.CreateDirectory("b", 0x1ED));

            Assert.AreEqual(-E.ENOSPC, store.CreateFile("c", 0x1A4, out ILinuxStoreFile? file));
            Assert.IsNull(file);
            Assert.AreEqual(-E.ENOSPC, store.CreateDirectory("d", 0x1ED));
            Assert.AreEqual(-E.ENOSPC, store.CreateSymlink("e", "a"));
            Assert.AreEqual(2 * Cost, store.GrownBytes, "gescheiterte Anlagen buchen nichts");
            foreach (string name in new[] { "c", "d", "e" })
            {
                Assert.AreEqual(LinuxNodeKind.Missing, store.Lookup(name, out LinuxStoreNode node) < 0 ? LinuxNodeKind.Missing : node.Kind, name);
                Assert.IsFalse(File.Exists(Path.Combine(tmp, "root", name)) || Directory.Exists(Path.Combine(tmp, "root", name)), name);
            }

            // Freigabe schafft wieder Platz.
            Assert.AreEqual(0L, store.DeleteDirectory("a"));
            Assert.AreEqual(0L, store.CreateDirectory("d", 0x1ED));
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [TestMethod]
    public void ExistingNameAndFailedCreateDoNotCharge()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(1L << 20);
        try
        {
            Assert.AreEqual(0L, store.CreateFile("f", 0x1A4, out ILinuxStoreFile? f));
            Assert.AreEqual(0L, f!.Close());
            Assert.AreEqual(-E.EEXIST, store.CreateFile("f", 0x1A4, out _));
            Assert.AreEqual(-E.EEXIST, store.CreateDirectory("f", 0x1ED));
            Assert.AreEqual(-E.EEXIST, store.CreateSymlink("f", "x"));
            Assert.AreEqual(Cost, store.GrownBytes);

            // Der Elternordner fehlt: das Laufwerk lehnt ab, die Buchung geht zurück.
            long r = store.CreateFile("fehlt/g", 0x1A4, out _);
            Assert.IsTrue(r < 0);
            Assert.AreEqual(Cost, store.GrownBytes);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [TestMethod]
    public void UnlinkWhileOpenCreditsEntryCostOnceAtLastClose()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(1L << 20);
        try
        {
            Assert.AreEqual(0L, store.CreateFile("f", 0x1A4, out ILinuxStoreFile? f));
            Assert.AreEqual(3L, f!.WriteAt(0, "abc"u8));
            Assert.AreEqual(Cost + 3, store.GrownBytes);
            Assert.AreEqual(0L, store.DeleteFile("f"));
            Assert.AreEqual(Cost + 3, store.GrownBytes, "die entfernte, offene Datei belegt weiter");
            Assert.AreEqual(0L, f.Close());
            Assert.AreEqual(0L, store.GrownBytes, "genau einmal gutgeschrieben");
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [TestMethod]
    public void StoreWithoutLimitIsUnaffected()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(long.MaxValue);
        try
        {
            for (int i = 0; i < 50; i++)
            {
                Assert.AreEqual(0L, store.CreateDirectory("d" + i, 0x1ED));
            }

            Assert.AreEqual(50 * Cost, store.GrownBytes);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [TestMethod]
    public void RenameOverAnExistingTargetCreditsItsEntryCostOnce()
    {
        // Review zu Befund 3 (P3): Ein beim Umbenennen ersetztes Ziel gibt seine Kosten zurück, gleich ob Datei, Symlink oder leerer
        // Ordner und gleich, was es ersetzt. Vorher schrieb nur der Symlink-Zweig einen ersetzten Ordner gut, der Ordner-Zweig nicht.
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(1L << 20);
        try
        {
            Assert.AreEqual(0L, store.CreateDirectory("a", 0x1ED));
            Assert.AreEqual(0L, store.CreateDirectory("b", 0x1ED));
            Assert.AreEqual(2 * Cost, store.GrownBytes);
            Assert.AreEqual(0L, store.Rename("a", "b"), "Ordner ersetzt leeren Ordner");
            Assert.AreEqual(Cost, store.GrownBytes);

            Assert.AreEqual(0L, store.CreateSymlink("l", "b"));
            Assert.AreEqual(0L, store.CreateDirectory("c", 0x1ED));
            Assert.AreEqual(3 * Cost, store.GrownBytes);
            Assert.AreEqual(0L, store.Rename("l", "c"), "Symlink ersetzt leeren Ordner");
            Assert.AreEqual(2 * Cost, store.GrownBytes);

            Assert.AreEqual(0L, store.CreateFile("f", 0x1A4, out ILinuxStoreFile? f));
            Assert.AreEqual(0L, f!.Close());
            Assert.AreEqual(0L, store.CreateFile("g", 0x1A4, out ILinuxStoreFile? g));
            Assert.AreEqual(0L, g!.Close());
            Assert.AreEqual(4 * Cost, store.GrownBytes);
            Assert.AreEqual(0L, store.Rename("f", "g"), "Datei ersetzt Datei");
            Assert.AreEqual(3 * Cost, store.GrownBytes);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    private static readonly string[] AB = ["a", "b"], BDL = ["b", "d", "l"];

    [TestMethod]
    public void JournalNamesCreatedRemovedAndRenamedEntriesButNotReads()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(1L << 20);
        try
        {
            var journal = store.Journal = new NameJournal(StringComparison.Ordinal);
            Assert.AreEqual(0L, store.CreateFile("a", 0x1A4, out ILinuxStoreFile? a));
            a!.Close();
            Assert.AreEqual(0L, store.CreateFile("b", 0x1A4, out ILinuxStoreFile? b));
            b!.Close();
            CollectionAssert.AreEquivalent(AB, journal.Names());

            journal = store.Journal = new NameJournal(StringComparison.Ordinal);
            Assert.AreEqual(0L, store.OpenFile("a", false, out ILinuxStoreFile? read));
            read!.Close();
            Assert.AreEqual(0L, store.Lookup("a", out _));
            Assert.AreEqual(0L, store.List("", out _));
            Assert.AreEqual(0, journal.Names().Length, "Lesen merkt nichts");

            Assert.AreEqual(0L, store.Rename("a", "b")); // ersetzt b durch Umbenennen: alter, neuer und ersetzter Name
            CollectionAssert.AreEquivalent(AB, journal.Names());

            journal = store.Journal = new NameJournal(StringComparison.Ordinal);
            Assert.AreEqual(0L, store.DeleteFile("b"));
            Assert.AreEqual(0L, store.CreateDirectory("d", 0x1ED));
            Assert.AreEqual(0L, store.CreateSymlink("l", "d"));
            Assert.AreEqual(0L, store.DeleteDirectory("d"));
            Assert.AreEqual(-E.ENOENT, store.DeleteFile("fehlt"), "ein Fehlschlag merkt nichts");
            CollectionAssert.AreEquivalent(BDL, journal.Names());
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    [TestMethod]
    public void JournalOverflowsInsteadOfGrowing()
    {
        var journal = new NameJournal(StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < NameJournal.MaximumNames; i++) journal.Add("n" + i);
        journal.Add("N0"); // schon bekannt (ohne Beachtung der Schreibweise): kein Überlauf
        Assert.IsFalse(journal.Overflowed);
        journal.Add("zu-viel");
        Assert.IsTrue(journal.Overflowed);
        Assert.IsTrue(journal.Names().Length <= NameJournal.MaximumNames);
    }
}
