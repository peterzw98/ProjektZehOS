using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S4: Seite „Datum & Zeit“ der Einstellungen.</summary>
[TestClass]
[DoNotParallelize]
public sealed class TimePageTests
{
    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!, user = null!;
    private NetworkPreferences preferences = null!;
    private FakeNetwork network = null!;
    private DateTime utc = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-time-page-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = NetworkPreferencesTests.CreateAccounts(root);
        (admin, user) = NetworkPreferencesTests.SetupAdminAndUser(accounts);
        preferences = new NetworkPreferences(accounts);
        network = new FakeNetwork();
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private SettingsServices Services(UserSession actor) => new()
    {
        Accounts = accounts, Actor = actor, Network = network, NetworkPreferences = preferences,
        Authorize = command => accounts.Authorize(actor, command), UtcNow = () => utc,
    };

    private SettingsApp App(SettingsServices services)
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, services, "zeit");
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

    private static void Type(SettingsApp app, UiTextBox box, string text)
    {
        Click(app, box);
        box.SetText(text);
    }

    [TestMethod]
    public void Page_HiddenWithoutServiceOrForNormalUser()
    {
        CollectionAssert.Contains(App(Services(admin)).SidebarIds(), "zeit");
        foreach (var services in new[] { Services(admin) with { Network = null }, Services(admin) with { NetworkPreferences = null },
                     Services(user), new SettingsServices() })
        {
            var app = App(services);
            CollectionAssert.DoesNotContain(app.SidebarIds(), "zeit");
            Assert.AreEqual("anzeige", app.PageId);
        }
    }

    [TestMethod]
    public void Time_ShowsLocalTime()
    {
        var page = App(Services(admin)).PageOf<TimePage>();
        Assert.AreEqual("04:04", page.TimeText);
        Assert.AreEqual("Freitag, 2. Januar 2026", page.DateText);
        Assert.AreEqual(NetworkAutoConfiguration.TimeServer, page.server.Text);
    }

    [TestMethod]
    public void Time_RereadOnlyAtMinuteChange()
    {
        var app = App(Services(admin));
        var page = app.PageOf<TimePage>();
        app.Update(1000);                       // plant den naechsten Lesezeitpunkt: 55 s nach 03:04:05
        utc = utc.AddSeconds(54);
        app.Update(2000);
        Assert.AreEqual("04:04", page.TimeText);
        utc = utc.AddSeconds(2);
        app.Update(1000 + 55_000);
        Assert.AreEqual("04:05", page.TimeText);
    }

    [TestMethod]
    public void Sync_RunsTimeOperationWithServer()
    {
        var app = App(Services(admin));
        var page = app.PageOf<TimePage>();
        Type(app, page.server, "ntp.example.org");
        // Der Abgleich stellt die Uhr; danach liest die Seite sie neu.
        network.Work = _ => { utc = utc.AddHours(2); return ResultObjectFactory.CreateSuccess("Zeit gestellt."); };
        Click(app, page.sync);
        CollectionAssert.AreEqual(new[] { "time ntp.example.org" }, network.Calls);
        Assert.IsFalse(page.StatusIsError, page.Status);
        Assert.AreEqual("Zeit gestellt. Gespeichert.", page.Status);
        Assert.AreEqual("ntp.example.org", preferences.Settings.TimeServer);
        Assert.IsTrue(preferences.Settings.Dhcp, "die Adresswahl bleibt");
        var reloaded = new NetworkPreferences(accounts);
        Assert.IsTrue(reloaded.Load().IsOK());
        Assert.AreEqual("ntp.example.org", reloaded.Settings.TimeServer);
        Draw(app);
        Assert.AreEqual("06:04", page.TimeText);
    }

    [TestMethod]
    public void Sync_KeepsStoredStaticAddress()
    {
        var stored = NetworkPreferencesTests.Static();
        Assert.IsTrue(preferences.Apply(admin, stored).IsOK());
        var app = App(Services(admin));
        var page = app.PageOf<TimePage>();
        Assert.AreEqual(stored.TimeServer, page.server.Text);
        Type(app, page.server, "10.0.2.2");
        Click(app, page.sync);
        Assert.AreEqual(stored with { TimeServer = "10.0.2.2" }, preferences.Settings);
    }

    [TestMethod]
    public void Sync_Fails_ShowsServiceMessage()
    {
        network.Result = ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "Keine gueltige NTP-Antwort von ntp.example.org.");
        var app = App(Services(admin));
        var page = app.PageOf<TimePage>();
        Type(app, page.server, "ntp.example.org");
        Click(app, page.sync);
        Assert.AreEqual(1, network.Calls.Count);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual("Keine gueltige NTP-Antwort von ntp.example.org.", page.Status);
        Assert.AreEqual(NetworkAutoConfiguration.TimeServer, preferences.Settings.TimeServer);
        Assert.IsFalse(File.Exists(Path.Combine(root, NetworkPreferences.FileName)));
    }

    [TestMethod]
    public void Server_Invalid_NotSaved()
    {
        var app = App(Services(admin));
        var page = app.PageOf<TimePage>();
        foreach (string bad in new[] { "pool ntp.org", "", "ntp_server" })
        {
            Type(app, page.server, bad);
            Click(app, page.sync);
            Assert.IsTrue(page.StatusIsError, bad);
            StringAssert.Contains(page.Status, "Zeitserver ungueltig");
        }
        Assert.AreEqual(0, network.Calls.Count);
        Assert.IsFalse(File.Exists(Path.Combine(root, NetworkPreferences.FileName)));
    }

    [TestMethod]
    public void Sync_CommandDeniedOrNotAdmin_ShowsError()
    {
        var denied = App(Services(admin) with { Authorize = _ => ResultErr.CreateFailure(ResultCode.Failure, "Befehl net ist gesperrt.") });
        var page = denied.PageOf<TimePage>();
        Click(denied, page.sync);
        Assert.AreEqual("Befehl net ist gesperrt.", page.Status);

        var app = App(Services(admin) with { Authorize = _ => ResultErr.CreateSuccess() });
        var second = app.PageOf<TimePage>();
        accounts.Lock();
        Click(app, second.sync);
        Assert.IsTrue(second.StatusIsError);
        Assert.AreEqual("Nur Administratoren gleichen die Zeit ab.", second.Status);
        Assert.AreEqual(0, network.Calls.Count);
    }

    [TestMethod]
    public void Sync_RunsInBackground_CancelDoesNotSave()
    {
        var tasks = new ProjektZeh.Scheduling.BackgroundTaskService();
        using var entered = new ManualResetEventSlim();
        network.Work = token =>
        {
            entered.Set();
            token.WaitHandle.WaitOne(5000);
            return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "abgebrochen.");
        };
        var app = App(Services(admin) with { Tasks = tasks });
        var page = app.PageOf<TimePage>();
        Type(app, page.server, "ntp.example.org");
        Click(app, page.sync);
        Assert.IsTrue(entered.Wait(2000));
        Assert.IsTrue(page.IsBusy);
        Assert.AreEqual("Zeit wird abgeglichen ...", page.Status);
        Assert.IsTrue(page.cancel.Enabled);
        Assert.IsFalse(page.sync.Enabled);
        Assert.IsFalse(page.server.Enabled);
        Click(app, page.cancel);
        Assert.IsTrue(SpinWait.SpinUntil(() => { app.Update(0); return !page.IsBusy; }, 3000));
        Assert.IsTrue(page.StatusIsError);
        Assert.IsFalse(File.Exists(Path.Combine(root, NetworkPreferences.FileName)));
        Assert.IsTrue(tasks.StopAll(2000));
    }

    private sealed class FakeNetwork : INetworkService
    {
        public readonly List<string> Calls = [];
        public ResultObject<string> Result = ResultObjectFactory.CreateSuccess("Zeit gestellt.");
        public Func<CancellationToken, ResultObject<string>>? Work;
        public NetworkStatus Status => new(true, true, "10.0.2.15");
        public ResultObject<string> Execute(string operation, string[] arguments, CancellationToken cancellation)
        {
            lock (Calls) Calls.Add(arguments.Length == 0 ? operation : operation + " " + string.Join(' ', arguments));
            return Work?.Invoke(cancellation) ?? Result;
        }
    }
}
