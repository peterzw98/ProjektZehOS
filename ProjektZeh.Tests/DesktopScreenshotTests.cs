using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Input;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class DesktopScreenshotTests
{
    private static string[] Shots(DesktopScenario s) => [.. Directory.GetFiles(s.Root, "Bildschirmfoto-*.bmp")];

    private static void CtrlAltP(DesktopScenario s) => s.Chord([PhysicalKey.Control, PhysicalKey.Alt], (PhysicalKey)25);

    [TestMethod]
    public void CtrlAltP_WritesBmpIntoHome_AndNotifies()
    {
        using var s = new DesktopScenario();
        CtrlAltP(s);
        var shots = Shots(s);
        Assert.AreEqual(1, shots.Length);
        Assert.AreEqual(54 + 1024 * 3 * 768, new FileInfo(shots[0]).Length);
        // Ortszeit wie die Uhr der Leiste (DE: im Gast trug der Name UTC): 03:04:05 UTC ist 04:04:05 MEZ.
        StringAssert.StartsWith(s.Desktop.LastNotice, "Bildschirmfoto gespeichert: Bildschirmfoto-20260102-040405-1.bmp");
    }

    [TestMethod]
    public void TwoScreenshotsInSameSecond_TwoFiles()
    {
        using var s = new DesktopScenario();
        CtrlAltP(s);
        CtrlAltP(s);
        Assert.AreEqual(2, Shots(s).Length);
    }

    [TestMethod]
    public void ExistingFile_IsNeverOverwritten()
    {
        using var s = new DesktopScenario();
        var taken = Path.Combine(s.Root, "Bildschirmfoto-20260102-040405-1.bmp");
        File.WriteAllBytes(taken, [7]);
        CtrlAltP(s);
        CollectionAssert.AreEqual(new byte[] { 7 }, File.ReadAllBytes(taken));
        Assert.AreEqual(2, Shots(s).Length);
    }

    [TestMethod]
    public void ExistingDirectoryWithThatName_NothingIsReplaced()
    {
        using var s = new DesktopScenario();
        var taken = Path.Combine(s.Root, "Bildschirmfoto-20260102-040405-1.bmp");
        Directory.CreateDirectory(taken);
        CtrlAltP(s);
        Assert.IsTrue(Directory.Exists(taken));
        // Der belegte Name wird uebersprungen, das Foto landet unter dem naechsten.
        Assert.AreEqual(1, Shots(s).Count(File.Exists));
        StringAssert.StartsWith(s.Desktop.LastNotice, "Bildschirmfoto gespeichert: Bildschirmfoto-20260102-040405-2.bmp");
    }

    [TestMethod]
    public void CtrlAltP_WithoutAlt_DoesNothing()
    {
        using var s = new DesktopScenario();
        s.Chord(PhysicalKey.Control, (PhysicalKey)25);
        Assert.AreEqual(0, Shots(s).Length);
    }
}
