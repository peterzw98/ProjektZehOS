using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class PackageManifest3Tests
{
    private const string H = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Head = "id=hello\nversion=1.2.3\nrelease=4\nruntime=linux-x64-v1\nlicense=MIT\n";
    private const string Min = "min-kernel=0.9.0\n";
    private const string F = $"exec={H} 3 usr/bin/hello\n";
    private const string KHead = "id=zehos-kernel\nversion=0.9.3\nrelease=1\nruntime=zehos-kernel-v1\nlicense=MIT\nmin-kernel=0.9.0\n";

    private static PackageManifest2 Ok(string text)
    {
        var parsed = PackageManifest2.Parse(Encoding.UTF8.GetBytes(text));
        Assert.IsTrue(parsed.IsOK(), parsed.Status.Message);
        return parsed.Value!;
    }

    private static void Bad(string text, string expected)
    {
        var parsed = PackageManifest2.Parse(Encoding.UTF8.GetBytes(text));
        Assert.IsFalse(parsed.IsOK(), text);
        StringAssert.Contains(parsed.Status.Message, expected, text);
    }

    private static string M3(string body) => "zehos-package 3\n" + body + "end\n";
    private static string M2(string body) => "zehos-package 2\n" + body + "end\n";

    [TestMethod]
    public void Format2StaysUnchanged()
    {
        var m = Ok(M2(Head + F));
        Assert.AreEqual(2, m.Format);
        Assert.IsFalse(m.IsKernel);
        Assert.IsNull(m.Start);
        Assert.AreEqual(0, m.Packed.Length);
        Assert.IsFalse(m.AllowsUserFiles || m.AllowsSystem || m.AllowsCompositor);
    }

    [TestMethod]
    public void Format3NeedsMinKernel()
    {
        Bad(M3(Head + F), "Format 3 verlangt min-kernel.");
        Assert.AreEqual(3, Ok(M3(Head + Min + F)).Format);
    }

    [TestMethod]
    public void StartNeedsFormat3AndEntry()
    {
        const string Named = "name=Hallo\nentry=usr/bin/hello\n";
        Bad(M2(Head + Named + "start=boot\n" + F), "Nur in Format 3 erlaubt.");
        Assert.AreEqual("login", Ok(M3(Head + Named + "start=login\n" + Min + F)).Start);
        Bad(M3(Head + "start=boot\n" + Min + F), "start ist nur zusammen mit entry erlaubt.");
        Bad(M3(Head + Named + "start=immer\n" + Min + F), "Ungueltiger Start");
    }

    [TestMethod]
    public void NewCapabilitiesInOrder()
    {
        var m = Ok(M3(Head + "capability=net\ncapability=userfiles\ncapability=system\ncapability=compositor\n" + Min + F));
        Assert.IsTrue(m.AllowsNetwork && m.AllowsUserFiles && m.AllowsSystem && m.AllowsCompositor);
        Assert.IsFalse(m.AllowsFiles);
        Bad(M3(Head + "capability=system\ncapability=userfiles\n" + Min + F), "Faehigkeiten doppelt oder nicht in der Reihenfolge");
        Bad(M3(Head + "capability=files\ncapability=userfiles\n" + Min + F), "Faehigkeit files ist in userfiles enthalten.");
        Bad(M2(Head + "capability=system\n" + F), "Nur in Format 3 erlaubt.");
    }

    [TestMethod]
    public void PackedLines()
    {
        string P(string line) => M3(Head + Min + F + line);
        var m = Ok(P($"packed=zstd {H} 2 usr/bin/hello\n"));
        Assert.AreEqual(1, m.Packed.Length);
        Assert.AreEqual(new PackagePacked("usr/bin/hello", "zstd", 2, H), m.Packed[0]);
        Bad(P($"packed=zstd {H} 4 usr/bin/hello\n"), "Komprimierte Datei ist groesser als die entpackte");
        Bad(P($"packed=zstd {H} 2 usr/bin/fehlt\n"), "packed-Zeile ohne passende Datei");
        Bad(P($"packed=gzip {H} 2 usr/bin/hello\n"), "Ungueltige packed-Zeile");
        Bad(P($"packed=zstd {H} 0 usr/bin/hello\n"), "Ungueltige packed-Zeile");
        Bad(P($"packed=zstd {H} 2 usr/bin/hello\npacked=zstd {H} 2 usr/bin/hello\n"), "packed-Zeilen sind nicht nach Pfad sortiert oder doppelt");
        Bad(M2(Head + F + $"packed=zstd {H} 2 usr/bin/hello\n"), "Nur in Format 3 erlaubt.");
        Bad(M3(Head + Min + $"packed=zstd {H} 2 usr/bin/hello\n" + F), "steht an falscher Stelle oder doppelt");
    }

    [TestMethod]
    public void KernelPackage()
    {
        string K(string head, string file) => M3(head + file);
        string file = $"file={H} 1000 boot/kernel.elf\n";
        var m = Ok(K(KHead, file));
        Assert.IsTrue(m.IsKernel);
        Assert.AreEqual("zehos-kernel", m.Id);
        Assert.AreEqual(1, m.Files.Length);
        Assert.AreEqual("boot/kernel.elf", m.Files[0].Path);
        Bad(K(KHead.Replace("id=zehos-kernel", "id=hello"), file), "Kernelpaket: Kennung muss zehos-kernel sein.");
        Bad(K(KHead, file.Replace("file=", "exec=")), "Kernelpaket: genau eine file-Zeile boot/kernel.elf.");
        Bad(K(KHead, file.Replace("boot/kernel.elf", "usr/bin/kernel")), "Ungueltige Dateizeile");
        Bad(K(KHead.Replace(Min, "capability=net\n" + Min), file), "Kernelpaket: Faehigkeiten sind nicht erlaubt.");
        Bad(K(KHead, file.Replace(" 1000 ", " 67108865 ")), "Kernelpaket: Kernel ist groesser als 64 MiB.");
        Bad(M2(KHead + file), "Nur in Format 3 erlaubt.");
        Bad(M3(Head + Min + $"file={H} 3 boot/kernel.elf\n"), "Ungueltige Dateizeile");
    }

    [TestMethod]
    public void UnknownHeaderIsRejected() =>
        Bad("zehos-package 4\n" + Head + F + "end\n", "Unbekanntes Manifestformat.");

    [TestMethod]
    public void IsNewerFormatReadsOnlyTheFirstLine()
    {
        foreach ((string text, bool expected) in new[]
        {
            ("zehos-package 2\nx", false), ("zehos-package 3\n", false), ("zehos-package 4\n", true), ("zehos-package 10\nid=", true),
            ("zehos-package 04\n", false), ("zehos-package 4", false), ("zehos-package x\n", false), ("zehos-package \n", false),
            ("zehos-pack 4\n", false), ("zehos-package 123456789012\n", false), ("", false),
        })
            Assert.AreEqual(expected, PackageManifest2.IsNewerFormat(System.Text.Encoding.ASCII.GetBytes(text)), text);
    }
}
