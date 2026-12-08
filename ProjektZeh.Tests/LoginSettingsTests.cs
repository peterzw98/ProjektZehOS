using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket V: Einstellungen des Anmeldebildschirms, ihre Datei und die Widget-Spalte.</summary>
[TestClass]
[DoNotParallelize]
public sealed class LoginSettingsTests
{
    private const string Password = "login-settings-password-1";
    private string root = null!;
    private AccountService accounts = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-login-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = CreateAccounts();
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private AccountService CreateAccounts() => new(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
    {
        IsDataMounted = () => true,
        SetupWindowOpen = true,
    };

    private string ConfigPath => Path.Combine(root, LoginPreferences.FileName);

    private (UserSession Admin, UserSession User) SetupAdminAndUser()
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", Password)()().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, Password)().IsOK());
        var user = accounts.CreateSession();
        Assert.IsTrue(accounts.CoinLogin(user, "alice").IsOK());
        return (admin, user);
    }

    private static LoginSettings Custom() => new()
    {
        Dark = false,
        Accent = 3,
        Wallpaper = 2,
        Widgets = ["greeting", "network", "clock"],
        Greeting = "Willkommen bei ZehOS",
    };

    [TestMethod]
    public void Parse_Empty_GivesDefaults()
    {
        var value = LoginSettings.Parse("");
        Assert.IsTrue(value.Dark);
        Assert.AreEqual(0, value.Accent);
        Assert.AreEqual(0, value.Wallpaper);
        CollectionAssert.AreEqual(new[] { "clock", "date" }, value.Widgets);
        Assert.AreEqual("", value.Greeting);
    }

    [TestMethod]
    public void SerializeParse_RoundTrips()
    {
        var original = Custom();
        string text = original.Serialize();
        StringAssert.StartsWith(text, "version=1\n");
        var parsed = LoginSettings.Parse(text);

        Assert.AreEqual(original.Dark, parsed.Dark);
        Assert.AreEqual(original.Accent, parsed.Accent);
        Assert.AreEqual(original.Wallpaper, parsed.Wallpaper);
        CollectionAssert.AreEqual(original.Widgets, parsed.Widgets);
        Assert.AreEqual(original.Greeting, parsed.Greeting);
        Assert.AreEqual(text, parsed.Serialize());

        // Keine Widgets ist eine gueltige Wahl und bleibt erhalten, statt auf den Standard zurueckzufallen.
        CollectionAssert.AreEqual(Array.Empty<string>(), LoginSettings.Parse(new LoginSettings { Widgets = [] }.Serialize()).Widgets);
        // Ein Zeilenumbruch in der Begruessung darf keine weitere Einstellung einschleusen.
        var injected = LoginSettings.Parse(new LoginSettings { Greeting = "Hallo\nwallpaper=3" }.Serialize());
        Assert.AreEqual(0, injected.Wallpaper);
        Assert.AreEqual("Hallo wallpaper=3", injected.Greeting);
    }

    [TestMethod]
    public void Parse_UnknownAndDuplicateWidgets_Dropped()
    {
        CollectionAssert.AreEqual(new[] { "clock", "system" }, LoginSettings.Parse("widgets=clock,foo,clock,system\n").Widgets);
        CollectionAssert.AreEqual(new[] { "date" }, LoginSettings.Parse("widgets= date , CLOCK ,\n").Widgets, "Ids genau, ohne Leerraum");
    }

    [TestMethod]
    public void Parse_WallpaperOutOfRange_FallsBackToZero()
    {
        Assert.AreEqual(3, LoginSettings.Parse("wallpaper=3\n").Wallpaper);
        foreach (string value in new[] { "4", "-1", "x", "" })
            Assert.AreEqual(0, LoginSettings.Parse($"wallpaper={value}\naccent=2\n").Wallpaper, value);
        // Defekte Werte fallen einzeln: die gueltige Akzentfarbe daneben bleibt.
        Assert.AreEqual(2, LoginSettings.Parse("wallpaper=9\naccent=2\n").Accent);
        Assert.AreEqual(0, LoginSettings.Parse($"accent={UiPainter.AccentNames.Length}\n").Accent);
        Assert.IsTrue(LoginSettings.Parse("dark=vielleicht\n").Dark);
    }

    [TestMethod]
    public void Parse_GreetingLongerThan80_Truncated()
    {
        string text = new('a', 120);
        Assert.AreEqual(new string('a', LoginSettings.MaximumGreeting), LoginSettings.Parse("greeting=" + text + "\n").Greeting);
        Assert.AreEqual(80, LoginSettings.MaximumGreeting);
    }

