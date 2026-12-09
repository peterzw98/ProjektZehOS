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
public sealed class KontoPageTests
{
    private string root = "";
    private Func<ResultErr>? pending;
    private string? passwordSeen, renameSeen;
    private bool loggedOut;
    private ResultErr outcome = ResultErr.CreateSuccess();

    [TestInitialize]
    public void Create() { root = Path.Combine(Path.GetTempPath(), "zehos-konto-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root); }
    [TestCleanup]
    public void Remove() { Directory.Delete(root, true); UiPainter.SetTheme(true, 0); }

    private KontoDienst Dienst() => new(() => "anna", () => "/home/anna", false,
        (old, next) => { passwordSeen = old + ">" + next; return () => () => outcome; },
        (name, pw) => { renameSeen = name + ":" + pw; return () => () => outcome; },
        work => { var apply = work(); pending = apply; return ResultErr.CreateSuccess(); },
        () => { var p = pending; pending = null; return p?.Invoke(); },
        () => loggedOut = true);

    private SettingsApp App(UiPainter painter) =>
        new(painter, new DesktopPreferences(new FileService(root)), null, () => 0, new SettingsServices { Konto = Dienst() });

    private static void Press(SettingsApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    private static void Click(SettingsApp app, UiButton button)
    {
        var b = button.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
    }

    private static SettingsApp OnKonto(SettingsApp app)
    {
        app.Select("konto");
        Assert.AreEqual("konto", app.PageId);
        return app;
    }

    private static void Draw(SettingsApp app, int[] pixels, int w, int h) => app.Draw(new PixelSurface(w, h, pixels), 0, 0, w, h, true);

    [TestMethod]
    public void DrawWithOffsetEqualsShiftedDraw16x32()
    {
        const int w = 1024, h = 720, dx = 40, dy = 24;
        var app = OnKonto(App(new UiPainter(new byte[256 * 64], 16, 32)));
        for (int view = 0; view < 2; view++)
        {
            if (view == 1) Click(app, app.PageOf<KontoPage>().toPassword);
            var a = new int[w * h]; var b = new int[(w + dx) * (h + dy)];
            app.Draw(new PixelSurface(w, h, a), 0, 0, w, h, true);
            app.Draw(new PixelSurface(w + dx, h + dy, b), dx, dy, w, h, true);
            for (int row = 0; row < h; row++)
                for (int col = 0; col < w; col++)
                    Assert.AreEqual(a[row * w + col], b[(row + dy) * (w + dx) + col + dx], $"Ansicht {view}: Pixel {col},{row} weicht ab");
        }
    }

    [TestMethod]
    public void AllControlsFitAt1024x720AndGoldenViews()
    {
        var app = OnKonto(App(Golden.Painter()));
        const int w = 1024, h = 720;
        var pixels = new int[w * h];
        Draw(app, pixels, w, h);
        foreach (var b in app.PageOf<KontoPage>().AllBounds())
            Assert.IsTrue(b.X >= 0 && b.X + b.Width <= w && b.Y >= 0 && b.Y + b.Height <= app.StatusTop, $"{b} nicht vollstaendig sichtbar");
        Golden.Check("einstellungen-konto", w, h, pixels);
        Click(app, app.PageOf<KontoPage>().toPassword);
        Draw(app, pixels, w, h);
        Golden.Check("einstellungen-konto-kennwort", w, h, pixels);
        Click(app, app.PageOf<KontoPage>().back);
        Click(app, app.PageOf<KontoPage>().toRename);
        app.PageOf<KontoPage>().newName.SetText("berta"); app.PageOf<KontoPage>().renamePassword.SetText("geheim");
        Click(app, app.PageOf<KontoPage>().next);
        Draw(app, pixels, w, h);
        Golden.Check("einstellungen-konto-umbenennen", w, h, pixels);
    }

    [TestMethod]
    public void PasswordChangeRunsInBackgroundAndShowsResult()
    {
        var app = OnKonto(App(new UiPainter(new byte[4096], 8, 16)));
        var konto = app.PageOf<KontoPage>();
        Click(app, konto.toPassword);
        konto.oldPassword.SetText("altaltaltalt1"); konto.newPassword.SetText("neuneuneuneu1"); konto.repeat.SetText("anders");
        Click(app, konto.savePassword);
        Assert.IsNull(passwordSeen, "Ungleiche Wiederholung darf nichts starten.");
        Assert.IsTrue(konto.IsError);
        konto.repeat.SetText("neuneuneuneu1");
        Click(app, konto.savePassword);
        Assert.AreEqual("altaltaltalt1>neuneuneuneu1", passwordSeen);
        app.Update(0);
        Assert.IsFalse(konto.IsError);
        StringAssert.Contains(konto.Status, "Kennwort geaendert");
        Assert.AreEqual("", konto.newPassword.Text, "Kennwoerter werden nach dem Vorgang verworfen.");
    }

    [TestMethod]
    public void WrongPasswordShowsErrorAndRenameNeedsConfirmation()
    {
        var app = OnKonto(App(new UiPainter(new byte[4096], 8, 16)));
        var konto = app.PageOf<KontoPage>();
        Click(app, konto.toRename);
        konto.newName.SetText("berta"); konto.renamePassword.SetText("falsch");
        Click(app, konto.next);
        Assert.IsNull(renameSeen, "Vor der Bestaetigung wird nichts gestartet.");
        outcome = ResultErr.CreateFailure(ResultCode.Failure, "Zugriff verweigert");
        Click(app, konto.confirm);
        Assert.AreEqual("berta:falsch", renameSeen);
        app.Update(0);
        Assert.IsTrue(konto.IsError);
        Assert.AreEqual("Zugriff verweigert", konto.Status);
    }

    [TestMethod]
    public void LogoutButtonLogsOut()
    {
        var app = OnKonto(App(new UiPainter(new byte[4096], 8, 16)));
        Draw(app, new int[1024 * 720], 1024, 720);
        Click(app, app.PageOf<KontoPage>().logout);
        Assert.IsTrue(loggedOut);
    }

    [TestMethod]
    public void DesktopPollsPasswordJobAfterSettingsWindowClosed()
    {
        using var scenario = new DesktopScenario(withLogin: true);
        scenario.Line(DesktopScenario.AdminPassword);
        scenario.WaitForPassword();
        Assert.IsTrue(scenario.Desktop.OpenSettings());
        var window = scenario.Desktop.Windows.ActiveWindow!;
        var app = OnKonto((SettingsApp)window.Application);
        var konto = app.PageOf<KontoPage>();
        Draw(app, new int[1024 * 720], 1024, 720);
        Click(app, konto.toPassword);
        konto.oldPassword.SetText(DesktopScenario.AdminPassword); konto.newPassword.SetText("neues-kennwort-123"); konto.repeat.SetText("neues-kennwort-123");
        Click(app, konto.savePassword);
        scenario.Desktop.Windows.RequestClose(window);
        scenario.WaitForPassword();
        scenario.Frame();
        Assert.IsFalse(scenario.LoginShell!.IsBusy, "Ohne Fenster muss der Desktop die Arbeit uebernehmen.");
        Assert.IsTrue(scenario.Desktop.Windows.Count == 0 || scenario.Desktop.Windows.ActiveWindow?.Application is not SettingsApp);
    }

    [TestMethod]
    public void IdentityChangeDropsOpenPasswordJobPoll()
    {
        using var scenario = new DesktopScenario(withLogin: true);
        scenario.Line(DesktopScenario.AdminPassword);
        scenario.WaitForPassword();
        const System.Reflection.BindingFlags f = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var poll = typeof(Desktop).GetField("kontoPoll", f)!;
        var result = typeof(Desktop).GetField("kontoResult", f)!;
        poll.SetValue(scenario.Desktop, new Func<ResultErr?>(() => ResultErr.CreateSuccess()));
        scenario.Identity!.LoginAs(scenario.Identity);
        scenario.Frame();
        Assert.IsNull(poll.GetValue(scenario.Desktop));
        Assert.IsNull(result.GetValue(scenario.Desktop), "Alt-Auftrag darf nach Sitzungswechsel kein Ergebnis liefern.");
    }
}
