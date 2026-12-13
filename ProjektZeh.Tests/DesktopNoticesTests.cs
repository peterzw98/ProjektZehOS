using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit D7: Meldungen und Verlauf; D4-P3: Ueberlagerungen und Tonfeld.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopNoticesTests
{
    private static DateTime now = DesktopScenario.FixedUtc;

    private static DesktopNotices Create() => new(Golden.Painter(), () => now);

    [TestMethod]
    public void Lines_BreakAtSpaces_LongWordCut()
    {
        // DE: im Gast brach "Es sind schon acht Fenster offen ..." mitten im Wort um ("Fe|nster").
        CollectionAssert.AreEqual(new[] { "Es sind schon acht", "Fenster offen. Bitte", "zuerst eines", "schliessen." },
            DesktopNotices.Lines("Es sind schon acht Fenster offen. Bitte zuerst eines schliessen.", 21));
        CollectionAssert.AreEqual(new[] { "abcdef", "gh ij" }, DesktopNotices.Lines("abcdefgh ij", 6));
        CollectionAssert.AreEqual(new[] { "" }, DesktopNotices.Lines("", 6));
    }

    [TestMethod]
    public void History_LongEntry_WrapsIntoSecondRow()
    {
        // DE: im Gast stand im Verlauf nur "Netzwerk: Verbu"; 16 Zeichen je Zeile bei 16-px-Glyphen.
        var painter = Golden.Painter();
        var notices = Create();
        notices.Add("Netzwerk: Verbunden, IPv4 10.0.2.15", false);
        notices.ToggleHistory();
        const int width = 1024, height = 768;
        var pixels = new int[width * height];
        var clock = new UiRect(900, 720, 100, 40);
        notices.Draw(new PixelSurface(width, height, pixels), width, height, clock);
        // Kasten (Pixel != 0) reicht bis clock.Y - 8; 15 Zeichen je Zeile, also drei Zeilen: 3 * 32 + 6 + 2 * 12 hoch, eine Zeile waere 62.
        int x = width - 360 - 16 + 20, top = clock.Y - 8;
        while (top > 0 && pixels[(top - 1) * width + x] != 0) top--;
        Assert.AreEqual(3 * painter.GlyphHeight + 6 + 24, clock.Y - 8 - top);
    }

    [TestMethod]
    public void Add_ShowsImmediately_HidesAfter5s()
    {
        var notices = Create();
        notices.Add("A", false);
        Assert.IsTrue(notices.Update(100));
        Assert.AreEqual("A", notices.Current);
        Assert.IsFalse(notices.Update(100 + DesktopNotices.ShowMilliseconds - 1));
        Assert.IsTrue(notices.Update(100 + DesktopNotices.ShowMilliseconds));
        Assert.IsNull(notices.Current);
    }

    [TestMethod]
    public void Add_Two_SecondFollowsFirst()
    {
        var notices = Create();
        notices.Add("A", false);
        notices.Add("B", true);
        notices.Update(0);
        Assert.AreEqual("A", notices.Current);
        Assert.IsTrue(notices.Update(5000));
        Assert.AreEqual("B", notices.Current);
        Assert.IsTrue(notices.Update(10000));
        Assert.IsNull(notices.Current);
    }

    [TestMethod]
    public void Add_SameTextTwice_OnlyOnce()
    {
        var notices = Create();
        notices.Add("A", false);
        notices.Add("A", false);
        Assert.AreEqual(1, notices.History.Count);
        notices.Update(0);
        Assert.IsTrue(notices.Update(5000));
        Assert.IsNull(notices.Current);
    }

    [TestMethod]
    public void Add_NinthQueued_DropsOldestQueued()
    {
        var notices = Create();
        for (int index = 0; index <= DesktopNotices.MaximumQueued + 1; index++) notices.Add("N" + index, false);
        notices.Update(0);
        Assert.AreEqual("N0", notices.Current);
        notices.Update(5000);
        Assert.AreEqual("N2", notices.Current, "N1 war die aelteste wartende und fiel weg");
    }

    [TestMethod]
    public void History_KeepsLastTen_NewestFirst()
    {
        var notices = Create();
        for (int index = 0; index < 12; index++) notices.Add("N" + index, false);
        Assert.AreEqual(DesktopNotices.MaximumHistory, notices.History.Count);
        Assert.AreEqual("N11", notices.History[0].Text);
        Assert.AreEqual("N2", notices.History[9].Text);
        Assert.AreEqual("04:04", notices.History[0].Time, "UTC 03:04 ist Ortszeit 04:04 (MEZ)");
    }

    [TestMethod]
    public void Text_LongerThan120_Truncated()
    {
        var notices = Create();
        notices.Add(new string('x', 300), false);
        Assert.AreEqual(DesktopNotices.MaximumLength, notices.History[0].Text.Length);
    }

    private static Desktop Create(Func<NetworkStatus> network) =>
        new(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"), getNetwork: network, getUtcNow: () => now);

    [TestMethod]
    public void NetworkLost_Notifies_AndFirstSampleDoesNot()
    {
        var status = new NetworkStatus(true, true, "10.0.2.15");
        var desktop = Create(() => status);
        desktop.Update(0);
        Assert.AreEqual(0, desktop.NoticeCount);
        status = new(true, false, null);
        desktop.Update(500);
        Assert.AreEqual("Netzwerk: Keine Verbindung", desktop.LastNotice);
        status = new(true, true, "10.0.2.15");
        desktop.Update(1000);
        Assert.AreEqual("Netzwerk: Verbunden, IPv4 10.0.2.15", desktop.LastNotice);
        Assert.AreEqual(2, desktop.NoticeCount);
    }

    private static void Click(Desktop desktop, int x, int y, PointerButtons button = PointerButtons.Left)
    {
        desktop.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: button));
        desktop.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: button));
    }

    [TestMethod]
    public void ClockClick_TogglesHistory_EscapeAndOutsideClose()
    {
        var desktop = Create(() => default);
        desktop.Notify("A");
        var clock = desktop.ClockBounds;
        Click(desktop, clock.X + 4, clock.Y + 4);
        Assert.IsTrue(desktop.HistoryOpen);
        Click(desktop, clock.X + 4, clock.Y + 4);
        Assert.IsFalse(desktop.HistoryOpen);
        Click(desktop, clock.X + 4, clock.Y + 4);
        Click(desktop, 300, 300);
        Assert.IsFalse(desktop.HistoryOpen);
        Click(desktop, clock.X + 4, clock.Y + 4);
        Assert.IsTrue(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
        Assert.IsFalse(desktop.HistoryOpen);
    }

    [TestMethod]
    public void Logout_ClearsHistory()
    {
        using var scenario = new DesktopScenario(withLogin: true);
        scenario.Identity!.Login("u1", "admin", true, "/home/admin");
        scenario.Frame();
        scenario.Desktop.Notify("A");
        Assert.AreEqual(1, scenario.Desktop.Notices.History.Count);
        scenario.Identity.Logout();
        scenario.Frame();
        Assert.AreEqual(0, scenario.Desktop.Notices.History.Count);
        Assert.IsNull(scenario.Desktop.Notices.Current);
    }

    [TestMethod]
    public void Fullscreen_ClosesContextMenuAndHistory()
    {
        using var scenario = new DesktopScenario();
        var app = (ProjektZeh.Apps.Native.NativeWindowApp)new ProjektZeh.Apps.Native.NativeWindowHost().Open("Probe", 4, 2, new NullSink())!;
        Assert.AreEqual(-11L, app.Present(new uint[8], 4, 2, false, null));
        var window = new Window("Probe", 20, 30, 300, 200, app);
        scenario.Desktop.Windows.Add(window);
        scenario.Frame();
        scenario.RightClick(300, 300);
        Assert.IsTrue(scenario.Desktop.ContextOpen);
        scenario.Desktop.Notices.ToggleHistory();
        Assert.IsTrue(scenario.Desktop.HistoryOpen);
        Assert.AreEqual(0L, app.Present(new uint[8], 4, 2, false, null));
        Assert.IsTrue(app.SetFullscreen(true));
        scenario.Frame();
        Assert.IsNotNull(scenario.Desktop.Windows.FullscreenWindow);
        Assert.IsFalse(scenario.Desktop.ContextOpen);
        Assert.IsFalse(scenario.Desktop.HistoryOpen);
    }

    [TestMethod]
    public void Add_SameTextAfterExpiry_ShownAgain()
    {
        var notices = Create();
        notices.Add("A", true);
        notices.Update(0);
        Assert.IsTrue(notices.Update(DesktopNotices.ShowMilliseconds));
        notices.Add("A", true);
        Assert.IsTrue(notices.Update(DesktopNotices.ShowMilliseconds + 1));
        Assert.AreEqual("A", notices.Current);
    }

    private sealed class NullSink : ProjektZeh.Processes.Syscalls.IZehosWindowSink
    {
        public void Event(int type, int code, int x, int y) { }
        public void Closed() { }
        public void PresentReady() { }
    }

    [TestMethod]
    public void Update_ReturnsTrueOnlyOnChange()
    {
        var notices = Create();
        Assert.IsFalse(notices.Update(0));
        notices.Add("A", false);
        Assert.IsTrue(notices.Update(10));
        Assert.IsFalse(notices.Update(20));
    }

    [TestMethod]
    public void RightClick_ClosesVolumeField_AndKeepsContextMenuClosedOnWindow()
    {
        var audio = new ProjektZeh.Audio.AudioService(new ProjektZeh.Audio.AudioMixer(), new DesktopSettingsTests.SilentOutput { Available = true });
        Assert.IsTrue(audio.Start().IsOK());
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"), audio: audio);
        desktop.OpenTerminal();
        Click(desktop, desktop.SpeakerBounds.X + 10, 750);
        Assert.IsTrue(desktop.VolumeOpen);
        var window = desktop.Windows.ActiveWindow!;
        Click(desktop, window.X + 20, window.Y + 60, PointerButtons.Right);
        Assert.IsFalse(desktop.VolumeOpen, "Rechtsklick ins Fenster");
        Click(desktop, desktop.SpeakerBounds.X + 10, 750);
        Click(desktop, 1000, 5, PointerButtons.Right);
        Assert.IsFalse(desktop.VolumeOpen, "Rechtsklick auf die Flaeche");
        Assert.IsTrue(desktop.ContextOpen);
        Click(desktop, 5, 5);
        Click(desktop, desktop.SpeakerBounds.X + 10, 750);
        var field = desktop.VolumeBounds;
        int volume = desktop.Preferences.Settings.Volume;
        Click(desktop, field.X + field.Width - 30, field.Y + 52, PointerButtons.Right);
        Assert.IsFalse(desktop.VolumeOpen, "Rechtsklick ins Tonfeld");
        Assert.AreEqual(volume, desktop.Preferences.Settings.Volume, "Rechtsklick verstellt nichts");
    }

    [TestMethod]
    public void ProgramEndedByMemory_NotifiesOnce()
    {
        _ = ProjektZeh.Processes.LinuxMemoryNotice.TakeEnded();
        var desktop = Create(() => new NetworkStatus(true, true, "10.0.2.15"));
        desktop.Update(0);
        Assert.AreEqual(0, desktop.NoticeCount);
        ProjektZeh.Processes.LinuxMemoryNotice.ReportEnded();
        ProjektZeh.Processes.LinuxMemoryNotice.ReportEnded(); // zwei Enden vor dem Abholen: eine Meldung
        desktop.Update(500);
        Assert.AreEqual(ProjektZeh.Processes.LinuxMemoryNotice.EndedText, desktop.LastNotice);
        desktop.Update(1000);
        Assert.AreEqual(1, desktop.NoticeCount);
        Assert.IsTrue(ProjektZeh.Processes.LinuxMemoryNotice.EndedText.Length <= DesktopNotices.MaximumLength);
    }
}