    [TestMethod]
    public void Load_MissingFile_DefaultsAndOk()
    {
        // Ohne Anmeldung und ohne geladene Konten: der Anmeldebildschirm liest vor jeder Anmeldung.
        var preferences = new LoginPreferences(accounts);
        Assert.IsTrue(preferences.Load().IsOK());
        Assert.AreEqual(new LoginSettings().Serialize(), preferences.Settings.Serialize());
        Assert.AreEqual(0, preferences.Revision);
    }

    [TestMethod]
    public void Apply_User_Denied_SettingsUnchanged()
    {
        var (_, user) = SetupAdminAndUser();
        var preferences = new LoginPreferences(accounts);
        Assert.IsTrue(preferences.Load().IsOK());

        Assert.IsFalse(preferences.Apply(user, Custom()).IsOK());
        Assert.IsFalse(preferences.Apply(new UserSession(), Custom()).IsOK(), "abgemeldet");

        Assert.AreEqual(new LoginSettings().Serialize(), preferences.Settings.Serialize());
        Assert.AreEqual(0, preferences.Revision);
        Assert.IsFalse(File.Exists(ConfigPath));
    }

    [TestMethod]
    public void Apply_Administrator_SavesAndRaisesRevision()
    {
        var (admin, _) = SetupAdminAndUser();
        var preferences = new LoginPreferences(accounts);
        Assert.IsTrue(preferences.Load().IsOK());

        Assert.IsTrue(preferences.Apply(admin, Custom()).IsOK());

        Assert.AreEqual(1, preferences.Revision);
        Assert.AreEqual(Custom().Serialize(), preferences.Settings.Serialize());
        Assert.AreEqual(Custom().Serialize(), File.ReadAllText(ConfigPath));
        // Unveraenderte Werte sind keine sichtbare Aenderung.
        Assert.IsTrue(preferences.Apply(admin, Custom()).IsOK());
        Assert.AreEqual(1, preferences.Revision);
        // Gespeichert wird die bereinigte Form.
        Assert.IsTrue(preferences.Apply(admin, Custom() with { Widgets = ["foo", "date", "date"] }).IsOK());
        Assert.AreEqual(2, preferences.Revision);
        CollectionAssert.AreEqual(new[] { "date" }, preferences.Settings.Widgets);
    }

    [TestMethod]
    public void Load_AfterApply_ReturnsSavedValues()
    {
        var (admin, _) = SetupAdminAndUser();
        Assert.IsTrue(new LoginPreferences(accounts).Apply(admin, Custom()).IsOK());

        // Wie nach einem Neustart: neue Kontenverwaltung, noch niemand angemeldet.
        var reloaded = CreateAccounts();
        Assert.IsTrue(reloaded.Load().IsOK());
        var preferences = new LoginPreferences(reloaded);
        Assert.IsTrue(preferences.Load().IsOK());

        Assert.AreEqual(Custom().Serialize(), preferences.Settings.Serialize());
        Assert.AreEqual(1, preferences.Revision);
        Assert.IsTrue(preferences.Load().IsOK());
        Assert.AreEqual(1, preferences.Revision, "erneutes Laden ohne Aenderung");
    }

