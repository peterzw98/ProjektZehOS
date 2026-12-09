using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Intro;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class IntroTests
{
    private static bool Shown(string root) => new DesktopPreferences(new FileService(root)).Settings.IntroShown;
    private static bool IntroOpen(DesktopScenario scenario) => scenario.Desktop.Windows.ActiveWindow?.Application is IntroApp;

    [TestMethod]
    public void CloseButton_FitsLabel_With16pxGlyphs()
    {
        // DE: im Gast stand "Schliesse" (160 px fuer 10 Zeichen zu 16 px plus Rand).
        var painter = Golden.Painter();
        var app = new IntroApp(painter, _ => { });
        var (width, height) = IntroApp.PreferredSize(painter);
        app.Draw(new PixelSurface(width, height, new int[width * height]), 0, 0, width, height, true);
        Assert.IsTrue(app.CloseBounds.Width >= "Schliessen".Length * painter.GlyphWidth + 32, $"Breite {app.CloseBounds.Width}");
        Assert.IsTrue(app.CloseBounds.X + app.CloseBounds.Width <= width);
    }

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
        // Die offene Einfuehrung wird nur nach vorn geholt: kein neues Fenster, keine Meldung.
        Assert.IsTrue(scenario.Desktop.OpenIntro());
        Assert.AreEqual(before, scenario.Desktop.NoticeCount);
        Assert.AreEqual(Desktop.MaximumWindows, scenario.Desktop.Windows.Count);
    }

    [TestMethod]
    public void OpenIntro_WhileOpen_ActivatesExisting()
    {
        using var scenario = new DesktopScenario(introduce: true);
        Assert.IsTrue(scenario.Desktop.OpenTerminal());
        Assert.IsFalse(IntroOpen(scenario));
        Assert.IsTrue(scenario.Desktop.OpenIntro());
        Assert.IsTrue(IntroOpen(scenario));
        Assert.AreEqual(2, scenario.Desktop.Windows.Count);
    }

    [DataTestMethod]
    [DataRow(8, 16)]
    [DataRow(16, 32)]
    public void Text_WrapsAtSpaces_AndFitsPreferredSize(int glyphWidth, int glyphHeight)
    {
        var painter = new UiPainter(Golden.Font().Data, glyphWidth, glyphHeight);
        var (width, height) = IntroApp.PreferredSize(painter);
        int columns = (width - 28) / glyphWidth;
        // Kein Umbruch mitten im Wort: Jedes Wort passt in eine Zeile, also bricht nur an Leerzeichen um.
        foreach (string word in IntroApp.Text.Split(' ', '\n')) Assert.IsTrue(word.Length <= columns, word);
        int rows = UiTextBox.WrappedRows(IntroApp.Text, columns);
        // Textfeld (Hoehe minus Titel, Haken- und Knopfzeile) fasst alle Zeilen.
        int row = Math.Max(32, glyphHeight + 12);
        int field = height - Window.TitleHeight - 1 - 24 - 2 * row;
        Assert.IsTrue((field - 12) / glyphHeight >= rows, $"{rows} Zeilen, Feld {field}");
    }
}
