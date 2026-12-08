using System;
using System.IO;
using ProjektZeh.Apps;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Apps.TaskManager;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DesktopRedesignTests
{
    private string directory = "";

    [TestInitialize]
    public void Create()
    {
        directory = Path.Combine(Path.GetTempPath(), "zehos-redesign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Remove()
    {
        Directory.Delete(directory, true);
        UiPainter.SetTheme(true, 0);
    }

    private Desktop CreateDesktop(int width = 1920, int height = 1080, DisplaySettings? display = null, TaskManagerSection[]? sections = null) =>
        new(width, height, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(directory), display, sections);

    private static void Click(Desktop desktop, int x, int y)
    {
        desktop.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    [TestMethod]
    public void NetworkTrayShiftsPagerAndFlyoutShowsAddressUntilNextClick()
    {
        var font = new byte[4096];
        for (int character = 0; character < 256; character++)
            Array.Fill(font, (byte)character, character * 16, 16);
        var desktop = new Desktop(1920, 1080, font, 8, 16, () => new ShellService(), () => new FileService(directory),
            getNetwork: () => new NetworkStatus(true, true, "10.0.2.15"));
        desktop.Update(500);
        Click(desktop, desktop.PagerBounds(1).X + 10, 1050);
        Assert.AreEqual(1, desktop.Windows.CurrentWorkspace);
        var plain = CreateDesktop();
        Click(plain, plain.PagerBounds(1).X + 10, 1050);
        Assert.AreEqual(1, plain.Windows.CurrentWorkspace);

        var pixels = new int[1920 * 1080];
        var surface = new PixelSurface(1920, 1080, pixels);
        desktop.Render(surface, 500, 0, 0, PointerButtons.None);
        int closed = pixels[910 * 1920 + 1700];
        Click(desktop, desktop.TrayBounds.X + 10, 1050);
        desktop.Render(surface, 500, 0, 0, PointerButtons.None);
        Assert.AreNotEqual(closed, pixels[910 * 1920 + 1700]);
        // Der Testfont kodiert jedes Zeichen als Bitmuster; so pruefen wir die sichtbare Adresse ohne Test-API.
        string expected = "IPv4 10.0.2.15";
        for (int index = 0; index < expected.Length; index++)
        {
            int character = 0;
            for (int bit = 0; bit < 8; bit++)
                if (pixels[968 * 1920 + 1540 + index * 8 + bit] == UiPainter.Foreground) character |= 128 >> bit;
            Assert.AreEqual((int)expected[index], character);
        }
        Click(desktop, desktop.TrayBounds.X + 10, 1050);
        desktop.Render(surface, 500, 0, 0, PointerButtons.None);
        Assert.AreEqual(closed, pixels[910 * 1920 + 1700]);
        Click(desktop, desktop.TrayBounds.X + 10, 1050);
        Click(desktop, 1000, 700);
        desktop.Render(surface, 500, 0, 0, PointerButtons.None);
        Assert.AreEqual(closed, pixels[910 * 1920 + 1700]);
    }

    [TestMethod]
    public void NetworkStateIsSampledAtMostEveryHalfSecond()
    {
        int reads = 0;
        var desktop = new Desktop(1920, 1080, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(directory),
            getNetwork: () => { reads++; return new(true, true, null); });
        desktop.Update(0);
        int initial = reads;
        desktop.Update(100);
        desktop.Update(499);
        Assert.AreEqual(initial, reads);
        desktop.Update(500);
        Assert.AreEqual(initial + 1, reads);
    }

    [TestMethod]
    public void CapturedPointerReachesAppEvenOverNetworkTray()
    {
        var desktop = new Desktop(1920, 1080, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(directory),
            getNetwork: () => new(true, true, "10.0.2.15"));
        var app = new CapturingApp();
        desktop.Windows.Add(new Window("Capture", 10, 10, 400, 300, app));
        Click(desktop, desktop.TrayBounds.X + 10, 1050);
        Assert.AreEqual(1, app.PointerDowns);
    }

    private sealed class CapturingApp : IApplication
    {
        public int PointerDowns;
        public bool CapturesPointer => true;
        public void Start() { }
        public void Handle(InputEvent value) { if (value.Type == InputEventType.PointerDown) PointerDowns++; }
        public void Update(long milliseconds) { }
        public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) { }
        public void Close() { }
    }

    [TestMethod]
    public void MenuDoubleClick_StartsSelectedOnce_AndPinnedStarterOpensSettingsOnlyOnce()
    {
        var desktop = CreateDesktop();
        desktop.Update(1000);
        Click(desktop, desktop.MenuButtonBounds.X + 20, 1060);
        var surface = new PixelSurface(1920, 1080, new int[1920 * 1080]);
        desktop.Render(surface, 1000, 0, 0, PointerButtons.None);
        // Zweite Kachel (Dateien): erst markieren, dann innerhalb der Doppelklickfrist erneut klicken.
        // Menue mittig 600 x 640 ueber der Leiste, Suche +24/+40, Ueberschrift +20/+16+8, Kachel 104 x 92 mit 4 px Rand.
        int rowY = 1080 - Desktop.BarHeight - 8 - 640 + 24 + 40 + 20 + 16 + 8 + 4 + 46;
        int tileX = (1920 - 600) / 2 + 24 + 4 + 104 + 52;
        Click(desktop, tileX, rowY);
        Assert.AreEqual(0, desktop.Windows.Count);
        desktop.Update(1200);
        Click(desktop, tileX, rowY);
        Assert.AreEqual(1, desktop.Windows.Count);
        Assert.AreEqual("Dateien", desktop.Windows.ActiveWindow!.Title);

        Click(desktop, desktop.PinnedBounds(2).X + 20, 1060);
        Click(desktop, desktop.PinnedBounds(2).X + 20, 1060);
        Assert.AreEqual(2, desktop.Windows.Count);
        Assert.IsInstanceOfType<SettingsApp>(desktop.Windows.ActiveWindow!.Application);
    }

    [TestMethod]
    public void Settings_ThemeAndWallpaper_ApplyImmediatelyAndPersist()
    {
        var desktop = CreateDesktop();
        Assert.IsTrue(desktop.OpenSettings());
        var settings = (SettingsApp)desktop.Windows.ActiveWindow!.Application;
        settings.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        Assert.AreEqual(SettingsApp.PersonalizationPage, settings.Page);
        var surface = new PixelSurface(1920, 1080, new int[1920 * 1080]);
        desktop.Render(surface, 0, 0, 0, PointerButtons.None);
        int before = UiPainter.Background;
        // Schaltflaeche "Hell" liegt rechts der Seitenleiste unter Titel und Abschnittsueberschrift.
        var window = desktop.Windows.ActiveWindow!;
        int lightX = window.ContentX + 320 + 24 + 20, lightY = window.ContentY + 20 + 16 + 24 + 24 + 10;
        Click(desktop, lightX, lightY);
        Assert.IsFalse(desktop.Preferences.Settings.Dark);
        Assert.AreNotEqual(before, UiPainter.Background);
        Assert.IsFalse(desktop.Preferences.StatusIsError, desktop.Preferences.Status);
        Assert.IsFalse(new DesktopPreferences(new FileService(directory)).Settings.Dark);
    }

    [TestMethod]
    public void PointerOnlyMove_RestoresSceneUnderOldPointer_WithoutRedrawingScene()
    {
        var desktop = CreateDesktop(1024, 768);
        var pixels = new int[1024 * 768];
        var surface = new PixelSurface(1024, 768, pixels);
        Assert.IsNull(desktop.Render(surface, 0, 2000, 2000, PointerButtons.None), "Das erste Bild ist immer vollstaendig.");
        var clean = (int[])pixels.Clone();
        desktop.Handle(new(InputEventType.PointerMove, X: 400, Y: 300));
        Assert.AreEqual((2000, 2000), desktop.Render(surface, 10, 400, 300, PointerButtons.None));
        Assert.AreEqual(-1, pixels[300 * 1024 + 400]);
        // Fremde Pixel ausserhalb des Zeigers bleiben unberuehrt, weil die Szene nicht neu gezeichnet wird.
        pixels[10 * 1024 + 10] = 12345;
        desktop.Handle(new(InputEventType.PointerMove, X: 600, Y: 500));
        Assert.AreEqual((400, 300), desktop.Render(surface, 20, 600, 500, PointerButtons.None));
        Assert.AreEqual(12345, pixels[10 * 1024 + 10]);
        for (int row = 300; row < 300 + Desktop.PointerHeight; row++)
            for (int column = 400; column < 400 + Desktop.PointerWidth; column++)
                Assert.AreEqual(clean[row * 1024 + column], pixels[row * 1024 + column]);
        // Nur alte und neue Zeigerflaeche duerfen sich gegenueber der Szene unterscheiden; nur diese werden ausgegeben.
        for (int index = 0; index < pixels.Length; index++)
        {
            int column = index % 1024, row = index / 1024;
            bool inPointer = column >= 600 && column < 600 + Desktop.PointerWidth && row >= 500 && row < 500 + Desktop.PointerHeight;
            if (!inPointer && index != 10 * 1024 + 10) Assert.AreEqual(clean[index], pixels[index]);
        }
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        Assert.IsNull(desktop.Render(surface, 30, 600, 500, PointerButtons.None));
        Assert.AreEqual(clean[10 * 1024 + 10], pixels[10 * 1024 + 10]);
        Assert.IsNull(desktop.Render(new PixelSurface(1024, 768, new int[1024 * 768]), 40, 600, 500, PointerButtons.None),
            "Eine ersetzte Zeichenflaeche erfordert ein vollstaendiges Bild.");
    }

    [TestMethod]
    public void Settings_InvalidImage_KeepsPreviousWallpaperAndReportsError()
    {
        File.WriteAllText(Path.Combine(directory, "kaputt.bmp"), "kein Bild");
        var preferences = new DesktopPreferences(new FileService(directory));
        preferences.Apply(preferences.Settings with { Wallpaper = 2 });
        int revision = preferences.Revision;
        Assert.IsFalse(preferences.UseImage("kaputt.bmp").IsOK());
        Assert.AreEqual(2, preferences.Settings.Wallpaper);
        Assert.AreEqual(revision, preferences.Revision);
        Assert.IsTrue(preferences.StatusIsError);
        Assert.IsFalse(preferences.UseImage("fehlt.bmp").IsOK());
        Assert.AreEqual(2, preferences.Settings.Wallpaper);
    }

    [TestMethod]
    public void Settings_SingleDriverMode_OffersNoRuntimeSwitch()
    {
        var mode = new DisplayMode(1920, 1080);
        var display = new DisplaySettings(mode, [mode], _ => ResultErr.CreateSuccess());
        Assert.IsFalse(display.CanSwitch);
        Assert.IsTrue(display.Apply(mode, 0).IsOK());
        Assert.IsFalse(display.Pending);
        var multi = new DisplaySettings(mode, [mode, new(1280, 720)], _ => ResultErr.CreateSuccess());
        Assert.IsTrue(multi.CanSwitch);
        multi.Apply(new(1280, 720), 1000);
        Assert.AreEqual(15L, multi.SecondsLeft(1000));
        Assert.AreEqual(1L, multi.SecondsLeft(15999));
    }

    [TestMethod]
    public void TaskManager_ShowsAdditionalSections_AndCloseKeepsEditorQuestion()
    {
        int reads = 0;
        var desktop = CreateDesktop(sections: [new("Netzwerk", () => { reads++; return ["Adapter: test0"]; })]);
        Assert.IsTrue(desktop.OpenEditor());
        var editorWindow = desktop.Windows.ActiveWindow!;
        var editor = (TextEditorApp)editorWindow.Application;
        for (int tab = 0; tab < 4; tab++) desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.IsTrue(editor.IsDirty);
        Assert.IsTrue(desktop.OpenTaskManager());
        var manager = (TaskManagerApp)desktop.Windows.ActiveWindow!.Application;
        manager.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        manager.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        Assert.AreEqual(2, manager.Section);
        Assert.AreEqual("Adapter: test0", manager.Lines[0]);
        Assert.AreEqual(1, reads);
        Assert.IsTrue(desktop.OpenTaskManager());
        Assert.AreEqual(2, desktop.Windows.Count);

        desktop.Windows.RequestClose(editorWindow);
        Assert.AreEqual(2, desktop.Windows.Count);
        Assert.IsTrue(editor.CloseConfirmationVisible);
    }

    [TestMethod]
    public void Wallpaper_BuiltInsFillWholeBuffer_AndResizeKeepsWindows()
    {
        var pixels = new int[320 * 180];
        for (int variant = 0; variant < WallpaperImage.BuiltInNames.Length; variant++)
        {
            Array.Clear(pixels);
            WallpaperImage.Create(pixels, 320, 180, variant, variant % 2 == 0, UiPainter.Accent);
            Assert.IsFalse(Array.Exists(pixels, value => value == 0), $"Motiv {variant} laesst Pixel leer.");
        }
        Assert.ThrowsException<ArgumentException>(() => WallpaperImage.Create(new int[10], 320, 180, 0, true, 0));
        var desktop = CreateDesktop();
        desktop.OpenSettings();
        desktop.Resize(1024, 768);
        var window = desktop.Windows.ActiveWindow!;
        Assert.IsTrue(window.X + window.Width <= 1024 && window.Y + window.Height <= 768 - Desktop.BarHeight);
        var surface = new PixelSurface(1024, 768, new int[1024 * 768]);
        desktop.Render(surface, 0, 0, 0, PointerButtons.None);
    }

    private (Desktop Desktop, ProjektZeh.Audio.AudioService Audio) CreateAudioDesktop(bool device = true, int glyphWidth = 8, int glyphHeight = 16, bool network = false)
    {
        var audio = new ProjektZeh.Audio.AudioService(new ProjektZeh.Audio.AudioMixer(), new DesktopSettingsTests.SilentOutput { Available = device });
        if (device) Assert.IsTrue(audio.Start().IsOK());
        return (new Desktop(1920, 1080, new byte[4096], glyphWidth, glyphHeight, () => new ShellService(), () => new FileService(directory), audio: audio, getNetwork: network ? () => new NetworkStatus(true, true, "10.0.2.15") : null), audio);
    }

    private static void OpenVolume(Desktop desktop) => Click(desktop, desktop.SpeakerBounds.X + 10, 1050);

    [TestMethod]
    public void Taskbar_HidesSpeakerWithoutDevice()
    {
        var (desktop, _) = CreateAudioDesktop(false);
        Assert.AreEqual(0, desktop.SpeakerBounds.Width + 4);
        var plain = CreateDesktop();
        Assert.AreEqual(plain.PagerBounds(0).X, desktop.PagerBounds(0).X);
        var (withDevice, _) = CreateAudioDesktop();
        Assert.IsTrue(withDevice.PagerBounds(0).X < plain.PagerBounds(0).X);
    }

    [TestMethod]
    public void Taskbar_SpeakerClick_OpensVolumePopup()
    {
        var (desktop, _) = CreateAudioDesktop();
        var pixels = new int[1920 * 1080];
        var surface = new PixelSurface(1920, 1080, pixels);
        desktop.Render(surface, 0, 0, 0, PointerButtons.None);
        int closed = pixels[(1080 - Desktop.BarHeight - 60) * 1920 + 1700];
        OpenVolume(desktop);
        desktop.Render(surface, 0, 0, 0, PointerButtons.None);
        Assert.AreNotEqual(closed, pixels[(1080 - Desktop.BarHeight - 60) * 1920 + 1700]);
        // Rechtsklick oeffnet die Einstellungen auf der Seite Ton.
        desktop.Handle(new(InputEventType.PointerDown, X: desktop.SpeakerBounds.X + 10, Y: 1050, Button: PointerButtons.Right));
        Assert.IsTrue(desktop.Windows.ActiveWindow?.Application is SettingsApp { Page: SettingsApp.SoundPage });
    }

    [TestMethod]
    public void VolumePopup_SliderChangesVolumeAndSaves()
    {
        var (desktop, audio) = CreateAudioDesktop();
        OpenVolume(desktop);
        int sliderY = 1080 - Desktop.BarHeight - 120 + 40 + 12, right = desktop.SpeakerBounds.X + desktop.SpeakerBounds.Width - 16 - 1;
        Click(desktop, right - 100, sliderY);
        Assert.AreNotEqual(80, audio.Mixer.MasterVolume);
        Assert.AreEqual(audio.Mixer.MasterVolume, desktop.Preferences.Settings.Volume);
        // Stumm-Schaltflaeche darunter.
        Click(desktop, right - 100, 1080 - Desktop.BarHeight - 120 + 72 + 16);
        Assert.IsTrue(audio.Mixer.Muted);
        Assert.IsTrue(desktop.Preferences.Settings.Muted);
    }

    [TestMethod]
    public void VolumePopup_ClickOutside_Closes()
    {
        var (desktop, audio) = CreateAudioDesktop();
        OpenVolume(desktop);
        Click(desktop, 100, 100);
        // Geschlossen: ein Klick an die Stelle des Reglers aendert nichts mehr.
        int before = audio.Mixer.MasterVolume;
        Click(desktop, desktop.SpeakerBounds.X + desktop.SpeakerBounds.Width - 30, 1080 - Desktop.BarHeight - 120 + 52);
        Assert.AreEqual(before, audio.Mixer.MasterVolume);
        OpenVolume(desktop);
        Assert.IsTrue(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
        Click(desktop, desktop.SpeakerBounds.X + desktop.SpeakerBounds.Width - 30, 1080 - Desktop.BarHeight - 120 + 52);
        Assert.AreEqual(before, audio.Mixer.MasterVolume);
    }

    [TestMethod]
    public void Taskbar_MutedShowsMutedIcon()
    {
        var (desktop, audio) = CreateAudioDesktop();
        var pixels = new int[1920 * 1080];
        var surface = new PixelSurface(1920, 1080, pixels);
        desktop.Render(surface, 0, 0, 0, PointerButtons.None);
        var b = desktop.SpeakerBounds;
        int Hash() { int h = 0; for (int y = 1030; y < 1070; y++) for (int x = b.X; x < b.X + b.Width; x++) h = h * 31 + pixels[(y) * 1920 + x]; return h; }
        int loud = Hash();
        desktop.Preferences.Apply(desktop.Preferences.Settings with { Muted = true });
        desktop.Update(600);
        desktop.Render(surface, 600, 0, 0, PointerButtons.None);
        Assert.AreNotEqual(loud, Hash());
    }

    [TestMethod]
    public void VolumePopup_NetworkClick_ClosesVolume()
    {
        var (desktop, audio) = CreateAudioDesktop(network: true);
        OpenVolume(desktop);
        Click(desktop, desktop.TrayBounds.X + 10, 1050);
        int before = audio.Mixer.MasterVolume;
        Click(desktop, desktop.SpeakerBounds.X + desktop.SpeakerBounds.Width - 30, 1080 - Desktop.BarHeight - 120 + 52);
        Assert.AreEqual(before, audio.Mixer.MasterVolume);
    }

    [TestMethod]
    public void VolumePopup_CloseWhileDragging_SavesAndEndsDrag()
    {
        var (desktop, audio) = CreateAudioDesktop();
        OpenVolume(desktop);
        int sliderY = 1080 - Desktop.BarHeight - 120 + 40 + 12, right = desktop.SpeakerBounds.X + desktop.SpeakerBounds.Width - 16 - 1;
        desktop.Handle(new(InputEventType.PointerDown, X: right - 100, Y: sliderY, Button: PointerButtons.Left));
        int dragged = audio.Mixer.MasterVolume;
        Assert.IsTrue(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
        Assert.AreEqual(dragged, desktop.Preferences.Settings.Volume);
        OpenVolume(desktop);
        desktop.Handle(new(InputEventType.PointerMove, X: right - 10, Y: sliderY));
        Assert.AreEqual(dragged, audio.Mixer.MasterVolume);
    }

    [TestMethod]
    public void Taskbar_Speaker_Fits16x32()
    {
        var (desktop, audio) = CreateAudioDesktop(true, 16, 32, true);
        var speaker = desktop.SpeakerBounds;
        Assert.IsTrue(speaker.X + speaker.Width <= desktop.TrayBounds.X);
        Assert.IsTrue(speaker.X + speaker.Width <= desktop.PagerBounds(0).X || desktop.PagerBounds(WindowManager.WorkspaceCount - 1).X + desktop.PagerBounds(0).Width <= speaker.X);
        OpenVolume(desktop);
        Click(desktop, speaker.X + speaker.Width - 16 - 1 - 100, 1080 - Desktop.BarHeight - 120 + 40 + 12);
        Assert.AreNotEqual(80, audio.Mixer.MasterVolume);
    }

    [TestMethod]
    public void VolumePopup_HeaderFits16x32()
    {
        // "Lautstaerke 100" bei 16 px Zeichenbreite muss in die Textbreite (Breite - 32) passen
        var (desktop, _) = CreateAudioDesktop(true, 16, 32, true);
        Assert.IsTrue("Lautstaerke 100".Length * 16 <= desktop.VolumeBounds.Width - 32);
    }
}
