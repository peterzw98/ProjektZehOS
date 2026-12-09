using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Apps.Settings;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class SystemPageTests
{
    private static SystemPage Create(string[]? lines, long clock = 725000) =>
        new(new SettingsServices { Version = "ZehOS 1.2+abc; Cosmos 3", SystemLines = lines == null ? null : () => lines }, () => clock);

    [TestMethod]
    public void System_ShowsVersionAndUptime()
    {
        var page = Create(null);
        Assert.AreEqual("ZehOS 1.2+abc; Cosmos 3", page.Lines()[0]);
        Assert.AreEqual("Laufzeit: 0:12 h", page.Lines()[1]);
    }

    [TestMethod]
    public void System_VersionNotPrefixedTwice() => Assert.IsFalse(Create(null).Lines()[0].StartsWith("ZehOS ZehOS", System.StringComparison.Ordinal));

    [TestMethod]
    public void System_WithoutLines_ShowsOnlyVersionAndUptime() => Assert.AreEqual(2, Create(null).Lines().Length);

    [TestMethod]
    public void System_Copy_PutsAllLinesIntoClipboard()
    {
        var page = Create(["CPU", "Speicher"]);
        page.Layout(new UiRect(0, 0, 600, 400), Golden.Painter());
        page.Refresh(true);
        DesktopClipboard.Text = "";
        page.copy.Handle(new(ProjektZeh.Input.InputEventType.KeyDown, KeyCode: (byte)ProjektZeh.Input.PhysicalKey.Enter));
        Assert.AreEqual("ZehOS 1.2+abc; Cosmos 3\nLaufzeit: 0:12 h\nCPU\nSpeicher", DesktopClipboard.Text);
    }

    [TestMethod]
    public void System_Wrap_BreaksLongLinesAtSpaces()
    {
        var lines = SystemPage.Wrap(["aaaa bbbb cccc", "kurz"], 9);
        CollectionAssert.AreEqual(new[] { "aaaa bbbb", "cccc", "kurz" }, lines);
    }

    [TestMethod]
    public void System_ButtonFitsText_At1024Wide16x32()
    {
        var page = Create(null);
        var painter = Golden.Painter();
        page.Layout(new UiRect(0, 0, 1024, 600), painter);
        Assert.IsTrue(page.copy.Bounds.Width >= page.copy.Label.Length * painter.GlyphWidth);
    }
}
