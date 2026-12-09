using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsAppTests
{
    private static readonly DisplayMode Boot = new(1024, 768);
    private static readonly DisplayMode FullHd = new(1920, 1080);
    private string root = "";
    private DisplayMode actual;
    private int switches;

    [TestInitialize]
    public void Create() { root = Path.Combine(Path.GetTempPath(), "zehos-settings-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TestCleanup]
    public void Remove() { Directory.Delete(root, true); UiPainter.SetTheme(true, 0); }

    private string SettingsFile => Path.Combine(root, "zehos-desktop.conf");

    private (SettingsApp App, DisplaySettings Display) CreateApp()
    {
        actual = Boot;
        var display = new DisplaySettings(Boot, [Boot, FullHd], mode => { switches++; actual = mode; return ResultErr.CreateSuccess(); });
        var app = new SettingsApp(new UiPainter(new byte[4096], 8, 16), new DesktopPreferences(new FileService(root)), display, () => 1000);
        return (app, display);
    }

    private (SettingsApp App, ProjektZeh.Audio.AudioService Audio, DesktopPreferences Preferences) CreateSoundApp(bool device = true)
    {
        var audio = new ProjektZeh.Audio.AudioService(new ProjektZeh.Audio.AudioMixer(), new DesktopSettingsTests.SilentOutput { Available = device });
        if (device) Assert.IsTrue(audio.Start().IsOK());
        var preferences = new DesktopPreferences(new FileService(root));
        var app = new SettingsApp(Golden.Painter(), preferences, null, () => 0, new SettingsServices { Audio = audio }, "ton");
        Assert.AreEqual("ton", app.PageId);
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        return (app, audio, preferences);
    }

    private static void Pointer(SettingsApp app, UiRect bounds, int x)
    {
        int y = bounds.Y + bounds.Height / 2;
        app.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    [TestMethod]
    public void SoundPage_SliderChangesMasterVolume()
    {
        var (app, audio, preferences) = CreateSoundApp();
        var b = app.PageOf<SoundPage>().volume.Bounds;
        Pointer(app, b, b.X + b.Width / 4);
        Assert.IsTrue(audio.Mixer.MasterVolume is > 20 and < 30, $"Lautstaerke {audio.Mixer.MasterVolume}");
        Assert.AreEqual(audio.Mixer.MasterVolume, preferences.Settings.Volume, "Nach dem Loslassen gespeichert.");
        Assert.AreEqual(audio.Mixer.MasterVolume, DesktopSettings.Parse(File.ReadAllText(SettingsFile)).Volume);
    }

    [TestMethod]
    public void SoundPage_MuteTogglesMixer()
    {
        var (app, audio, preferences) = CreateSoundApp();
        var b = app.PageOf<SoundPage>().mute.Bounds;
        Pointer(app, b, b.X + 4);
        Assert.IsTrue(audio.Mixer.Muted);
        Assert.IsTrue(preferences.Settings.Muted);
        Pointer(app, b, b.X + 4);
        Assert.IsFalse(audio.Mixer.Muted);
        Assert.IsFalse(preferences.Settings.Muted);
    }

    [TestMethod]
    public void SoundPage_WithoutDevice_DisablesControls()
    {
        var (app, audio, _) = CreateSoundApp(false);
        Assert.IsFalse(app.PageOf<SoundPage>().volume.Enabled || app.PageOf<SoundPage>().mute.Enabled || app.PageOf<SoundPage>().testTone.Enabled);
        var b = app.PageOf<SoundPage>().volume.Bounds;
        Pointer(app, b, b.X + b.Width / 2);
        Assert.AreEqual(80, audio.Mixer.MasterVolume);
    }

    [TestMethod]
    public void SoundPage_ListsStreamOwnersOnce()
    {
        var (app, audio, prefs) = CreateSoundApp();
        var first = audio.Mixer.Open(7, "ClassiCube")!;
        var second = audio.Mixer.Open(7, "ClassiCube")!;
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        Assert.IsTrue(app.PageOf<SoundPage>().ownerVolumes[0].Enabled);
        Assert.IsFalse(app.PageOf<SoundPage>().ownerVolumes[1].Enabled, "Zwei Straeme desselben Besitzers sind eine Zeile.");
        var b = app.PageOf<SoundPage>().ownerVolumes[0].Bounds;
        Pointer(app, b, b.X);
        Assert.AreEqual(0, first.Volume);
        Assert.AreEqual(0, second.Volume);
        Assert.AreEqual(80, audio.Mixer.MasterVolume, "Programmwerte beruehren die Gesamtlautstaerke nicht.");
        Assert.AreEqual(80, prefs.Settings.Volume);
    }

    [TestMethod]
    public void SoundPage_TestToneOwnerNotListed()
    {
        var (app, audio, _) = CreateSoundApp();
        Assert.IsTrue(audio.PlayTestTone().IsOK());
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        Assert.IsFalse(app.PageOf<SoundPage>().ownerVolumes[0].Enabled);
    }

    [TestMethod]
    public void SoundPage_AllControlsAboveStatusLine_At16x32()
    {
        var (app, audio, _) = CreateSoundApp();
        for (int owner = 1; owner <= 7; owner++) audio.Mixer.Open(owner, "Programm" + owner);
        foreach (var (w, h) in new[] { (1000, 607), (1024, 655), (800, 607) })
        {
            app.Draw(new PixelSurface(w, h, new int[w * h]), 0, 0, w, h, true);
            if (w == 1000) Golden.Check("einstellungen-ton", w, h, new PixelSurfaceCapture(app, w, h).Pixels);
            foreach (var b in app.PageOf<SoundPage>().ControlBounds())
            {
                Assert.IsTrue(b.X >= 0 && b.X + b.Width <= w, $"{w}x{h}: {b} ragt seitlich heraus.");
                Assert.IsTrue(b.Y >= 0 && b.Y + b.Height <= app.StatusTop, $"{w}x{h}: {b} nicht ueber der Statuszeile ({app.StatusTop}).");
            }
        }
    }

    private sealed class PixelSurfaceCapture
    {
        public int[] Pixels { get; }
        public PixelSurfaceCapture(SettingsApp app, int w, int h) { Pixels = new int[w * h]; app.Draw(new PixelSurface(w, h, Pixels), 0, 0, w, h, true); }
    }

    private static void Press(SettingsApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    private static void PressShiftTab(SettingsApp app)
    {
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        Press(app, PhysicalKey.Tab);
        app.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
    }

    // Seitenleiste -> Aufloesungsliste, Full HD waehlen -> Uebernehmen; der Fokus bleibt auf "Uebernehmen".
    private static void SwitchToFullHd(SettingsApp app)
    {
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Down);
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Enter);
    }

    [TestMethod]
    public void KeepConfirmsPendingModeAndSavesResolution()
    {
        var (app, display) = CreateApp();
        SwitchToFullHd(app);
        Assert.IsTrue(display.Pending);
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Enter);
        Assert.IsFalse(display.Pending);
        Assert.AreEqual(FullHd, display.Current);
        string saved = File.ReadAllText(SettingsFile);
        StringAssert.Contains(saved, "width=1920");
        StringAssert.Contains(saved, "height=1080");
        StringAssert.Contains(saved, "displayConfirmed=True");
    }

    [TestMethod]
    public void RevertRestoresPreviousModeWhileSwitchIsPending()
    {
        var (app, display) = CreateApp();
        SwitchToFullHd(app);
        // Uebernehmen -> Beibehalten -> Zuruecknehmen.
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Enter);
        Assert.IsFalse(display.Pending);
        Assert.AreEqual(Boot, display.Current);
        Assert.AreEqual(Boot, actual);
        Assert.IsFalse(File.Exists(SettingsFile) && File.ReadAllText(SettingsFile).Contains("width=", StringComparison.Ordinal));
    }

    [TestMethod]
    public void KeepAndRevertAreSkippedWithoutPendingSwitch()
    {
        var (app, _) = CreateApp();
        // Ohne Wartezeit fuehrt Tab von "Uebernehmen" zurueck zur Seitenleiste, nicht zu "Beibehalten".
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Down);
        Assert.AreEqual("personalisierung", app.PageId);
    }

    [TestMethod]
    public void ModeListIgnoresInputWhileSwitchAwaitsConfirmation()
    {
        var (app, display) = CreateApp();
        SwitchToFullHd(app);
        // Rueckwaerts ueberspringt der Fokus die gesperrte Liste; Pfeil hoch trifft die Seitenleiste auf ihrer ersten Seite.
        PressShiftTab(app);
        Press(app, PhysicalKey.Up);
        Press(app, PhysicalKey.Tab);
        Press(app, PhysicalKey.Enter);
        Assert.IsFalse(display.Pending);
        // Erneutes Uebernehmen nutzt die unveraenderte Auswahl und loest keinen zweiten Wechsel aus.
        PressShiftTab(app);
        Press(app, PhysicalKey.Enter);
        Assert.AreEqual(FullHd, display.Current);
        Assert.IsFalse(display.Pending);
        Assert.AreEqual(1, switches);
    }

    private static KontoDienst Konto() => new(() => "anna", () => "/home/anna", false,
        (_, _) => () => () => ResultErr.CreateSuccess(), (_, _) => () => () => ResultErr.CreateSuccess(),
        _ => ResultErr.CreateSuccess(), () => null, () => { });

    [TestMethod]
    public void Settings_PageOrder_MatchesContract()
    {
        var (app, _) = CreateApp();
        CollectionAssert.AreEqual(new[] { "system", "konto", "anzeige", "personalisierung", "bedienhilfen", "desktop", "ton",
            "netzwerk", "zeit", "speicher", "updates", "benutzer", "anmeldung", "kuerzel" }, app.AllIds());
    }

    [TestMethod]
    public void Settings_HiddenPages_NotInSidebar()
    {
        var (app, _) = CreateApp();
        CollectionAssert.AreEqual(new[] { "anzeige", "personalisierung", "bedienhilfen", "ton", "kuerzel" }, app.SidebarIds(), "Ohne Konto und ohne Administrator nur diese Seiten (Tastenkuerzel braucht keinen Dienst).");
        var withKonto = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, new SettingsServices { Konto = Konto() });
        CollectionAssert.AreEqual(new[] { "konto", "anzeige", "personalisierung", "bedienhilfen", "ton", "kuerzel" }, withKonto.SidebarIds());
    }

    [TestMethod]
    public void Settings_DefaultPage_IsAnzeige()
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, new SettingsServices { Konto = Konto() });
        Assert.AreEqual("anzeige", app.PageId, "Konto steht zuerst in der Leiste, geoeffnet wird trotzdem Anzeige.");
        Assert.AreEqual("ton", new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, page: "ton").PageId);
        Assert.AreEqual("anzeige", new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, page: "system").PageId,
            "Eine unsichtbare Startseite faellt auf Anzeige zurueck.");
    }

    [TestMethod]
    public void Settings_Select_UnknownId_KeepsPage()
    {
        var (app, _) = CreateApp();
        app.Select("ton");
        app.Select("gibtsnicht");
        Assert.AreEqual("ton", app.PageId);
        app.Select("benutzer");
        Assert.AreEqual("ton", app.PageId, "Unsichtbare Seiten lassen sich nicht waehlen.");
    }

    [TestMethod]
    public void Settings_TabOrder_SidebarThenActivePageOnly()
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, new SettingsServices { Konto = Konto() }, "personalisierung");
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        var own = app.PageOf<PersonalizationPage>().Controls;
        var others = new System.Collections.Generic.List<UiControl>();
        others.AddRange(app.PageOf<KontoPage>().Controls);
        others.AddRange(app.PageOf<SoundPage>().Controls);
        others.AddRange(app.PageOf<DisplayPage>().Controls);
        var seen = new System.Collections.Generic.HashSet<UiControl>();
        int sidebar = 0;
        for (int step = 0; step < 2 * own.Count + 4; step++)
        {
            Press(app, PhysicalKey.Tab);
            Assert.IsFalse(others.Exists(control => control.Focused), $"Tab {step + 1} erreicht ein Steuerelement einer anderen Seite.");
            var focused = System.Linq.Enumerable.FirstOrDefault(own, control => control.Focused);
            if (focused == null) sidebar++;
            else seen.Add(focused);
        }
        Assert.AreEqual(own.Count, seen.Count, "Alle Steuerelemente der Seite sind per Tab erreichbar.");
        Assert.IsTrue(sidebar >= 1, "Tab kehrt zur Seitenleiste zurueck.");
        Assert.AreEqual("personalisierung", app.PageId);
    }

    [TestMethod]
    public void Settings_Sidebar_LastEntryReachableAt1024x655()
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, new SettingsServices { Konto = Konto() });
        var surface = new PixelSurface(1024, 655, new int[1024 * 655]);
        app.Draw(surface, 0, 0, 1024, 655, true);
        var ids = app.SidebarIds();
        for (int step = 0; step < ids.Length; step++) Press(app, PhysicalKey.Down);
        app.Draw(surface, 0, 0, 1024, 655, true);
        Assert.AreEqual(ids[^1], app.PageId, "Pfeil nach unten erreicht den letzten Eintrag.");
        Press(app, PhysicalKey.Home);
        for (int step = 0; step < ids.Length; step++) Press(app, PhysicalKey.Up);
        Assert.AreEqual(ids[0], app.PageId, "Pfeil nach oben erreicht den ersten Eintrag.");
    }
}
