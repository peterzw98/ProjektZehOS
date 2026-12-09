using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Intro;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class IntroTests
{
    private static bool Shown(string root) => new DesktopPreferences(new FileService(root)).Settings.IntroShown;
    private static bool IntroOpen(DesktopScenario scenario) => scenario.Desktop.Windows.ActiveWindow?.Application is IntroApp;

    [TestMethod]
    public void FirstLogin_WithIntroduce_OpensIntro()
    {
        using var scenario = new DesktopScenario(introduce: true);
        Assert.IsTrue(IntroOpen(scenario));
        Assert.AreEqual(1, scenario.Desktop.Windows.Count);
    }

    [TestMethod]
    public void WithoutIntroduce_NeverOpens()
    {
        using var scenario = new DesktopScenario();
        Assert.AreEqual(0, scenario.Desktop.Windows.Count);
    }

    [TestMethod]
    public void Close_SavesIntroShown()
    {
        using var scenario = new DesktopScenario(introduce: true);
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Enter);
        scenario.Frame();
        Assert.AreEqual(0, scenario.Desktop.Windows.Count);
        Assert.IsTrue(Shown(scenario.Root));
    }

    [TestMethod]
    public void CheckboxKeepShowing_DoesNotSaveFlag()
    {
        using var scenario = new DesktopScenario(introduce: true);
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Space);
        scenario.Key(PhysicalKey.Tab);
        scenario.Key(PhysicalKey.Enter);
        scenario.Frame();
        Assert.AreEqual(0, scenario.Desktop.Windows.Count);
        Assert.IsFalse(Shown(scenario.Root));
    }

    [TestMethod]
    public void SecondLogin_AfterShown_DoesNotOpen()
    {
        string name = $"zehos-intro-{Guid.NewGuid():N}";
        using var first = new DesktopScenario(rootName: name, introduce: true);
        first.Key(PhysicalKey.Tab);
        first.Key(PhysicalKey.Tab);
        first.Key(PhysicalKey.Enter);
        first.Frame();
        // Zweite Anmeldung auf derselben Platte; aufgeraeumt wird nur einmal ueber first.
        var second = new DesktopScenario(rootName: name, introduce: true);
        Assert.AreEqual(0, second.Desktop.Windows.Count);
    }

    [TestMethod]
    public void MenuEntry_OpensIntroAnyTime()
    {
        using var scenario = new DesktopScenario();
        Assert.IsTrue(scenario.Desktop.OpenIntro());
        Assert.IsTrue(IntroOpen(scenario));
    }

    [TestMethod]
    public void Intro_WindowLimitReached_DoesNotThrow_NotifiesOnce()
    {
        using var scenario = new DesktopScenario(introduce: true);
        for (int index = 1; index < Desktop.MaximumWindows; index++) Assert.IsTrue(scenario.Desktop.OpenTerminal());
        scenario.Frame();
        // Die Einfuehrung selbst belegt noch ein Fenster, also ist das Limit mit ihr erreicht.
        Assert.AreEqual(Desktop.MaximumWindows, scenario.Desktop.Windows.Count);
        int before = scenario.Desktop.NoticeCount;
        Assert.IsFalse(scenario.Desktop.OpenIntro());
        Assert.AreEqual(before + 1, scenario.Desktop.NoticeCount);
    }
}
