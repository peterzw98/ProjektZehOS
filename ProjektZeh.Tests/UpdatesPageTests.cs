using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;
using ProjektZeh.Update;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S8: Seite „Updates“ der Einstellungen und Belegt-Schutz des UpdateControllers.</summary>
[TestClass]
[DoNotParallelize]
public sealed class UpdatesPageTests
{
    // Dasselbe signierte Testmanifest wie UpdateServiceTests (Version 0.2.0, Kernel 42 Bytes 'x').
    private const string Manifest = "zehos-update 1\nversion=0.2.0\nkernel=ProjektZeh-0.2.0.elf\nsize=42\nsha256=2b2573d5ea0b352e24bebd015f3fe83693a5b81a6252cf811b65dcf6a5037def\n";
    private const string Signature = "dGQpBJA1RBv/Yjx/Bnw3ZkSnImOIy2daZA7lpy8A8wjHKyVLlnFv6V9ZGjJNdukmjHREcyNAdgkwIwp/NSeTCw==";

    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!, user = null!;
    private Source source = null!;
    private Target target = null!;
    private UpdateController updates = null!;
    private List<string> power = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-updates-page-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = NetworkPreferencesTests.CreateAccounts(root);
        (admin, user) = NetworkPreferencesTests.SetupAdminAndUser(accounts);
        source = new Source();
        target = new Target();
        updates = new UpdateController(new(0, 1, 0), _ => source, target, root);
        power = [];
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private SettingsServices Services(UserSession actor) => new()
    {
        Accounts = accounts, Actor = actor, Updates = updates,
        Authorize = command => accounts.Authorize(actor, command),
        RunPower = command => { power.Add(command); return false; },
    };

