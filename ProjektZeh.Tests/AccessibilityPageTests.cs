using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S9: Seite „Bedienhilfen“ und die Palette für hohen Kontrast.</summary>
[TestClass]
[DoNotParallelize]
public sealed class AccessibilityPageTests
{
    private string root = "";

    [TestInitialize]
    public void Create() { root = Path.Combine(Path.GetTempPath(), "zehos-bedienhilfen-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TestCleanup]
    public void Remove() { Directory.Delete(root, true); UiPainter.SetTheme(true, 0); }

    private static int C(uint value) => unchecked((int)value);

    [TestMethod]
    public void HighContrast_SetsPalette()
    {
        foreach (bool dark in new[] { true, false })
            for (int accent = 0; accent < UiPainter.AccentNames.Length; accent++)
            {
                UiPainter.SetTheme(dark, accent, highContrast: true);
                string at = $"dark={dark} accent={accent}";
                Assert.IsTrue(UiPainter.Dark, at);
                Assert.AreEqual(C(0xff000000), UiPainter.Background, at);
                Assert.AreEqual(C(0xff000000), UiPainter.Panel, at);
                Assert.AreEqual(C(0xffffffff), UiPainter.Foreground, at);
                Assert.AreEqual(C(0xffffffff), UiPainter.Secondary, at);
                Assert.AreEqual(C(0xffffffff), UiPainter.Border, at);
                Assert.AreEqual(C(0xff404040), UiPainter.Muted, at);
                Assert.AreEqual(C(0xffffff00), UiPainter.Accent, at);
                Assert.AreEqual(C(0xff000000), UiPainter.AccentText, at);
                Assert.AreEqual(C(0xff0000ff), UiPainter.Selection, at);
                Assert.AreEqual(C(0xffff6060), UiPainter.Danger, at);
                Assert.AreEqual(C(0xff60ff60), UiPainter.Success, at);
                Assert.AreEqual(C(0xffffff00), UiPainter.Warning, at);
            }
    }

    [TestMethod]
    public void HighContrast_MutedAndDisabled_DistinctFromBackground()
    {
        // Review-P2 S9: Mit Muted = Schwarz waren Alles-markieren unsichtbar und deaktivierte Knoepfe wie aktive.
        UiPainter.SetTheme(true, 0, highContrast: true);
        var painter = Golden.Painter();
        int FillAt(UiControl control)
        {
            var pixels = new int[200 * 80];
            control.Draw(new PixelSurface(200, 80, pixels), painter, 0, 0, true);
            return pixels[20 * 200 + 80];
        }
        int enabled = FillAt(new UiButton("", () => { }) { Bounds = new(0, 0, 160, 40) });
        int disabled = FillAt(new UiButton("", () => { }) { Bounds = new(0, 0, 160, 40), Enabled = false });
        Assert.AreEqual(UiPainter.Muted, enabled);
        Assert.AreEqual(UiPainter.Background, disabled);
        Assert.AreNotEqual(enabled, disabled);

        var box = new UiTextBox(40, painter: painter) { Bounds = new(0, 0, 200, 80), Focused = true };
        box.SetText("Kontrast");
        box.SelectAll();
        var boxPixels = new int[200 * 80];
        box.Draw(new PixelSurface(200, 80, boxPixels), painter, 0, 0, true);
        int selected = 0;
        for (int y = 6; y < 6 + painter.GlyphHeight; y++)
            for (int x = 6; x < 6 + 8 * painter.GlyphWidth; x++)
                if (boxPixels[y * 200 + x] == UiPainter.Muted) selected++;
        Assert.IsTrue(selected > 0, "Markierung sichtbar");
        Assert.AreNotEqual(UiPainter.Background, UiPainter.Muted);
    }

    [TestMethod]
    public void HighContrast_Off_PaletteAsBefore()
    {
        // Werte vor S9, hier bewusst abgeschrieben: Die Palette ohne hohen Kontrast darf sich durch S9 nicht verschieben.
        uint[] darkAccents = [0xff3daee9, 0xff3cc8b4, 0xffa98ae6, 0xfff08a4b, 0xffe46aa6, 0xffb5bdc8];
        uint[] lightAccents = [0xff1a73b5, 0xff0f7f72, 0xff6d4fc2, 0xffc2410c, 0xffb0306f, 0xff4b5563];
        foreach (bool dark in new[] { true, false })
            for (int accent = 0; accent < darkAccents.Length; accent++)
            {
                UiPainter.SetTheme(true, 0, highContrast: true);
                UiPainter.SetTheme(dark, accent);
                string at = $"dark={dark} accent={accent}";
                int background = C(dark ? 0xff22272f : 0xffffffff), accentColor = C(dark ? darkAccents[accent] : lightAccents[accent]);
                Assert.AreEqual(dark, UiPainter.Dark, at);
                Assert.AreEqual(background, UiPainter.Background, at);
                Assert.AreEqual(C(dark ? 0xff1c2027 : 0xfff0f2f5), UiPainter.Panel, at);
                Assert.AreEqual(C(dark ? 0xffe6e8eb : 0xff1e2329), UiPainter.Foreground, at);
                Assert.AreEqual(C(dark ? 0xffa3abb6 : 0xff5d6672), UiPainter.Secondary, at);
                Assert.AreEqual(C(dark ? 0xff3a414c : 0xffc9cfd7), UiPainter.Border, at);
                Assert.AreEqual(C(dark ? 0xff2c323c : 0xffe9ecf0), UiPainter.Muted, at);
                Assert.AreEqual(accentColor, UiPainter.Accent, at);
                Assert.AreEqual(C(dark ? 0xff0b1a24 : 0xffffffff), UiPainter.AccentText, at);
                Assert.AreEqual(UiPainter.Mix(accentColor, background, 24), UiPainter.Selection, at);
                Assert.AreEqual(C(dark ? 0xffef6b6b : 0xffb42318), UiPainter.Danger, at);
                Assert.AreEqual(C(dark ? 0xff5fd08a : 0xff1f6f43), UiPainter.Success, at);
                Assert.AreEqual(C(dark ? 0xffe8b04a : 0xff9a5b00), UiPainter.Warning, at);
            }
    }

    [TestMethod]
    public void Page_Toggle_SavesAndApplies()
    {
        var preferences = new DesktopPreferences(new FileService(root));
        Assert.IsTrue(preferences.Apply(preferences.Settings with { Dark = false, Accent = 3 }).IsOK());
        var app = new SettingsApp(Golden.Painter(), preferences, null, () => 0, page: "bedienhilfen");
        Assert.AreEqual("bedienhilfen", app.PageId);
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        var box = app.PageOf<AccessibilityPage>().highContrast;
        Assert.IsTrue(box.Enabled);
        Assert.IsFalse(box.Checked);

        Click(app, box);
        Assert.IsTrue(preferences.Settings.HighContrast);
        Assert.IsTrue(box.Checked);
        Assert.AreEqual(C(0xff000000), UiPainter.Background);
        Assert.AreEqual(C(0xffffff00), UiPainter.Accent);
        Assert.IsFalse(preferences.StatusIsError, preferences.Status);
        string saved = File.ReadAllText(Path.Combine(root, DesktopPreferences.FileName));
        StringAssert.Contains(saved, "highContrast=True");
        // Farbschema und Akzent bleiben gespeichert und gelten wieder, sobald der Kontrast aus ist.
        StringAssert.Contains(saved, "dark=False");
        StringAssert.Contains(saved, "accent=3");

        // Neu geladen (naechste Anmeldung) gilt die Wahl weiter.
        UiPainter.SetTheme(true, 0);
        var reloaded = new DesktopPreferences(new FileService(root));
        Assert.IsTrue(reloaded.Settings.HighContrast);
        Assert.AreEqual(C(0xff000000), UiPainter.Background);

        Click(app, box);
        Assert.IsFalse(preferences.Settings.HighContrast);
        Assert.IsFalse(UiPainter.Dark);
        Assert.AreEqual(C(0xffffffff), UiPainter.Background);
        Assert.IsFalse(File.ReadAllText(Path.Combine(root, DesktopPreferences.FileName)).Contains("highContrast"));
    }

    [TestMethod]
    public void Page_Space_Toggles()
    {
        var preferences = new DesktopPreferences(new FileService(root));
        var app = new SettingsApp(Golden.Painter(), preferences, null, () => 0, page: "bedienhilfen");
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        var box = app.PageOf<AccessibilityPage>().highContrast;
        // Fokus per Tab aus der Seitenleiste auf das Kaestchen, dann Leertaste.
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.IsTrue(box.Focused);
        app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Space));
        Assert.IsTrue(preferences.Settings.HighContrast);
    }

