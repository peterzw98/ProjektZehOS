using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class DesktopSettingsTests
{
    [TestMethod]
    public void DesktopSettings_NewKeys_RoundTrip()
    {
        var settings = new DesktopSettings { HighContrast = true, Pins = ["Terminal", "Pong"], IntroShown = true };
        var parsed = DesktopSettings.Parse(settings.Serialize());
        Assert.IsTrue(parsed.HighContrast);
        Assert.IsTrue(parsed.IntroShown);
        CollectionAssert.AreEqual(new[] { "Terminal", "Pong" }, parsed.Pins);
        Assert.AreEqual(settings.Serialize(), parsed.Serialize());
        Assert.IsNull(DesktopSettings.Parse("highContrast=vielleicht\nintroShown=1").Pins);
        Assert.IsFalse(DesktopSettings.Parse("highContrast=vielleicht\nintroShown=1").HighContrast);
    }

    [TestMethod]
    public void DesktopSettings_DefaultValues_SerializeUnchanged()
    {
        // Text vor Bedienbarkeit S0: Dateien ohne neue Wahl bleiben Zeichen fuer Zeichen gleich.
        Assert.AreEqual("version=2\ndark=True\naccent=0\nwallpaper=0\nimage=\nvolume=80\nmuted=False\n", new DesktopSettings().Serialize());
        Assert.AreEqual("version=2\ndark=True\naccent=0\nwallpaper=0\nimage=\nvolume=80\nmuted=False\nshortcuts=Pong\n",
            new DesktopSettings { Shortcuts = ["Pong"] }.Serialize());
    }

    [TestMethod]
    public void DesktopSettings_Pins_MoreThanSix_Truncated()
    {
        var parsed = DesktopSettings.Parse("pins=a|b|c|d|e|f|g|h");
        CollectionAssert.AreEqual(new[] { "a", "b", "c", "d", "e", "f" }, parsed.Pins);
        Assert.AreEqual(DesktopSettings.MaximumPins, parsed.Pins!.Length);
    }

    [TestMethod]
    public void Settings_RoundtripAndInvalidValues_UseValidatedDefaults()
    {
        var settings = DesktopSettings.Parse("version=2\ndisplayConfirmed=True\ndark=false\naccent=2\nwallpaper=1\nwidth=1920\nheight=1080\nimage=/data/wall.bmp");
        Assert.IsFalse(settings.Dark);
        Assert.AreEqual(2, settings.Accent);
        Assert.AreEqual(settings, DesktopSettings.Parse(settings.Serialize()));
        var invalid = DesktopSettings.Parse("dark=nonsense\naccent=999\nwallpaper=-9\nwidth=1\nheight=999999");
        Assert.IsTrue(invalid.Dark);
        Assert.AreEqual(0, invalid.Accent);
        Assert.AreEqual(0, invalid.Width);
        Assert.AreEqual(0, invalid.Height);
    }

    [TestMethod]
    public void Display_TimeoutRestoresActualMode_ConfirmKeepsMode()
    {
        var hd = new DisplayMode(1280, 720);
        var fhd = new DisplayMode(1920, 1080);
        DisplayMode actual = fhd;
        var display = new DisplaySettings(fhd, [hd, fhd], value => { actual = value; return ResultErr.CreateSuccess(); });
        Assert.IsTrue(display.Apply(hd, 100).IsOK());
        Assert.IsTrue(display.Pending);
        display.Update(15099);
        Assert.AreEqual(hd, actual);
        display.Update(15100);
        Assert.AreEqual(fhd, actual);
        Assert.IsFalse(display.Pending);
        display.Apply(hd, 20000);
        display.Confirm();
        display.Update(99999);
        Assert.AreEqual(hd, actual);
        Assert.IsFalse(display.Apply(new(3000, 2000), 100000).IsOK());
    }

    [TestMethod]
    public void Display_FailedSwitchDoesNotChangeSelection()
    {
        var fhd = new DisplayMode(1920, 1080);
        var display = new DisplaySettings(fhd, [fhd, new(1024, 768)], _ => ResultErr.CreateFailure(ResultCode.Failure, "Treiberfehler"));
        Assert.IsFalse(display.Apply(new(1024, 768), 0).IsOK());
        Assert.AreEqual(fhd, display.Current);
        Assert.IsFalse(display.Pending);
    }

    [TestMethod]
    public void Wallpaper_BmpRejectsTruncationAndOversize_AndReadsBottomUp()
    {
        byte[] bmp = new byte[70];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(70).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(2).CopyTo(bmp, 18);
        BitConverter.GetBytes(2).CopyTo(bmp, 22);
        bmp[26] = 1; bmp[28] = 24;
        bmp[54] = 255; bmp[62 + 2] = 255;
        var image = WallpaperImage.Decode(bmp);
        Assert.AreEqual(unchecked((int)0xffff0000), image.Pixels[0]);
        Assert.AreEqual(unchecked((int)0xff0000ff), image.Pixels[2]);
        Assert.ThrowsException<ArgumentException>(() => WallpaperImage.Decode(bmp[..60]));
        BitConverter.GetBytes(int.MaxValue).CopyTo(bmp, 18);
        Assert.ThrowsException<ArgumentException>(() => WallpaperImage.Decode(bmp));
    }

    [TestMethod]
    public void Input_ResizeClampsPointerAndWindowBounds_WithoutLosingApplication()
    {
        var input = new InputService(1920, 1080);
        input.ReportPointer(1800, 1000, PointerButtons.Left);
        input.Resize(1024, 768);
        Assert.AreEqual(1023, input.PointerX);
        Assert.AreEqual(767, input.PointerY);
        Assert.AreEqual(PointerButtons.None, input.Buttons);
        var desktop = new Desktop(1920, 1080, new byte[4096], 8, 16, () => new ShellService(), () => new FileService("/data"));
        desktop.OpenTerminal();
        var window = desktop.Windows.ActiveWindow!;
        var app = window.Application;
        desktop.Resize(1024, 768);
        Assert.AreSame(app, desktop.Windows.ActiveWindow!.Application);
        Assert.IsTrue(window.X + window.Width <= 1024);
        Assert.IsTrue(window.Y + window.Height <= 712);
    }

    [TestMethod]
    public void Menu_DoubleClickStartsOnce_AndResetCancelsSequence()
    {
        long clock = 0;
        var list = new UiList { Bounds = new(0, 0, 240, 100), DoubleClick = true, GetMilliseconds = () => clock };
        list.SetItems(["Terminal", "Dateien"]);
        list.Draw(new PixelSurface(300, 150, new int[45000]), new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        int launches = 0;
        list.Activated = () => launches++;
        void Click(int y) => list.Handle(new(InputEventType.PointerDown, X: 10, Y: y, Button: PointerButtons.Left));
        Click(10); Assert.AreEqual(0, launches);
        clock = 200; Click(10); Assert.AreEqual(1, launches);
        clock = 250; Click(10); Assert.AreEqual(1, launches);
        clock = 300; Click(30); Assert.AreEqual(1, launches);
        list.Handle(new(InputEventType.Reset));
        clock = 350; Click(30); Assert.AreEqual(1, launches);
        clock = 900; Click(30); Assert.AreEqual(1, launches);
        list.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(2, launches);
    }

    [TestMethod]
    public void Preferences_SaveFailureRemainsVisible_AndRoundtripUsesFileService()
    {
        string directory = Path.Combine(Path.GetTempPath(), "zehos-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var preferences = new DesktopPreferences(new FileService(directory));
            Assert.IsTrue(preferences.Apply(preferences.Settings with { Dark = false, Accent = 1 }).IsOK());
            Assert.IsFalse(preferences.StatusIsError);
            var loaded = new DesktopPreferences(new FileService(directory));
            Assert.IsFalse(loaded.Settings.Dark);
            Assert.AreEqual(1, loaded.Settings.Accent);
            var missing = new DesktopPreferences(new FileService(Path.Combine(directory, "absent")));
            Assert.IsFalse(missing.Save().IsOK());
            Assert.IsTrue(missing.StatusIsError);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void Parse_ReadsVolumeAndMuted()
    {
        var settings = DesktopSettings.Parse("volume=30\nmuted=True\n");
        Assert.AreEqual(30, settings.Volume);
        Assert.IsTrue(settings.Muted);
        Assert.AreEqual(80, DesktopSettings.Parse("").Volume);
    }

    [TestMethod]
    public void Parse_InvalidVolume_KeepsDefault()
    {
        Assert.AreEqual(80, DesktopSettings.Parse("volume=140").Volume);
        Assert.AreEqual(80, DesktopSettings.Parse("volume=x").Volume);
        Assert.AreEqual(80, DesktopSettings.Parse("volume=-1").Volume);
        Assert.IsFalse(DesktopSettings.Parse("muted=vielleicht").Muted);
    }

    [TestMethod]
    public void Serialize_RoundTripsSound()
    {
        var parsed = DesktopSettings.Parse((new DesktopSettings { Volume = 0, Muted = true }).Serialize());
        Assert.AreEqual(0, parsed.Volume);
        Assert.IsTrue(parsed.Muted);
    }

    [TestMethod]
    public void Login_AppliesSavedVolume()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zehos-volume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "zehos-desktop.conf"), "volume=30\nmuted=True\n");
            var audio = new ProjektZeh.Audio.AudioService(new ProjektZeh.Audio.AudioMixer(), new SilentOutput());
            _ = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(dir), audio: audio);
            Assert.AreEqual(30, audio.Mixer.MasterVolume);
            Assert.IsTrue(audio.Mixer.Muted);
        }
        finally { Directory.Delete(dir, true); }
    }

    // Desktop mit Sitzung; Benutzer "admin" hat 20/stumm, "alice" 30/laut gespeichert.
    private static (string Dir, AccountService Accounts, UserSession Identity, UserSession Admin, UserSession Alice, Desktop Desktop, ProjektZeh.Audio.AudioService Audio) SessionDesktop()
    {
        var (dir, accounts, admin, alice) = LoginSetup();
        File.WriteAllText(Path.Combine(admin.HomeDirectory!, "zehos-desktop.conf"), "volume=20\nmuted=True\n");
        File.WriteAllText(Path.Combine(alice.HomeDirectory!, "zehos-desktop.conf"), "volume=30\n");
        var identity = accounts.CreateSession();
        identity.LoginAs(admin);
        var audio = new ProjektZeh.Audio.AudioService(new ProjektZeh.Audio.AudioMixer(), new SilentOutput());
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(identity.HomeDirectory ?? dir), session: new DesktopSession(accounts, new ShellService(), identity), audio: audio);
        return (dir, accounts, identity, admin, alice, desktop, audio);
    }

    [TestMethod]
    public void SessionChange_AppliesVolumeOfNewUser_AndKeepsItWhenLocked()
    {
        var (dir, _, identity, admin, alice, desktop, audio) = SessionDesktop();
        try
        {
            Assert.AreEqual(20, audio.Mixer.MasterVolume);
            Assert.IsTrue(audio.Mixer.Muted);
            // Benutzerwechsel (LoginAs): Werte des neuen Benutzers.
            identity.LoginAs(alice);
            desktop.Update(1000);
            Assert.AreEqual(30, audio.Mixer.MasterVolume);
            Assert.IsFalse(audio.Mixer.Muted);
            // Abmelden: keine Vorgaben des gesperrten Kontos, Lautstaerke bleibt.
            identity.Logout();
            desktop.Update(2000);
            Assert.AreEqual(30, audio.Mixer.MasterVolume);
            Assert.IsFalse(audio.Mixer.Muted);
            // Wieder anmelden: Werte des Administrators.
            identity.LoginAs(admin);
            desktop.Update(3000);
            Assert.AreEqual(20, audio.Mixer.MasterVolume);
            Assert.IsTrue(audio.Mixer.Muted);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void CoinLogin_AppliesVolumeOfCoinUser()
    {
        var (dir, accounts, identity, _, _, desktop, audio) = SessionDesktop();
        try
        {
            identity.Logout();
            desktop.Update(1000);
            // Muenz-Anmeldung wie LoginScreen: Login auf derselben Sitzung.
            Assert.IsTrue(accounts.CoinLogin(identity, "alice").IsOK());
            desktop.Update(2000);
            Assert.AreEqual(30, audio.Mixer.MasterVolume);
            Assert.IsFalse(audio.Mixer.Muted);
        }
        finally { Directory.Delete(dir, true); }
    }

    internal sealed class SilentOutput : ProjektZeh.Audio.IAudioOutputDevice
    {
        public bool Available { get; set; } = true;
        public string? DeviceName => Available ? "hda" : null;
        public bool IsPlaying { get; private set; }
        public bool Start(ProjektZeh.Audio.AudioMixer mixer) { IsPlaying = Available; return Available; }
        public bool Stop() { IsPlaying = false; return true; }
    }

    private const string LoginPassword = "login-page-password-1";

    // Konten mit Administrator "admin" und normalem Benutzer "alice"; liefert die Einstellungen und beide Sitzungen.
    private static (string Dir, AccountService Accounts, UserSession Admin, UserSession User) LoginSetup()
    {
        string dir = Path.Combine(Path.GetTempPath(), "zehos-loginpage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var accounts = new AccountService(dir, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes))) { IsDataMounted = () => true, SetupWindowOpen = true };
        accounts.Load();
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", LoginPassword)()().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, LoginPassword)().IsOK());
        var user = accounts.CreateSession();
        Assert.IsTrue(accounts.CoinLogin(user, "alice").IsOK());
        return (dir, accounts, admin, user);
    }

    private static SettingsApp LoginApp(string dir, LoginPreferences login, UserSession actor)
    {
        var app = new SettingsApp(new UiPainter(new byte[4096], 8, 16), new DesktopPreferences(new FileService(dir)), null, () => 0,
            new SettingsServices { Login = login, Actor = actor });
        app.Select("anmeldung");
        return app;
    }

    private static void Click(SettingsApp app, UiButton button)
    {
        var b = button.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
    }

    [TestMethod]
    public void LoginPage_HiddenForNormalUser()
    {
        var (dir, accounts, admin, user) = LoginSetup();
        try
        {
            var login = new LoginPreferences(accounts);
            var normal = LoginApp(dir, login, user);
            Assert.AreEqual(SettingsApp.DefaultPage, normal.PageId, "Die Seite Anmeldebildschirm darf es nicht geben.");
            CollectionAssert.DoesNotContain(normal.SidebarIds(), "anmeldung");
            Assert.AreEqual("anmeldung", LoginApp(dir, login, admin).PageId);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void LoginPage_Administrator_ChangesWallpaperAndSaves()
    {
        var (dir, accounts, admin, _) = LoginSetup();
        try
        {
            var login = new LoginPreferences(accounts);
            var app = LoginApp(dir, login, admin);
            Click(app, app.PageOf<LoginPage>().loginWallpapers[2]);
            Click(app, app.PageOf<LoginPage>().loginDark);
            Assert.AreEqual(2, login.Settings.Wallpaper);
            var reloaded = new LoginPreferences(accounts);
            reloaded.Load();
            Assert.AreEqual(2, reloaded.Settings.Wallpaper);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void LoginPage_ToggleWidget_UpdatesOrder()
    {
        var (dir, accounts, admin, _) = LoginSetup();
        try
        {
            var login = new LoginPreferences(accounts);
            var app = LoginApp(dir, login, admin);
            CollectionAssert.AreEqual(new[] { "clock", "date" }, login.Settings.Widgets);
            Click(app, app.PageOf<LoginPage>().widgetToggles[Array.FindIndex(LoginWidget.All, w => w.Id == "greeting")]);
            CollectionAssert.AreEqual(new[] { "clock", "date", "greeting" }, login.Settings.Widgets);
            Click(app, app.PageOf<LoginPage>().widgetUp[Array.FindIndex(LoginWidget.All, w => w.Id == "greeting")]);
            CollectionAssert.AreEqual(new[] { "clock", "greeting", "date" }, login.Settings.Widgets);
            Click(app, app.PageOf<LoginPage>().widgetToggles[Array.FindIndex(LoginWidget.All, w => w.Id == "clock")]);
            CollectionAssert.AreEqual(new[] { "greeting", "date" }, login.Settings.Widgets);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void LoginPage_SaveFails_ShowsError()
    {
        var (dir, accounts, admin, _) = LoginSetup();
        try
        {
            var login = new LoginPreferences(accounts);
            var app = LoginApp(dir, login, admin);
            Directory.Delete(dir, true); // Schreiben schlaegt fehl, solange das Verzeichnis fehlt
            Click(app, app.PageOf<LoginPage>().loginWallpapers[1]);
            Assert.AreEqual(0, login.Settings.Wallpaper, "Ohne erfolgreiches Schreiben gilt der neue Wert nicht.");
            var painter = Golden.Painter();
            var surface = new PixelSurface(1000, 607, new int[1000 * 607]);
            var failing = new SettingsApp(painter, new DesktopPreferences(new FileService(dir)), null, () => 0,
                new SettingsServices { Login = login, Actor = admin }, "anmeldung");
            failing.Draw(surface, 0, 0, 1000, 607, true);
            Click(failing, failing.PageOf<LoginPage>().loginWallpapers[1]);
            Assert.IsTrue(failing.PageOf<LoginPage>().LoginErrorShown, "Die Fehleranzeige muss erscheinen.");
            Assert.IsTrue(failing.PageOf<LoginPage>().LoginStatusText.StartsWith("Speichern fehlgeschlagen", StringComparison.Ordinal), failing.PageOf<LoginPage>().LoginStatusText);
        }
        finally { Directory.CreateDirectory(dir); Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void LoginPage_AfterLogout_LoginScreenShowsNewSettings()
    {
        var (dir, accounts, admin, _) = LoginSetup();
        try
        {
            var login = new LoginPreferences(accounts);
            var app = LoginApp(dir, login, admin);
            Click(app, app.PageOf<LoginPage>().loginWallpapers[3]);
            admin.Logout();
            var next = new LoginPreferences(accounts);
            next.Load();
            Assert.AreEqual(3, next.Settings.Wallpaper);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void LoginPage_AllControlsAboveStatusLineAndInWindow()
    {
        var (dir, accounts, admin, _) = LoginSetup();
        try
        {
            var painter = Golden.Painter();
            foreach (var (w, h) in new[] { (1000, 607), (1024, 655), (800, 607) })
            {
                var app = new SettingsApp(painter, new DesktopPreferences(new FileService(dir)), null, () => 0,
                    new SettingsServices { Login = new LoginPreferences(accounts), Actor = admin }, "anmeldung");
                var pixels = new int[w * h];
                app.Draw(new PixelSurface(w, h, pixels), 0, 0, w, h, true);
                foreach (var b in app.PageOf<LoginPage>().ControlBounds())
                {
                    Assert.IsTrue(b.X >= 0 && b.X + b.Width <= w, $"{w}x{h}: {b} ragt seitlich heraus.");
                    Assert.IsTrue(b.Y >= 0 && b.Y + b.Height <= app.StatusTop, $"{w}x{h}: {b} liegt nicht ueber der Statuszeile ({app.StatusTop}).");
                }
                if (w == 1000) Golden.Check("einstellungen-anmeldebildschirm", w, h, pixels);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
