using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit D3: Tooltip nach 600 ms Ruhe ueber demselben Text.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopTooltipTests
{
    private static DesktopTooltip Create() => new(Golden.Painter());

    private static Func<int, int, string?> Labels(string? left, string? right = null) => (x, _) => x < 100 ? left : right;

    private static int Count(int[] pixels, int fill) { int n = 0; foreach (var p in pixels) if (p != fill) n++; return n; }

    [TestMethod]
    public void Appears_After600msOnSameLabel()
    {
        var tip = Create();
        Assert.IsFalse(tip.Update(0, 10, 10, Labels("A")));
        Assert.IsFalse(tip.Update(DesktopTooltip.DelayMilliseconds - 1, 10, 10, Labels("A")));
        Assert.IsFalse(tip.IsShown);
        Assert.IsTrue(tip.Update(DesktopTooltip.DelayMilliseconds, 10, 10, Labels("A")));
        Assert.IsTrue(tip.IsShown);
    }

    [TestMethod]
    public void MovingToOtherLabel_RestartsDelay()
    {
        var tip = Create();
        tip.Update(0, 10, 10, Labels("A", "B"));
        Assert.IsFalse(tip.Update(500, 200, 10, Labels("A", "B")));
        Assert.IsFalse(tip.Update(1000, 200, 10, Labels("A", "B")));
        Assert.IsTrue(tip.Update(1100, 200, 10, Labels("A", "B")));
        Assert.IsTrue(tip.Update(1200, 10, 10, Labels("A", "B")), "Wechsel blendet den sichtbaren Tooltip aus");
        Assert.IsFalse(tip.IsShown);
    }

    [TestMethod]
    public void LeavingBar_Hides()
    {
        var tip = Create();
        tip.Update(0, 10, 10, Labels("A"));
        tip.Update(600, 10, 10, Labels("A"));
        Assert.IsTrue(tip.Update(700, 200, 10, Labels("A", null)));
        Assert.IsFalse(tip.IsShown);
    }

    [TestMethod]
    public void EmptyLabel_IsTreatedLikeNull()
    {
        var tip = Create();
        Assert.IsFalse(tip.Update(0, 10, 10, Labels("")));
        Assert.IsFalse(tip.Update(5000, 10, 10, Labels("")));
        Assert.IsFalse(tip.IsShown);
        tip.Update(6000, 10, 10, Labels("A"));
        Assert.IsTrue(tip.Update(6600, 10, 10, Labels("A")));
        Assert.IsTrue(tip.Update(6700, 10, 10, Labels("")), "leerer Text blendet aus wie null");
    }

    [TestMethod]
    public void Hide_OnKeyOrClick()
    {
        var tip = Create();
        tip.Update(0, 10, 10, Labels("A"));
        tip.Update(600, 10, 10, Labels("A"));
        Assert.IsTrue(tip.Hide());
        Assert.IsFalse(tip.Hide());
        Assert.IsFalse(tip.Update(5000, 10, 10, Labels("A")), "bleibt weg, bis ein anderer Text kommt");
        tip.Update(5100, 200, 10, Labels("A", "B"));
        Assert.IsTrue(tip.Update(5700, 200, 10, Labels("A", "B")));
    }

    [TestMethod]
    public void Update_ReturnsTrueOnlyOnChange()
    {
        var tip = Create();
        int changes = 0;
        for (long t = 0; t < 3000; t += 16) if (tip.Update(t, 10 + (int)(t / 100 % 5), 10, Labels("A"))) changes++;
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public void Draw_StaysInsideScreen()
    {
        var tip = Create();
        var pixels = new int[200 * 100];
        var surface = new PixelSurface(200, 100, pixels);
        tip.Update(0, 199, 99, (_, _) => "Ein ziemlich langer Text");
        tip.Update(600, 199, 99, (_, _) => "Ein ziemlich langer Text");
        tip.Draw(surface, 200, 100);
        Assert.IsTrue(Count(pixels, 0) > 0);
        Assert.AreNotEqual(0, pixels[80 * 200 + 198], "Box ist an den rechten Rand geschoben");
    }

    [TestMethod]
    public void LongTitle_TruncatedTo60()
    {
        var tip = Create();
        var painter = Golden.Painter();
        int width = 60 * painter.GlyphWidth + 40;
        var pixels = new int[width * 60];
        var surface = new PixelSurface(width, 60, pixels);
        var text = new string('W', 200);
        tip.Update(0, width / 2, 50, (_, _) => text);
        tip.Update(600, width / 2, 50, (_, _) => text);
        tip.Draw(surface, width, 60);
        // Kasten: 60 Zeichen + 2 x 8 Rand; links und rechts davon bleibt Platz frei.
        int box = 60 * painter.GlyphWidth + 16;
        Assert.AreEqual(0, pixels[30 * width + (width - box) / 2 - 1]);
        Assert.AreEqual(0, pixels[30 * width + (width - box) / 2 + box + 1]);
        Assert.AreNotEqual(0, pixels[30 * width + (width - box) / 2 + box / 2]);
    }

    [TestMethod]
    public void Desktop_PointerMoveOverBar_DoesNotDirtySceneBeforeDelay()
    {
        using var scenario = new DesktopScenario();
        var desktop = scenario.Desktop;
        var (x, y) = (desktop.MenuButtonBounds.X + 4, desktop.MenuButtonBounds.Y + 4);
        scenario.Hover(x, y);
        var before = scenario.Hash();
        scenario.Frame(300);
        Assert.AreEqual(before, scenario.Hash());
        scenario.Frame(400);
        Assert.IsTrue(desktop.Tooltip.IsShown);
        Assert.AreNotEqual(before, scenario.Hash());
    }
}