    [TestMethod]
    public void Login_AfterHighContrastUser_KeepsLoginTheme()
    {
        var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            IsDataMounted = () => true,
            SetupWindowOpen = true,
        };
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", "bedienhilfen-kennwort-1")()().IsOK());
        // Der Benutzer hat hohen Kontrast gewaehlt; der Anmeldebildschirm ist hell mit Akzent 2.
        File.WriteAllText(Path.Combine(root, DesktopPreferences.FileName), "version=2\ndark=True\naccent=0\nhighContrast=True\n");
        var identity = accounts.CreateSession();
        var files = new FileService(root, access: accounts.Access, session: identity);
        ShellService? shell = null;
        shell = new ShellService(
            [.. new AccountShellCommands(accounts, identity, files, prepare => shell!.BeginSecretInput(prepare), false,
                name => shell!.HasCommand(name)).Commands],
            authorize: command => accounts.Authorize(identity, command));
        var font = Golden.Font();
        var surface = new PixelSurface(1024, 768, new int[1024 * 768]);
        var desktop = new Desktop(1024, 768, font.Data, font.Width, font.Height, () => new ShellService(), () => new FileService(root),
            session: new DesktopSession(accounts, shell, identity), getUtcNow: () => DesktopScenario.FixedUtc);
        Assert.IsTrue(desktop.LoginPreferences!.Apply(admin, new LoginSettings { Dark = false, Accent = 2 }).IsOK());
        long milliseconds = 0;
        void Frame()
        {
            desktop.Update(milliseconds += 600);
            desktop.Render(surface, milliseconds, 900, 500, PointerButtons.None);
        }