    /// <summary>
    /// Pruefauftrag aus Paket V: .zehos-login.conf ist fuer Nicht-Administratoren ueber Dateien-App und Shell so wenig schreibbar wie
    /// .zehos-commands.db. Beide gehen ueber FileService mit Rechtepruefung; der Shell-Befehl write steht stellvertretend fuer die Shell.
    /// </summary>
    [TestMethod]
    public void LoginConfig_ProtectedLikeCommandTable_ForFilesAndShell()
    {
        var (admin, user) = SetupAdminAndUser();
        var preferences = new LoginPreferences(accounts);
        Assert.IsTrue(preferences.Apply(admin, Custom()).IsOK());
        Assert.IsTrue(accounts.SetCommandAccess(admin, "reboot", false).IsOK(), "legt .zehos-commands.db an");
        string commands = Path.Combine(root, AccountService.CommandsFile);
        Assert.IsTrue(File.Exists(commands));
        string loginBefore = File.ReadAllText(ConfigPath), commandsBefore = File.ReadAllText(commands);
        string home = Path.Combine(root, "home", "alice");
        string decoy = Path.Combine(home, "decoy.txt");

        foreach (var (actor, name) in new[] { (user, "alice"), (admin, "admin") })
        {
            var files = new FileService(home, access: accounts.Access, session: actor);
            Assert.IsTrue(name == "admin" || files.WriteText(decoy, "version=1\nwallpaper=3\n").IsOK(), "Gegenprobe: eigene Datei schreibbar");
            var shell = new ShellService(new FileShellCommands(files).Commands, files: files);
            foreach (string target in new[] { ConfigPath, commands })
            {
                string label = $"{name} {Path.GetFileName(target)}";
                Assert.IsFalse(files.WriteText(target, "wallpaper=3").IsOK(), label + " WriteText");
                Assert.IsFalse(files.Touch(target).IsOK(), label + " Touch");
                Assert.IsFalse(files.DeleteFile(target).IsOK(), label + " DeleteFile");
                Assert.IsFalse(files.MoveFile(target, Path.Combine(home, "weg.conf")).IsOK(), label + " MoveFile weg");
                Assert.IsFalse(files.CopyFile(decoy, target).IsOK(), label + " CopyFile hin");
                Assert.IsFalse(files.MoveFile(decoy, target).IsOK(), label + " MoveFile hin");
                Assert.IsFalse(shell.ExecuteLine($"write \"{target}\" wallpaper=3", new Collected()).IsOK(), label + " Shell write");
                Assert.IsFalse(shell.ExecuteLine($"rm \"{target}\"", new Collected()).IsOK(), label + " Shell rm");
            }
        }

        Assert.AreEqual(loginBefore, File.ReadAllText(ConfigPath));
        Assert.AreEqual(commandsBefore, File.ReadAllText(commands));
        Assert.IsTrue(File.Exists(decoy));
        // Nur Apply eines Administrators schreibt die Datei.
        Assert.IsTrue(preferences.Apply(admin, Custom() with { Wallpaper = 1 }).IsOK());
        Assert.AreEqual(1, LoginSettings.Parse(File.ReadAllText(ConfigPath)).Wallpaper);
    }

    [TestMethod]
    public void DrawColumn_StopsBeforeWidgetThatDoesNotFit()
    {
        var drawn = new List<(string Id, UiRect Bounds)>();
        LoginWidget[] catalog = [new Fixed("a", 100, drawn), new Fixed("none", 0, drawn), new Fixed("b", 100, drawn), new Fixed("c", 100, drawn), new Fixed("d", 4, drawn)];
        int[] pixels = new int[640 * 480];
        var surface = new PixelSurface(640, 480, pixels);
        var painter = new UiPainter(new byte[4096], 8, 16);
        var context = new LoginWidgetContext(new DateTime(2026, 12, 8, 14, 32, 0, DateTimeKind.Utc), 0, null, "");

        // Hoehe 230: a (0-100), b (112-212); c braeuchte 224-324 und beendet die Spalte, auch das kleine d danach kommt nicht.
        LoginWidget.DrawColumn(surface, painter, new UiRect(300, 24, 400, 230), ["a", "unbekannt", "none", "b", "c", "d"], context, catalog);

        Assert.AreEqual(2, drawn.Count);
        Assert.AreEqual(("a", new UiRect(300, 24, LoginWidget.Width, 100)), drawn[0]);
        Assert.AreEqual(("b", new UiRect(300, 136, LoginWidget.Width, 100)), drawn[1], "Widgets mit Hoehe 0 lassen keinen Abstand");

        // Die Huellen aus Paket V zeichnen nichts.
        LoginWidget.DrawColumn(surface, painter, new UiRect(0, 0, 640, 480), ["clock", "date", "network", "system", "greeting"], context);
        CollectionAssert.AreEqual(new[] { "clock", "date", "network", "system", "greeting" }, Array.ConvertAll(LoginWidget.All, widget => widget.Id));
        foreach (var widget in LoginWidget.All) Assert.AreEqual(0, widget.Height(painter, context), widget.Id);
        foreach (int pixel in pixels) Assert.AreEqual(0, pixel);
    }

    private sealed class Fixed(string id, int height, List<(string Id, UiRect Bounds)> drawn) : LoginWidget
    {
        public override string Id => id;
        public override string Title => id;
        public override int Height(UiPainter painter, in LoginWidgetContext context) => height;
        public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context) => drawn.Add((id, bounds));
    }

    private sealed class Collected : ITextOutput
    {
        public void WriteLine(string text) { }
        public void Clear() { }
    }
}
