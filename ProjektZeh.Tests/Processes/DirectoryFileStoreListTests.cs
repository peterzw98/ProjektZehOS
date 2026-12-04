using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Vfs;
using E = ProjektZeh.Processes.Vfs.LinuxErrno;

namespace ProjektZeh.Tests.Processes;

/// <summary>
/// Review #862, Befund 12: Ein Verzeichnisdeskriptor merkt sich nur den Pfad. Wird der Ordner danach durch einen Symlink ersetzt, darf
/// <see cref="DirectoryFileStore.List"/> dem Link nicht aus der freigegebenen Wurzel heraus folgen.
/// </summary>
[TestClass]
public sealed class DirectoryFileStoreListTests
{
    private static (string Tmp, DirectoryFileStore Store) Disk(long quota)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "zehos-list-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        var store = DirectoryFileStore.Open(Path.Combine(tmp, "root"), new HostLinuxDiskLinks(), StringComparison.Ordinal, quotaBytes: quota).Value!;
        return (tmp, store);
    }

    [TestMethod]
    public void ListOfFolderReplacedBySymlinkIsEnoentNotTheForeignNames()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Echte Symlinks und die Wurzel mit '/' wie im Kernel.");
        }

        (string tmp, DirectoryFileStore store) = Disk(1L << 20);
        try
        {
            string root = Path.Combine(tmp, "root"), outside = Path.Combine(tmp, "aussen");
            Directory.CreateDirectory(Path.Combine(root, "d", "sub"));
            Directory.CreateDirectory(Path.Combine(outside, "sub"));
            File.WriteAllText(Path.Combine(outside, "geheim"), "x");

            Assert.AreEqual(0L, store.List("d/sub", out string[] names));
            Assert.AreEqual(0L, store.List("d", out names));
            Assert.AreEqual("sub", string.Join(",", names));

            // Der Deskriptor kennt nur den Pfad: Ordner weg, Symlink auf einen Ordner außerhalb der Wurzel an seiner Stelle.
            Directory.Move(Path.Combine(root, "d"), Path.Combine(tmp, "d.alt"));
            Directory.CreateSymbolicLink(Path.Combine(root, "d"), outside);
            Assert.AreEqual(-E.ENOENT, store.List("d", out names));
            Assert.AreEqual(0, names.Length);
            Assert.AreEqual(-E.ENOENT, store.List("d/sub", out names), "auch ein Elternteil als Symlink");

            // Fehlender Ordner und Wurzel.
            Directory.Delete(Path.Combine(root, "d"));
            Assert.AreEqual(-E.ENOENT, store.List("d", out _));
            Assert.AreEqual(0L, store.List("", out _));
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }
}