        Frame();
        Assert.IsFalse(UiPainter.Dark, "Anmeldebildschirm mit eigenem hellen Schema");
        Assert.AreEqual(UiPainter.AccentPreview(2), UiPainter.Accent);
        identity.LoginAs(admin);
        Frame();
        Assert.AreEqual(C(0xff000000), UiPainter.Background, "Nach der Anmeldung gilt der hohe Kontrast des Benutzers.");
        Assert.AreEqual(C(0xffffff00), UiPainter.Accent);
        identity.Logout();
        Frame();
        Assert.IsFalse(UiPainter.Dark, "Nach dem Abmelden wieder das Schema des Anmeldebildschirms");
        Assert.AreNotEqual(C(0xffffff00), UiPainter.Accent);
        Assert.AreEqual(C(0xffffffff), UiPainter.Background);
    }

    [TestMethod]
    public void Page_Golden_At16x32()
    {
        // Aus der Datei geladen statt per Apply: Die Statuszeile nennt sonst den zufaelligen Testpfad.
        File.WriteAllText(Path.Combine(root, DesktopPreferences.FileName), "version=2\ndark=True\naccent=0\nhighContrast=True\n");
        var preferences = new DesktopPreferences(new FileService(root));
        Assert.AreEqual("Einstellungen geladen", preferences.Status);
        var app = new SettingsApp(Golden.Painter(), preferences, null, () => 0, page: "bedienhilfen");
        var pixels = new int[1024 * 655];
        app.Draw(new PixelSurface(1024, 655, pixels), 0, 0, 1024, 655, true);
        Golden.Check("einstellungen-kontrast", 1024, 655, pixels);
    }

    private static void Click(SettingsApp app, UiControl control)
    {
        var b = control.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
    }
}
