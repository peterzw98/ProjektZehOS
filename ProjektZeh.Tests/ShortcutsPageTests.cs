using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ShortcutsPageTests
{
    private string root = "";

    [TestInitialize]
    public void Create() { root = Path.Combine(Path.GetTempPath(), "zehos-kuerzel-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TestCleanup]
    public void Remove() { Directory.Delete(root, true); UiPainter.SetTheme(true, 0); }

    [TestMethod]
    public void Shortcuts_AllGroupsNonEmpty()
    {
        Assert.IsTrue(ShortcutList.Groups.Length >= 6);
        foreach (var group in ShortcutList.Groups)
        {
            Assert.IsTrue(group.Name.Length > 0);
            Assert.IsTrue(group.Entries.Length > 0, group.Name);
            Assert.IsTrue(group.Entries.All(e => e.Keys.Length > 0 && e.Action.Length > 0), group.Name);
        }
    }

    [TestMethod]
    public void Shortcuts_NoDuplicateKeysWithinGroup()
    {
        foreach (var group in ShortcutList.Groups)
            Assert.AreEqual(group.Entries.Length, group.Entries.Select(e => e.Keys).Distinct().Count(), group.Name);
    }

    [TestMethod]
    public void Page_ScrollsToLastEntry()
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, page: "kuerzel");
        Assert.AreEqual("kuerzel", app.PageId);
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        var box = app.PageOf<ShortcutsPage>().list;
        var bounds = box.Bounds;
        Assert.AreEqual(0, box.FirstRow);
        for (int i = 0; i < 60; i++) app.Handle(new(InputEventType.PointerScroll, X: bounds.X + 4, Y: bounds.Y + 4, ScrollDelta: -1));
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        Assert.IsTrue(box.FirstRow > 0);
        var last = ShortcutList.Groups[^1].Entries[^1];
        StringAssert.EndsWith(box.Text, last.Keys + "\n  " + last.Action);
    }

    [TestMethod]
    public void Page_Golden_At16x32()
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, page: "kuerzel");
        var pixels = new int[1024 * 655];
        app.Draw(new PixelSurface(1024, 655, pixels), 0, 0, 1024, 655, true);
        Golden.Check("einstellungen-kuerzel", 1024, 655, pixels);
    }
}