    private SettingsApp App(SettingsServices services)
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, services, "updates");
        Draw(app);
        return app;
    }

    private static void Draw(SettingsApp app) => app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);

    private static void Click(SettingsApp app, UiControl control)
    {
        var b = control.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
    }

    private static void Key(SettingsApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    // Rueckfrage bestaetigen: Fokus liegt auf "Abbrechen", Tab wechselt auf "Installieren".
    private static void Confirm(SettingsApp app)
    {
        Draw(app);
        Key(app, PhysicalKey.Tab);
        Key(app, PhysicalKey.Enter);
    }

    private static UpdatesPage Checked(SettingsApp app)
    {
        var page = app.PageOf<UpdatesPage>();
        Click(app, page.check);
        Assert.IsFalse(page.StatusIsError, page.Status);
        return page;
    }

    [TestMethod]
    public void Page_HiddenWithoutUpdates()
    {
        CollectionAssert.Contains(App(Services(admin)).SidebarIds(), "updates");
        foreach (var services in new[] { Services(admin) with { Updates = null }, Services(admin) with { Accounts = null },
                     Services(admin) with { Actor = null }, Services(user), new SettingsServices() })
        {
            var app = App(services);
            CollectionAssert.DoesNotContain(app.SidebarIds(), "updates");
            Assert.AreEqual("anzeige", app.PageId);
        }
    }

    [TestMethod]
    public void Check_NewerVersion_EnablesInstall()
    {
        var app = App(Services(admin));
        var page = app.PageOf<UpdatesPage>();
        Assert.IsFalse(page.install.Enabled, "Installieren erst nach erfolgreicher Suche");
        Assert.IsFalse(page.restart.Enabled);
        Click(app, page.check);
        Assert.AreEqual("Update 0.2.0 verfügbar (42 Bytes).", page.Status);
        Assert.IsTrue(page.install.Enabled);
        Assert.AreEqual(0, target.Replacements);
        app.Select("anzeige");
        Assert.IsFalse(page.check.Enabled);
        Assert.IsFalse(page.install.Enabled);
    }

    [TestMethod]
    public void Check_Fails_ShowsMessage_InstallStaysDisabled()
    {
        source.Files["update-manifest.sig"][0] ^= 1;
        var app = App(Services(admin));
        var page = app.PageOf<UpdatesPage>();
        Click(app, page.check);
        Assert.IsTrue(page.StatusIsError);
        Assert.IsFalse(string.IsNullOrEmpty(page.Status));
        Assert.IsFalse(page.install.Enabled);
        // Netzwerk belegt: die Meldung der Quelle erscheint unveraendert.
        source.Files["update-manifest.sig"][0] ^= 1;
        source.Failure = "Netzwerkdienst ist belegt.";
        Click(app, page.check);
        Assert.AreEqual("Netzwerkdienst ist belegt.", page.Status);
        Assert.IsFalse(page.install.Enabled);
    }

    [TestMethod]
    public void Install_Cancelled_DoesNothing()
    {
        var app = App(Services(admin));
        var page = Checked(app);
        Click(app, page.install);
        Assert.IsTrue(page.ConfirmOpen);
        Assert.IsTrue(app.CapturesEscape);
        Draw(app);
        Key(app, PhysicalKey.Escape);
        Assert.IsFalse(page.ConfirmOpen);
        Assert.AreEqual(0, target.Replacements);
        // "Abbrechen" mit Enter (Anfangsfokus) wirkt genauso.
        Click(app, page.install);
        Draw(app);
        Key(app, PhysicalKey.Enter);
        Assert.IsFalse(page.ConfirmOpen);
        Assert.AreEqual(0, target.Replacements);
        Assert.IsTrue(page.install.Enabled);
    }

    [TestMethod]
    public void Install_Success_OffersRestart()
    {
        var app = App(Services(admin));
        var page = Checked(app);
        Click(app, page.install);
        Confirm(app);
        Assert.AreEqual(1, target.Replacements);
        Assert.AreEqual("0.2.0", target.Version);
        Assert.AreEqual(UpdateShellCommands.InstalledMessage, page.Status);
        Assert.IsFalse(page.StatusIsError);
        Assert.IsTrue(page.restart.Enabled);
        Assert.IsFalse(page.check.Enabled);
        Assert.IsFalse(page.install.Enabled);
        Assert.AreEqual(0, power.Count);
        Assert.IsFalse(app.HasUnsavedWork, "nach der Installation wieder schliessbar");
        Assert.IsTrue(app.RequestClose());
    }

    [TestMethod]
    public void RequestClose_BeforeAndAfterInstall_Allowed()
    {
        var app = App(Services(admin));
        var page = Checked(app);
        Assert.IsTrue(app.RequestClose());
        Click(app, page.install);
        Confirm(app);
        Assert.IsFalse(page.Installing);
    }

    [TestMethod]
    public void RequestClose_WhileInstalling_Blocked_UntilDone()
    {
        var tasks = new BackgroundTaskService();
        var app = App(Services(admin) with { Tasks = tasks });
        var page = Checked(app);
        Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => { app.Update(0); Draw(app); return page.install.Enabled; }, 5000));
        using var gate = new System.Threading.ManualResetEvent(false);
        source.During = () => gate.WaitOne(5000);
        Click(app, page.install);
        Confirm(app);
        Assert.IsTrue(page.Installing);
        Assert.IsTrue(app.HasUnsavedWork);
        app.Select(app.SidebarIds()[0]);
        Assert.AreNotEqual(page.Id, app.PageId);
        Assert.IsFalse(app.RequestClose());
        Assert.AreEqual(page.Id, app.PageId);
        StringAssert.Contains(page.Status, "Bitte warten");
        Assert.IsTrue(page.StatusIsError);
        gate.Set();
        Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => { app.Update(0); return !page.Installing; }, 5000));
        Assert.IsFalse(app.HasUnsavedWork);
        Assert.IsTrue(app.RequestClose());
    }

    [TestMethod]
    public void Restart_CallsRunPowerOnce()
    {
        var app = App(Services(admin));
        var page = Checked(app);
        Click(app, page.install);
        Confirm(app);
        Click(app, page.restart);
        CollectionAssert.AreEqual(new[] { "reboot" }, power);
        // Ohne RunPower (z. B. ohne Desktop) bleibt der Knopf aus.
        var bare = App(Services(admin) with { RunPower = null, Updates = new UpdateController(new(0, 1, 0), _ => source, new Target(), root) });
        var other = Checked(bare);
        Click(bare, other.install);
        Confirm(bare);
        Assert.IsFalse(other.restart.Enabled);
    }

    [TestMethod]
    public void Install_WhileShellUpdateRuns_Rejected()
    {
        var shell = new UpdateShellCommands(updates, () => true).Commands[0];
        var app = App(Services(admin));
        var page = Checked(app);
        // Waehrend die Shell prueft, versucht die Seite zu installieren.
        source.During = () =>
        {
            source.During = null;
            Click(app, page.install);
            Confirm(app);
        };
        Assert.IsTrue(shell.Execute(["check"], new Output()).IsOK());
        Assert.AreEqual("Update laeuft bereits.", page.Status);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual(0, target.Replacements);
        Assert.IsFalse(updates.IsBusy);
        // Umgekehrt: waehrend die Seite installiert, lehnt die Shell ab.
        ResultErr? fromShell = null;
        source.During = () =>
        {
            source.During = null;
            Assert.IsTrue(updates.IsBusy);
            fromShell = shell.Execute(["install"], new Output());
        };
        Click(app, page.install);
        Confirm(app);
        Assert.AreEqual("Update laeuft bereits.", fromShell!.Message);
        Assert.AreEqual(1, target.Replacements);
        Assert.AreEqual(UpdateShellCommands.InstalledMessage, page.Status);
    }

    [TestMethod]
    public void Check_NotAdmin_ShowsError()
    {
        // chperm update aus: dieselbe Befehlstabelle wie die Shell.
        var denied = App(Services(admin) with { Authorize = _ => ResultErr.CreateFailure(ResultCode.Failure, "Befehl update ist gesperrt.") });
        Click(denied, denied.PageOf<UpdatesPage>().check);
        Assert.AreEqual("Befehl update ist gesperrt.", denied.PageOf<UpdatesPage>().Status);
        Assert.AreEqual(0, source.Reads);
        // Offen fuer einen Administrator, dann verliert die Sitzung die Rolle; Authorize allein laesst durch.
        var app = App(Services(admin) with { Authorize = _ => ResultErr.CreateSuccess() });
        var page = app.PageOf<UpdatesPage>();
        accounts.Lock();
        Click(app, page.check);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual("Updates erfordern Administratorrechte.", page.Status);
        Assert.AreEqual(0, source.Reads);
    }

    [TestMethod]
    public void Controller_BusyRejectsEveryEntry_AndFrees()
    {
        var results = new List<string>();
        source.During = () =>
        {
            source.During = null;
            results.Add(updates.Check().Status.Message);
            results.Add(updates.Install().Message);
            results.Add(updates.InstallOffline("kernel.elf").Message);
            results.Add(updates.SetSource("mirror.example:8000").Message);
        };
        Assert.IsTrue(updates.Check().IsOK());
        CollectionAssert.AreEqual(new[] { "Update laeuft bereits.", "Update laeuft bereits.", "Update laeuft bereits.", "Update laeuft bereits." }, results);
        Assert.IsFalse(updates.IsBusy);
        // Auch nach einer Ausnahme der Quelle ist der Controller wieder frei.
        source.During = () => throw new InvalidOperationException("Quelle");
        Assert.ThrowsException<InvalidOperationException>(() => updates.Check());
        Assert.IsFalse(updates.IsBusy);
    }

    private sealed class Source : IUpdateSource
    {
        public Dictionary<string, byte[]> Files { get; } = new()
        {
            ["update-manifest.txt"] = Encoding.UTF8.GetBytes(Manifest),
            ["update-manifest.sig"] = Convert.FromBase64String(Signature),
            ["ProjektZeh-0.2.0.elf"] = Encoding.ASCII.GetBytes(new string('x', 42)),
        };
        public string? Failure { get; set; }
        public Action? During { get; set; }
        public int Reads { get; private set; }

        public ResultObject<byte[]> Read(string name, int maxBytes)
        {
            Reads++;
            During?.Invoke();
            if (Failure != null) return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.Failure, Failure);
            if (!Files.TryGetValue(name, out byte[]? value)) return ResultObjectFactory.CreateFailure<byte[]>(ResultCode.NotFound, name);
            return value.Length <= maxBytes ? ResultObjectFactory.CreateSuccess(value)
                : ResultObjectFactory.CreateFailure<byte[]>(ResultCode.InvalidArgument, "zu gross");
        }
    }

    private sealed class Target : IUpdateTarget
    {
        public int Replacements { get; private set; }
        public string? Version { get; private set; }
        public ResultObject<string> ReadVersion() => ResultObjectFactory.CreateSuccess<string>(null);
        public ResultErr ReplaceKernel(byte[] kernel, bool rotateBackup) { Replacements++; return ResultErr.CreateSuccess(); }
        public ResultErr WriteVersion(string version) { Version = version; return ResultErr.CreateSuccess(); }
        public ResultErr Persist() => ResultErr.CreateSuccess();
    }

    private sealed class Output : ITextOutput
    {
        public void WriteLine(string text) { }
        public void Clear() { }
    }
}
