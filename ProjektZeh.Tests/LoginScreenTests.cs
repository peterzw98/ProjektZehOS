using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket C: Benutzerliste, Kennwortfeld, Hintergrund und Farben des Anmeldebilds.</summary>
[TestClass]
[DoNotParallelize]
public sealed class LoginScreenTests
{
    private const string Password = "login-screen-password-1";
    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!;
    private UserSession identity = null!;
    private Desktop desktop = null!;
    private PixelSurface surface = null!;
    private int[] pixels = null!;
    private long milliseconds;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-login-screen-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            IsDataMounted = () => true,
            SetupWindowOpen = true,
        };
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private void Setup(params string[] users)
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", Password)()().IsOK());
        foreach (string user in users) Assert.IsTrue(accounts.PrepareCreateUser(admin, user, false, Password)().IsOK(), user);
    }

    private LoginScreen Screen(int width = 1024, int height = 768, NetworkStatus? network = null, LoginPreferences? preferences = null)
    {
        identity = accounts.CreateSession();
        var files = new FileService(root, access: accounts.Access, session: identity);
        ShellService? shell = null;
        shell = new ShellService(
            [.. new AccountShellCommands(accounts, identity, files, prepare => shell!.BeginSecretInput(prepare), false,
                name => shell!.HasCommand(name)).Commands],
            authorize: command => accounts.Authorize(identity, command));
        var painter = Golden.Painter();
        return new LoginScreen(new DesktopSession(accounts, shell, identity), painter, width, height,
            () => DesktopScenario.FixedUtc, preferences ?? new LoginPreferences(accounts), () => network);
    }

    private Desktop NewDesktop(int width = 1024, int height = 768)
    {
        identity = accounts.CreateSession();
        var files = new FileService(root, access: accounts.Access, session: identity);
        ShellService? shell = null;
        shell = new ShellService(
            [.. new AccountShellCommands(accounts, identity, files, prepare => shell!.BeginSecretInput(prepare), false,
                name => shell!.HasCommand(name)).Commands],
            authorize: command => accounts.Authorize(identity, command));
        var font = Golden.Font();
        pixels = new int[width * height];
        surface = new PixelSurface(width, height, pixels);
        desktop = new Desktop(width, height, font.Data, font.Width, font.Height, () => new ShellService(), () => new FileService(root),
            session: new DesktopSession(accounts, shell, identity), getUtcNow: () => DesktopScenario.FixedUtc);
        return desktop;
    }

    private static void Press(LoginScreen screen, PhysicalKey key) => screen.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    private static void Type(LoginScreen screen, string text)
    {
        foreach (char character in text) screen.Handle(new(InputEventType.Text, Character: character));
    }

    private void WaitForLogin(LoginScreen screen)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(30), "Kennwortpruefung endet nicht.");
            screen.Update(milliseconds += 16);
        }
        while (screen.IsBusy);
    }

    private void Frame()
    {
        desktop.Update(milliseconds += 600);
        desktop.Render(surface, milliseconds, 900, 500, PointerButtons.None);
    }

    [TestMethod]
    public void LoginScreen_ListsUsersAndPreselectsFirst()
    {
        Setup("zoe", "bob");
        var screen = Screen();
        Assert.AreEqual("admin", screen.SelectedName);
    }

    [TestMethod]
    public void LoginScreen_ArrowDownSelectsNextUser()
    {
        Setup("zoe", "bob");
        var screen = Screen();
        Press(screen, PhysicalKey.Down);
        Assert.AreEqual("bob", screen.SelectedName);
        Press(screen, PhysicalKey.Down);
        Press(screen, PhysicalKey.Down);
        Assert.AreEqual("zoe", screen.SelectedName, "Am Ende bleibt die Auswahl stehen.");
        Press(screen, PhysicalKey.Up);
        Assert.AreEqual("bob", screen.SelectedName);
    }

    [TestMethod]
    public void LoginScreen_ClickOnUserSelectsIt()
    {
        Setup("zoe", "bob");
        var screen = Screen();
        screen.Render(new PixelSurface(1024, 768, new int[1024 * 768]), 0);
        var list = screen.UsersBounds;
        int row = Golden.Painter().GlyphHeight + 4;
        screen.Handle(new(InputEventType.PointerDown, X: list.X + 20, Y: list.Y + 4 + 2 * row + row / 2, Button: PointerButtons.Left));
        Assert.AreEqual("zoe", screen.SelectedName);
    }

    [TestMethod]
    public void LoginScreen_WrongPassword_KeepsUserAndShowsMessage()
    {
        Setup("bob");
        var screen = Screen();
        Press(screen, PhysicalKey.Down);
        Type(screen, "falsch-falsch-123");
        Press(screen, PhysicalKey.Enter);
        WaitForLogin(screen);
        Assert.IsNull(identity.UserId);
        Assert.AreEqual("bob", screen.SelectedName);
        Assert.IsTrue(screen.MessageCount > 0);
        // Danach geht das richtige Kennwort ohne erneute Namenswahl.
        Type(screen, Password);
        Press(screen, PhysicalKey.Enter);
        WaitForLogin(screen);
        Assert.AreEqual("bob", identity.UserName);
    }

    [TestMethod]
    public void LoginScreen_Setup_StillAsksNameAndTwoPasswords()
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var screen = Screen();
        Assert.IsTrue(accounts.NeedsSetup);
        Assert.IsNull(screen.SelectedName, "Ohne Konten gibt es keine Liste.");
        StringAssert.StartsWith(screen.Prompt, "Benutzername");
        Type(screen, "root");
        Press(screen, PhysicalKey.Enter);
        StringAssert.StartsWith(screen.Prompt, "Kennwort (");
        Type(screen, Password);
        Press(screen, PhysicalKey.Enter);
        StringAssert.StartsWith(screen.Prompt, "Kennwort wiederholen");
    }

    [TestMethod]
    public void LoginScreen_AfterLogout_PreselectsLastUser()
    {
        Setup("bob");
        var screen = Screen();
        Press(screen, PhysicalKey.Down);
        Type(screen, Password);
        Press(screen, PhysicalKey.Enter);
        WaitForLogin(screen);
        // Wie SyncSession: Reset beim Wechsel der Identitaet, erst angemeldet, dann abgemeldet.
        screen.Reset();
        screen.Logout();
        screen.Reset();
        Assert.AreEqual("bob", screen.SelectedName);
    }

    [TestMethod]
    public void LoginScreen_Small640x464_FitsWithoutOverlap()
    {
        Setup("alice", "bob", "carol", "dave");
        var screen = Screen(640, 464);
        var list = screen.UsersBounds;
        var field = screen.FieldBounds;
        int line = Golden.Painter().GlyphHeight;
        Assert.IsTrue(list.X >= 0 && list.Y + list.Height <= 464, $"{list} {Golden.Painter().GlyphHeight}");
        Assert.IsTrue(list.X >= 0 && list.Y + list.Height <= 464 && list.X + list.Width <= 640, "Liste im Bild");
        Assert.IsTrue(field.X >= 0 && field.X + field.Width <= 640, "Feld im Bild");
        Assert.IsTrue(list.Y >= field.Y + field.Height + 8 + 2 * (line + 2), "Liste unter Feld und Meldungen");
    }

    [TestMethod]
    public void LoginScreen_Small640x464_ClockVisibleAndMessagesInside()
    {
        Setup("alice", "bob");
        var screen = Screen(640, 464);
        var surface = new PixelSurface(640, 464, new int[640 * 464]);
        screen.Render(surface, 0);
        Assert.IsTrue(screen.WidgetBounds.Height >= 2 * Golden.Painter().GlyphHeight + 24, $"Uhr passt: {screen.WidgetBounds}");
        Assert.IsTrue(screen.TextWidth <= 640 - 48, "Meldungsbreite innerhalb des Rands");
        Assert.IsTrue(screen.FieldBounds.Y + screen.FieldBounds.Height + 8 + 3 * (Golden.Painter().GlyphHeight + 2) <= screen.UsersBounds.Y, "drei Meldungszeilen vor der Liste");
    }

    [DataTestMethod]
    [DataRow(1024, 768)]
    [DataRow(1920, 1080)]
    public void LoginScreen_AllFiveWidgets_VisibleWithoutOverlap(int width, int height)
    {
        Setup("alice", "bob", "carol", "dave");
        var preferences = new LoginPreferences(accounts);
        Assert.IsTrue(preferences.Apply(admin, new LoginSettings { Widgets = ["clock", "date", "network", "system", "greeting"], Greeting = "Hallo, willkommen zurueck bei ZehOS" }).IsOK());
        var screen = Screen(width, height, new NetworkStatus(true, true, "10.0.2.15"), preferences);
        var painter = Golden.Painter();
        int line = painter.GlyphHeight;
        // Worst case: alle fuenf Widgets, Netz und Gruss zweizeilig.
        int needed = 2 * line + 24 + 4 * (2 * line + 20) + 4 * 12;
        var area = screen.WidgetBounds;
        Assert.IsTrue(area.Height >= needed, $"Spalte {area} braucht {needed}");
        var field = screen.FieldBounds;
        Assert.IsTrue(area.X >= field.X + field.Width + 12, $"Spalte rechts vom Feld: {area} {field}");
        Assert.IsTrue(area.X >= screen.MessageRight + 12, $"Spalte rechts von den Meldungen: {area}");
        Assert.IsTrue(area.X >= screen.UsersBounds.X + screen.UsersBounds.Width, "Spalte rechts von der Liste");
        Assert.IsTrue(area.Y + area.Height <= height, "Spalte im Bild");
        var pixels = new int[width * height];
        Array.Fill(pixels, unchecked((int)0xff000000));
        screen.Render(new PixelSurface(width, height, pixels), 0);
        Golden.Check($"anmeldebildschirm-{width}x{height}", width, height, pixels);
    }

    [TestMethod]
    public void LoginScreen_UsesLoginWallpaper_NotUserWallpaper()
    {
        Setup();
        NewDesktop();
        Assert.IsTrue(desktop.LoginPreferences!.Apply(admin, new LoginSettings { Wallpaper = 2 }).IsOK());
        Frame();
        var expected = new int[1024 * 768];
        var other = new int[1024 * 768];
        WallpaperImage.Create(expected, 1024, 768, 2, true, 0);
        WallpaperImage.Create(other, 1024, 768, 0, true, 0);
        int[] samples = [5 * 1024 + 5, 300 * 1024 + 700, 700 * 1024 + 1000, 100 * 1024 + 100];
        int differing = 0;
        foreach (int index in samples)
        {
            Assert.AreEqual(expected[index], pixels[index], $"Pixel {index}");
            if (expected[index] != other[index]) differing++;
        }
        Assert.IsTrue(differing > 0, "Der Test muss Hintergrund 2 von Hintergrund 0 unterscheiden koennen.");
    }

    [TestMethod]
    public void LoginScreen_ThemeFollowsLoginSettings_ThenUserSettingsAfterLogin()
    {
        Setup();
        NewDesktop();
        Assert.IsTrue(desktop.LoginPreferences!.Apply(admin, new LoginSettings { Dark = false, Accent = 2 }).IsOK());
        Frame();
        Assert.IsFalse(UiPainter.Dark);
        identity.LoginAs(admin);
        Frame();
        Assert.IsTrue(UiPainter.Dark, "Der Benutzer ohne eigene Einstellungen hat das dunkle Standardthema.");
        identity.Logout();
        Frame();
        Assert.IsFalse(UiPainter.Dark);
    }
}
