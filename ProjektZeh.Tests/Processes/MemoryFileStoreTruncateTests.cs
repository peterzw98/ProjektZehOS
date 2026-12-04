using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Vfs;

namespace ProjektZeh.Tests.Processes;

/// <summary>
/// Review #862, Befund 1: ftruncate nach unten zog die Bytes vom Zähler ab, behielt aber den Puffer. Mit Schreiben und ftruncate(fd, 0)
/// in einer Schleife hielt jede Datei ihren Puffer, und der Kernelheap ließ sich an <see cref="MemoryFileStore.MaxTotalBytes"/> vorbei füllen.
/// </summary>
[TestClass]
public sealed class MemoryFileStoreTruncateTests
{
    private const int Mib = 1 << 20;

    [TestMethod]
    public void TruncateToZeroReleasesBufferSoQuotaBoundsHeldMemory()
    {
        var store = new MemoryFileStore(maxFileBytes: 4L * Mib, maxTotalBytes: 8L * Mib);
        var block = new byte[4 * Mib];
        for (int i = 0; i < 20; i++)
        {
            Assert.AreEqual(0, store.CreateFile("/f" + i, 0x1A4, out ILinuxStoreFile? file));
            Assert.AreEqual(block.Length, file!.WriteAt(0, block));
            Assert.AreEqual(0L, file.SetLength(0));
            Assert.AreEqual(0L, file.Close());
        }

        Assert.AreEqual(0L, store.TotalBytes);
        Assert.AreEqual(0L, store.HeldBytes, "20 Dateien mit Länge 0 halten keine Puffer");
    }

    [TestMethod]
    public void TruncateBelowHalfCopiesAndKeepsContent()
    {
        var store = new MemoryFileStore();
        Assert.AreEqual(0, store.CreateFile("/f", 0x1A4, out ILinuxStoreFile? file));
        var block = new byte[2 * Mib];
        block[0] = 7;
        block[99] = 9;
        Assert.AreEqual(block.Length, file!.WriteAt(0, block));
        Assert.AreEqual(0L, file.SetLength(100));
        Assert.AreEqual(100L, store.HeldBytes);
        Assert.AreEqual(100L, store.TotalBytes);
        var read = new byte[100];
        Assert.AreEqual(100L, file.ReadAt(0, read));
        Assert.AreEqual(7, read[0]);
        Assert.AreEqual(9, read[99]);

        // Über der halben Kapazität bleibt der Puffer; die Bytes dahinter sind genullt, Wachsen zeigt Nullen.
        Assert.AreEqual(0L, file.SetLength(80));
        Assert.AreEqual(100L, store.HeldBytes);
        Assert.AreEqual(0L, file.SetLength(100));
        Assert.AreEqual(100L, file.ReadAt(0, read));
        Assert.AreEqual(0, read[99]);
        Assert.AreEqual(7, read[0]);
        Assert.AreEqual(0L, file.Close());
    }
}
