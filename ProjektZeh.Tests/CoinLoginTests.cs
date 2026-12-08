using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Runtime;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket D: Muenzwurf im Anmeldebild des Desktops mit festem Zufall und zaehlendem Ausschalten.</summary>
[TestClass]
[DoNotParallelize]
public sealed class CoinLoginTests
{
    private const string Password = "coin-login-password-1";
    private const int Width = 1024, Height = 768;
    private string root = null!;
    private AccountService accounts = null!;
    private UserSession identity = null!;
    private FileService files = null!;
    private Desktop desktop = null!;
    private PixelSurface surface = null!;
    private long milliseconds;
    private int shutdowns;
    // Meldungszeilen des Muenzfelds im zuletzt gezeichneten Bild, als Ausschalten gerufen wurde.
    private string[]? linesAtShutdown;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-coin-login-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            IsDataMounted = () => true,
            SetupWindowOpen = true,
        };
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", Password)()().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "bob", false, Password)().IsOK());
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private static Action<byte[]> Random(byte value) => bytes => bytes[0] = value;

    private ResultErr CountShutdown(ResultErr result)
    {
        shutdowns++;
        linesAtShutdown = desktop.Login!.CoinPanel?.TextLines;
        return result;
    }

    private Desktop NewDesktop(Action<byte[]>? random, bool withShutdown = true, ResultErr? shutdownResult = null)
    {
        identity = accounts.CreateSession();
        files = new FileService(root, access: accounts.Access, session: identity);
        ShellService? shell = null;
        shell = new ShellService(
            [.. new AccountShellCommands(accounts, identity, files, prepare => shell!.BeginSecretInput(prepare), false,
                name => shell!.HasCommand(name)).Commands],
            authorize: command => accounts.Authorize(identity, command), files: files);
        var font = Golden.Font();
        surface = new PixelSurface(Width, Height, new int[Width * Height]);
        var result = shutdownResult ?? ResultErr.CreateSuccess();
        Func<ResultErr>? shutdown = withShutdown ? () => CountShutdown(result) : null;
        desktop = new Desktop(Width, Height, font.Data, font.Width, font.Height, () => new ShellService(), () => new FileService(root),
            session: new DesktopSession(accounts, shell, identity, shutdown, random), getUtcNow: () => DesktopScenario.FixedUtc);
        Frame();
        return desktop;
    }

    private LoginScreen Login => desktop.Login!;

    private void SelectBob()
    {
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        Assert.AreEqual("bob", Login.SelectedName);
    }

    private void Click(UiRect bounds)
    {
        int x = bounds.X + bounds.Width / 2, y = bounds.Y + bounds.Height / 2;
        desktop.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    private void OpenCoin()
    {
        Assert.IsTrue(Login.CoinOffered);
        Click(Login.CoinButtonBounds);
        Assert.IsNotNull(Login.CoinPanel, "Klick auf Muenzwurf oeffnet das Muenzfeld.");
    }

    private void Type(string text)
    {
        foreach (char character in text) desktop.Handle(new(InputEventType.Text, Character: character));
    }

    private void Frame(int step = 100)
    {
        desktop.Update(milliseconds += step);
        desktop.Render(surface, milliseconds, 900, 500, PointerButtons.None);
    }

    private void Frames(int count)
    {
        for (int index = 0; index < count; index++) Frame();
    }

    [TestMethod]
    public void Coin_Hidden_WithoutShutdownOrRandom()
    {
        NewDesktop(random: null);
        SelectBob();
        Assert.IsFalse(Login.CoinOffered, "Ohne Zufallsquelle kein Muenzwurf.");
        Click(Login.CoinButtonBounds);
        Assert.IsNull(Login.CoinPanel);

        NewDesktop(Random(0), withShutdown: false);
        SelectBob();
        Assert.IsFalse(Login.CoinOffered, "Ohne Ausschaltweg kein Muenzwurf.");
        Click(Login.CoinButtonBounds);
        Assert.IsNull(Login.CoinPanel);

        NewDesktop(Random(0));
        SelectBob();
        Assert.IsTrue(Login.CoinOffered, "Gegenprobe: mit beidem wird er angeboten.");
    }

    [TestMethod]
    public void Coin_Hidden_ForAdministrator()
    {
        NewDesktop(Random(0));
        Assert.AreEqual("admin", Login.SelectedName);
        Assert.IsFalse(Login.CoinOffered);
        Click(Login.CoinButtonBounds);
        Assert.IsNull(Login.CoinPanel);
        Type("k");
        Frames(20);
        Assert.IsNull(identity.UserId);
        Assert.AreEqual(0, shutdowns);
    }

    [TestMethod]
    public void Coin_Win_LogsInWithoutPassword_NoShutdown()
    {
        NewDesktop(Random(0x00));
        SelectBob();
        OpenCoin();
        Type("k");
        Assert.AreEqual(CoinState.Flipping, Login.CoinPhase);
        Assert.IsTrue(desktop.NeedsAnimation, "Waehrend des Wurfs zeichnet jeder Durchlauf.");
        Frames(14);
        Assert.IsNull(identity.UserId, "Vor Ablauf der Wurfzeit noch gesperrt.");
        Frames(2);
        Assert.AreEqual("bob", identity.UserName);
        Assert.AreEqual(identity.HomeDirectory, files.CurrentDirectory, "cwd wie nach dem login-Befehl");
        Assert.AreEqual(0, shutdowns);
        Assert.IsFalse(desktop.NeedsAnimation);
    }

    [TestMethod]
    public void Coin_Lose_CallsShutdownOnce_StaysLocked()
    {
        NewDesktop(Random(0x01));
        SelectBob();
        OpenCoin();
        Type("k");
        // Nur Update, kein Bild: Ohne gezeichnetes Verloren-Bild wird nicht ausgeschaltet.
        for (int index = 0; index < 20; index++) desktop.Update(milliseconds += 100);
        Assert.AreEqual(CoinState.Lost, Login.CoinPhase);
        Assert.AreEqual(0, shutdowns, "Erst zeichnen, dann ausschalten.");
        Assert.IsTrue(desktop.NeedsAnimation, "Das Verloren-Bild wird ohne Eingabe gezeichnet.");
        Frame();
        Frame();
        Assert.AreEqual(1, shutdowns);
        CollectionAssert.AreEqual(new[] { "Falsch. ZehOS wird", "ausgeschaltet." }, linesAtShutdown,
            "Beim Ausschalten steht das Verloren-Bild auf dem Schirm.");
        Frames(20);
        Assert.AreEqual(1, shutdowns, "Nur einmal je Wurf.");
        Assert.IsNull(identity.UserId);
        Assert.IsFalse(desktop.NeedsAnimation);
        Type("z");
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        Assert.AreEqual(CoinState.Lost, Login.CoinPhase, "Nach dem Wurf kein neuer Tipp und kein Benutzerwechsel.");
    }

    [TestMethod]
    public void Coin_Lose_ShutdownFails_ShowsMessageAndAllowsPasswordLogin()
    {
        NewDesktop(Random(0x01), shutdownResult: ResultErr.CreateFailure(ResultCode.Failure, "Aushaengen von /data fehlgeschlagen."));
        SelectBob();
        OpenCoin();
        Type("k");
        Frames(20);
        Assert.AreEqual(1, shutdowns);
        Assert.IsNull(Login.CoinPanel, "Zurueck zum Kennwortfeld.");
        Assert.AreEqual("Aushaengen von /data fehlgeschlagen.", Login.LastMessage);
        Assert.IsNull(identity.UserId);
        Assert.IsTrue(Login.CoinOffered, "Die Anmeldung bleibt bedienbar, auch der Muenzwurf.");

        Type(Password);
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        var watch = Stopwatch.StartNew();
        while (identity.UserId == null)
        {
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(30), "Kennwortpruefung endet nicht.");
            Frame(16);
        }
        Assert.AreEqual("bob", identity.UserName);
        Assert.AreEqual(1, shutdowns);
    }

    [TestMethod]
    public void Coin_RandomUnavailable_ShowsMessage_NoShutdown()
    {
        NewDesktop(_ => throw new CryptographicException("Keine Zufallsquelle."));
        SelectBob();
        OpenCoin();
        Type("k");
        Assert.AreEqual(CoinState.Choosing, Login.CoinPhase);
        Assert.AreEqual("Kein Muenzwurf: Keine Zufallsquelle.", Login.CoinPanel!.Message);
        Frames(20);
        Assert.AreEqual(0, shutdowns);
        Assert.IsNull(identity.UserId);
        Assert.IsTrue(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
        Assert.IsNull(Login.CoinPanel, "Nach dem Fehler fuehrt Esc zum Kennwortfeld.");
    }

    [TestMethod]
    public void Coin_Escape_ReturnsToPassword()
    {
        var escape = new InputEvent(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape);
        NewDesktop(Random(0x00));
        SelectBob();
        OpenCoin();
        Assert.IsTrue(desktop.HandleEscape(escape));
        Assert.IsNull(Login.CoinPanel);
        Assert.IsFalse(desktop.HandleEscape(escape), "Ohne Muenzfeld wechselt Esc wie bisher zur Textshell.");

        // Benutzerwechsel vor dem Wurf schliesst das Muenzfeld ebenso.
        OpenCoin();
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Up));
        Assert.IsNull(Login.CoinPanel);
        Assert.AreEqual("admin", Login.SelectedName);

        // Nach dem Tipp bleibt das Feld: Esc wird verschluckt, der Wurf endet.
        SelectBob();
        OpenCoin();
        Type("k");
        Assert.IsTrue(desktop.HandleEscape(escape));
        Assert.AreEqual(CoinState.Flipping, Login.CoinPhase);
        Frames(20);
        Assert.AreEqual("bob", identity.UserName);
    }
}
