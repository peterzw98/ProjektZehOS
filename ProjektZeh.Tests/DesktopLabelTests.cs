using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit D0: Texte unter dem Zeiger, Meldung beim Fensterlimit, Anheften ueber ToggleShortcut.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopLabelTests
{
    private static Desktop Create(int width = 1024, int height = 768) =>
        new(width, height, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));

    private static (int X, int Y) Middle(UiRect bounds) => (bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);

    [TestMethod]
    public void LabelAt_MenuButton_IsStart()
    {
        var desktop = Create();
        var (x, y) = Middle(desktop.MenuButtonBounds);
        Assert.AreEqual("Start", desktop.LabelAt(x, y));
    }

    [TestMethod]
    public void LabelAt_PinnedFiles_IsDateien()
    {
        var desktop = Create();
        var (x, y) = Middle(desktop.PinnedBounds(0));
        Assert.AreEqual("Dateien", desktop.LabelAt(x, y));
    }

    [TestMethod]
    public void LabelAt_TaskWindow_IsWindowTitle()
    {
        var desktop = Create();
        Assert.IsTrue(desktop.OpenTerminal());
        var (x, y) = Middle(desktop.TaskBounds(0));
        Assert.AreEqual("Terminal 1", desktop.LabelAt(x, y));
    }

    [TestMethod]
    public void LabelAt_Pager2_IsArbeitsflaeche2()
    {
        var desktop = Create();
        var (x, y) = Middle(desktop.PagerBounds(1));
        Assert.AreEqual("Arbeitsfläche 2", desktop.LabelAt(x, y));
    }

    [TestMethod]
    public void LabelAt_Clock_IsGermanLongDate()
    {
        // DesktopScenario: feste Zeit 2. Januar 2026; die Uhr liest das Datum beim ersten Bild.
        using var scenario = new DesktopScenario();
        var (x, y) = Middle(scenario.Desktop.ClockBounds);
        Assert.AreEqual("Freitag, 2. Januar 2026", scenario.Desktop.LabelAt(x, y));
    }

    [TestMethod]
    public void LabelAt_Desktop_IsNull()
    {
        var desktop = Create();
        Assert.IsNull(desktop.LabelAt(500, 300));
        // Leiste zwischen Programmgruppe und Arbeitsflaechen.
        Assert.IsNull(desktop.LabelAt(desktop.PagerBounds(0).X - 4, 768 - 28));
    }

    [TestMethod]
    public void OpenNinthWindow_NotifiesOnce_ForEveryOpener()
    {
        var desktop = Create();
        for (int index = 0; index < Desktop.MaximumWindows; index++) Assert.IsTrue(desktop.OpenTerminal());
        Assert.AreEqual(0, desktop.NoticeCount);
        Func<bool>[] openers = [desktop.OpenTerminal, desktop.OpenFiles, () => desktop.OpenEditor(), () => desktop.OpenSettings(),
            desktop.OpenTaskManager, desktop.OpenPong];
        for (int index = 0; index < openers.Length; index++)
        {
            Assert.IsFalse(openers[index](), $"Oeffner {index}");
            Assert.AreEqual(index + 1, desktop.NoticeCount, $"Oeffner {index}");
            Assert.AreEqual("Es sind schon acht Fenster offen. Bitte zuerst eines schliessen.", desktop.LastNotice);
        }
        Assert.AreEqual(Desktop.MaximumWindows, desktop.Windows.Count);
    }

    [TestMethod]
    public void OpenWindow_TooSmallScreen_NotifiesButTerminalOpens()
    {
        var desktop = Create(640, 480);
        Assert.IsFalse(desktop.OpenFiles());
        Assert.AreEqual(1, desktop.NoticeCount);
        Assert.AreEqual("Der Bildschirm ist fuer weitere Fenster zu klein.", desktop.LastNotice);
        Assert.IsTrue(desktop.OpenTerminal());
        Assert.AreEqual(1, desktop.NoticeCount);
    }

    [TestMethod]
    public void FailedPowerAction_Notifies()
    {
        // Ohne Befehl "reboot" in der Shell scheitert die Energieaktion; die Meldung kommt auch ausserhalb des Startmenues an.
        var desktop = Create();
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.MenuButtonBounds.X + 20, Y: 740, Button: PointerButtons.Left));
        int powerX = (1024 - 600) / 2 + 600 - 24 - 22, powerY = 768 - 56 - 8 - 32;
        desktop.Handle(new(InputEventType.PointerDown, X: powerX, Y: powerY, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: powerX, Y: powerY, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(1, desktop.NoticeCount);
        Assert.AreEqual(desktop.MenuStatus, desktop.LastNotice);
        Assert.AreNotEqual("", desktop.LastNotice);
    }

    [TestMethod]
    public void TogglePinned_StillPinsAndUnpins()
    {
        var desktop = Create();
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        for (int round = 0; round < 2; round++)
        {
            desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
            desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F10));
            desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
            desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
            // Erste Kachel ist das Terminal: erst entfernt, dann wieder angeheftet (hinten angehaengt).
            if (round == 0) CollectionAssert.DoesNotContain(desktop.Preferences.Settings.Shortcuts!, "Terminal");
            else CollectionAssert.AreEqual(new[] { "Dateien", "Texteditor", "Einstellungen", "Terminal" }, desktop.Preferences.Settings.Shortcuts);
        }
        Assert.AreEqual(0, desktop.Windows.Count);
    }

    [TestMethod]
    public void DateWidget_Lines_Unchanged()
    {
        var local = new DateTime(2026, 1, 2, 10, 0, 0);
        Assert.AreEqual("Freitag, 2. Januar 2026", DateWidget.LongDate(local));
        Assert.AreEqual("Donnerstag, 30. September 2027", DateWidget.LongDate(new DateTime(2027, 9, 30)));
        var context = WidgetProbe.Context(new DateTime(2027, 9, 30, 10, 0, 0, DateTimeKind.Utc));
        CollectionAssert.AreEqual(new[] { "Donnerstag, 30. September 2027" }, DateWidget.Lines(new UiPainter(new byte[4096], 8, 16), context));
        CollectionAssert.AreEqual(new[] { "Donnerstag,", "30. September 2027" }, DateWidget.Lines(Golden.Painter(), context));
    }

    [TestMethod]
    public void Handle_KeyDownAndClick_HideTooltip_MoveAndKeyUpDoNot()
    {
        // Plan D: Tooltip.Hide bei jeder Taste und jedem Klick aus Handle, auch bei gesperrtem Bildschirm und im Vollbild.
        var desktop = Create();
        desktop.Handle(new(InputEventType.PointerMove, X: 5, Y: 5));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.F10));
        desktop.Handle(new(InputEventType.PointerUp, X: 5, Y: 5, Button: PointerButtons.Left));
        Assert.AreEqual(0, desktop.Tooltip.HideCount);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F10));
        Assert.AreEqual(1, desktop.Tooltip.HideCount);
        desktop.Handle(new(InputEventType.PointerDown, X: 5, Y: 5, Button: PointerButtons.Left));
        Assert.AreEqual(2, desktop.Tooltip.HideCount);
    }
}
