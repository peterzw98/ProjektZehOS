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

/// <summary>Bedienbarkeit S3: Seite „Netzwerk“ der Einstellungen.</summary>
[TestClass]
[DoNotParallelize]
public sealed class NetworkPageTests
{
    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!, user = null!;
    private NetworkPreferences preferences = null!;
    private FakeNetwork network = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-network-page-{Guid.NewGuid():N}");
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
        Authorize = command => accounts.Authorize(actor, command),
    };

    private SettingsApp App(SettingsServices services)
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, services, "netzwerk");
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        return app;
    }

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

    private static NetworkPage EnterStatic(SettingsApp app, NetworkSettings values)
    {
        var page = app.PageOf<NetworkPage>();
        if (page.dhcp.Checked) Click(app, page.dhcp);
        Assert.IsFalse(page.dhcp.Checked);
        Type(app, page.address, values.Address); Type(app, page.mask, values.Mask);
        Type(app, page.gateway, values.Gateway); Type(app, page.dns, values.Dns);
        return page;
    }

    private static NetworkSettings Wanted() => NetworkPreferencesTests.Static() with { TimeServer = NetworkAutoConfiguration.TimeServer };

    [TestMethod]
    public void Page_HiddenWithoutService()
    {
        Assert.AreEqual("netzwerk", App(Services(admin)).PageId);
        CollectionAssert.Contains(App(Services(admin)).SidebarIds(), "netzwerk");
        foreach (var services in new[] { Services(admin) with { Network = null }, Services(admin) with { NetworkPreferences = null },
                     Services(admin) with { Accounts = null }, Services(admin) with { Actor = null }, Services(user), new SettingsServices() })
        {
            var app = App(services);
            CollectionAssert.DoesNotContain(app.SidebarIds(), "netzwerk");
            Assert.AreEqual("anzeige", app.PageId);
        }
    }

    [TestMethod]
    public void Dhcp_Checked_DisablesAddressFields()
    {
        network.Details = new("e1000", "52:54:00:12:34:56", "10.0.2.15", "255.255.255.0", "10.0.2.2", ["10.0.2.3"]);
        var app = App(Services(admin));
        var page = app.PageOf<NetworkPage>();
        Assert.IsTrue(page.dhcp.Checked);
        // Vorschlag aus dem Adapter, aber gesperrt, solange DHCP gewaehlt ist.
        Assert.AreEqual("10.0.2.15", page.address.Text);
        Assert.AreEqual("10.0.2.3", page.dns.Text);
        foreach (var box in new[] { page.address, page.mask, page.gateway, page.dns }) Assert.IsFalse(box.Enabled);
        Click(app, page.dhcp);
        foreach (var box in new[] { page.address, page.mask, page.gateway, page.dns }) Assert.IsTrue(box.Enabled);
        Click(app, page.dhcp);
        Assert.IsFalse(page.address.Enabled);
        Assert.IsFalse(page.cancel.Enabled, "Abbrechen nur, solange ein Auftrag laeuft");
        // Eine nicht gewaehlte Seite sperrt alles.
        app.Select("anzeige");
        Assert.IsFalse(page.dhcp.Enabled);
        Assert.IsFalse(page.apply.Enabled);
    }

    [TestMethod]
    public void Apply_InvalidAddress_ShowsError_NothingExecuted()
    {
        var app = App(Services(admin));
        var page = EnterStatic(app, Wanted() with { Mask = "255.0.255.0" });
        Click(app, page.apply);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "Subnetzmaske");
        Type(app, page.mask, "255.255.255.0"); Type(app, page.address, "10.0.0");
        Click(app, page.apply);
        StringAssert.Contains(page.Status, "IPv4");
        Assert.AreEqual(0, network.Calls.Count);
        Assert.IsFalse(File.Exists(Path.Combine(root, NetworkPreferences.FileName)));
    }

    [TestMethod]
    public void Apply_Static_ExecutesAndSaves()
    {
        var app = App(Services(admin));
        var page = EnterStatic(app, Wanted());
        Click(app, page.apply);
        CollectionAssert.AreEqual(new[] { "static 192.168.10.20 255.255.255.0 192.168.10.1 192.168.10.2" }, network.Calls);
        Assert.IsFalse(page.StatusIsError, page.Status);
        StringAssert.Contains(page.Status, "Gespeichert");
        Assert.AreEqual(Wanted(), preferences.Settings);
        var reloaded = new NetworkPreferences(accounts);
        Assert.IsTrue(reloaded.Load().IsOK());
        Assert.AreEqual(Wanted(), reloaded.Settings);

        // Neu geoeffnet zeigt die Seite die gespeicherte Wahl; zurueck auf DHCP fuehrt dhcp aus und speichert.
        var again = App(Services(admin));
        var second = again.PageOf<NetworkPage>();
        Assert.IsFalse(second.dhcp.Checked);
        Assert.AreEqual("192.168.10.20", second.address.Text);
        Click(again, second.dhcp);
        Click(again, second.apply);
        Assert.AreEqual("dhcp", network.Calls[^1]);
        Assert.IsTrue(preferences.Settings.Dhcp);
    }

    [TestMethod]
    public void Apply_ServiceFails_DoesNotSave()
    {
        network.Result = ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "Kein betriebsbereiter Netzwerkadapter.");
        var app = App(Services(admin));
        var page = EnterStatic(app, Wanted());
        Click(app, page.apply);
        Assert.AreEqual(1, network.Calls.Count);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual("Kein betriebsbereiter Netzwerkadapter.", page.Status);
        Assert.IsTrue(preferences.Settings.Dhcp);
        Assert.IsFalse(File.Exists(Path.Combine(root, NetworkPreferences.FileName)));
    }

    [TestMethod]
    public void Apply_DhcpFails_StillSavesDhcp()
    {
        var first = App(Services(admin));
        Click(first, EnterStatic(first, Wanted()).apply);
        Assert.IsFalse(preferences.Settings.Dhcp);
        network.Result = ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "Kein Lease.");
        var app = App(Services(admin));
        var page = app.PageOf<NetworkPage>();
        Click(app, page.dhcp);
        Click(app, page.apply);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "DHCP fehlgeschlagen, Einstellung gespeichert");
        Assert.IsTrue(preferences.Settings.Dhcp);
    }

    [TestMethod]
    public void Apply_NotAdmin_ShowsError()
    {
        // Die Seite war fuer einen Administrator offen; danach verliert die Sitzung die Rolle (Rolle geaendert, abgemeldet).
        // Authorize laesst net durch (net ist kein Administratorbefehl); die Rolle prueft die Seite selbst.
        var app = App(Services(admin) with { Authorize = _ => ResultErr.CreateSuccess() });
        var page = EnterStatic(app, Wanted());
        accounts.Lock();
        Click(app, page.apply);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual("Nur Administratoren ändern das Netzwerk.", page.Status);
        Assert.AreEqual(0, network.Calls.Count);
        Assert.IsTrue(preferences.Settings.Dhcp);
    }

    [TestMethod]
    public void Apply_CommandDenied_ShowsError()
    {
        // chperm net aus: dieselbe Befehlstabelle wie die Shell (SE1).
        var app = App(Services(admin) with { Authorize = _ => ResultErr.CreateFailure(ResultCode.Failure, "Befehl net ist gesperrt.") });
        var page = EnterStatic(app, Wanted());
        Click(app, page.apply);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual("Befehl net ist gesperrt.", page.Status);
        Assert.AreEqual(0, network.Calls.Count);
    }

    [TestMethod]
    public void Apply_RunsInBackground_CancelStopsAndDoesNotSave()
    {
        var tasks = new ProjektZeh.Scheduling.BackgroundTaskService();
        using var entered = new ManualResetEventSlim();
        network.Work = token =>
        {
            entered.Set();
            token.WaitHandle.WaitOne(5000);
            return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "DHCP abgebrochen.");
        };
        var app = App(Services(admin) with { Tasks = tasks });
        var page = app.PageOf<NetworkPage>();
        Click(app, page.apply);
        Assert.IsTrue(entered.Wait(2000));
        Assert.IsTrue(page.IsBusy);
        Assert.AreEqual("DHCP läuft ...", page.Status);
        Assert.IsTrue(page.cancel.Enabled);
        Assert.IsFalse(page.apply.Enabled);
        Click(app, page.cancel);
        Assert.IsTrue(SpinWait.SpinUntil(() => { app.Update(0); return !page.IsBusy; }, 3000));
        Assert.IsTrue(page.StatusIsError);
        Assert.IsFalse(File.Exists(Path.Combine(root, NetworkPreferences.FileName)));
        Assert.IsTrue(tasks.StopAll(2000));
    }

    private sealed class FakeNetwork : INetworkService
    {
        public readonly List<string> Calls = [];
        public ResultObject<string> Result = ResultObjectFactory.CreateSuccess("gesetzt.");
        public Func<CancellationToken, ResultObject<string>>? Work;
        public NetworkDetails? Details { get; set; }
        public NetworkStatus Status => new(true, true, Details?.Address);
        public ResultObject<string> Execute(string operation, string[] arguments, CancellationToken cancellation)
        {
            lock (Calls) Calls.Add(arguments.Length == 0 ? operation : operation + " " + string.Join(' ', arguments));
            return Work?.Invoke(cancellation) ?? Result;
        }
    }
}
