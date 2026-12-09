using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ZstdSharp;

namespace ProjektZeh.Tests;

/// <summary>N5-Versuch (nur Experiment-Branch): Testdaten aus der Umgebungsvariable N5_DIR (Schritt 1 des Protokolls); ohne sie Inconclusive.</summary>
[TestClass]
public sealed class ZstdSharpExperimentTests
{
    private static string Dir()
    {
        if (Environment.GetEnvironmentVariable("N5_DIR") is { Length: > 0 } d) return d;
        Assert.Inconclusive("N5_DIR fehlt.");
        return "";
    }

    private static string Sha(Stream source, long limit, out long bytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        bytes = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            bytes += read;
            if (bytes > limit) break;
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    [DataTestMethod]
    [DataRow("zufall")]
    [DataRow("text")]
    [DataRow("programm")]
    public void StreamDecompressMatchesOriginal(string name)
    {
        string dir = Dir();
        using var original = File.OpenRead(Path.Combine(dir, name + ".bin"));
        string expected = Sha(original, long.MaxValue, out long expectedBytes);
        using var file = File.OpenRead(Path.Combine(dir, name + ".zst"));
        using var zstd = new DecompressionStream(file);
        Assert.AreEqual(expected, Sha(zstd, long.MaxValue, out long bytes));
        Assert.AreEqual(expectedBytes, bytes);
    }

    [TestMethod]
    public void TruncatedFileFails()
    {
        string path = Path.Combine(Dir(), "text.zst");
        using var truncated = new MemoryStream(File.ReadAllBytes(path)[..(int)(new FileInfo(path).Length / 2)]);
        using var zstd = new DecompressionStream(truncated);
        Assert.ThrowsException<EndOfStreamException>(() => Sha(zstd, long.MaxValue, out _));
    }

    [TestMethod]
    public void FlippedByteFails()
    {
        // text.zst ist winzig; die zufallsartige Datei hat eine Mitte mit Rohbloecken, dort faellt ein Fehler nicht auf: programm.zst.
        byte[] data = File.ReadAllBytes(Path.Combine(Dir(), "programm.zst"));
        data[data.Length / 2] ^= 0xFF;
        using var zstd = new DecompressionStream(new MemoryStream(data));
        try { Sha(zstd, long.MaxValue, out _); Assert.Fail("kein Fehler trotz gekipptem Byte"); }
        catch (Exception exception) when (exception is not AssertFailedException) { Console.WriteLine("Fehler: " + exception.GetType().Name); }
    }

    [TestMethod]
    public void LongerThanExpectedIsDetectedByCaller()
    {
        using var file = File.OpenRead(Path.Combine(Dir(), "text.zst"));
        using var zstd = new DecompressionStream(file);
        long expected = 1024 * 1024;
        Sha(zstd, expected, out long bytes);
        Assert.IsTrue(bytes > expected, "Aufrufer bricht nach der erwarteten Groesse ab und meldet das.");
    }
}
