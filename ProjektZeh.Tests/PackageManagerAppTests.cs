using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Packages;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Packages;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

// Bedienbarkeit S6: Programm „Apps“. Teil von PackageIndex2Tests, um dasselbe signierte Testrepo zu nutzen.
public sealed partial class PackageIndex2Tests
{
    private (AccountService Accounts, UserSession Admin, UserSession User) Accounts()
    {
        string root = Path.Combine(work, "konten");
        Directory.CreateDirectory(root);
        var accounts = NetworkPreferencesTests.CreateAccounts(root);
        var (admin, user) = NetworkPreferencesTests.SetupAdminAndUser(accounts);
        return (accounts, admin, user);
    }

    private static SettingsServices AppServices(AccountService accounts, UserSession actor, PackageOperations? packages,
        BackgroundTaskService? tasks = null, Func<string, ResultErr>? authorize = null) => new()
    {
        Accounts = accounts, Actor = actor, Packages = packages, Tasks = tasks,
        Authorize = authorize ?? (command => accounts.Authorize(actor, command)),
    };

    private static void Draw(PackageManagerApp app) => app.Draw(new PixelSurface(800, 560, new int[800 * 560]), 0, 0, 800, 560, true);

    private static void Click(PackageManagerApp app, UiControl control)
    {
        Draw(app);
        var b = control.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
    }

    private static void Key(PackageManagerApp app, PhysicalKey key) => app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));

    // Fokus der Rueckfrage liegt auf "Abbrechen"; Tab wechselt auf den bestaetigenden Knopf.
    private static void ConfirmDialog(PackageManagerApp app)
    {
        Draw(app);
        Key(app, PhysicalKey.Tab);
        Key(app, PhysicalKey.Enter);
    }

    private static string[] Ids(PackageManagerApp app) => app.Items.Select(item => item.Id).ToArray();

    private PackageManagerApp App(bool administrator = true, BackgroundTaskService? tasks = null, Func<string, ResultErr>? authorize = null,
        Action<string>? step = null)
    {
        var (operations, _, _) = Operations(step);
        var (accounts, admin, user) = Accounts();
        var app = new PackageManagerApp(Golden.Painter(), operations, AppServices(accounts, administrator ? admin : user, operations, tasks, authorize));
        Draw(app);
        return app;
    }

    private static void SelectAndRemove(PackageManagerApp app, string id)
    {
        app.list.Select(Array.IndexOf(Ids(app), id));
        Click(app, app.remove!);
    }

    [TestMethod]
    public void MenuEntry_OnlyWithPackageService()
    {
        var (operations, _, _) = Operations();
        var (accounts, admin, _) = Accounts();
        Desktop Create(PackageOperations? packages) => new(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(work),
            settings: AppServices(accounts, admin, packages));
        var without = Create(null);
        CollectionAssert.DoesNotContain(without.PinCandidates(), "Apps");
        Assert.IsFalse(without.OpenPackages());
        var with = Create(operations);
        CollectionAssert.Contains(with.PinCandidates(), "Apps");
        Assert.IsTrue(with.OpenPackages());
        Assert.IsInstanceOfType<PackageManagerApp>(with.Windows.ActiveWindow!.Application);
    }

    [TestMethod]
    public void OpenPackages_Twice_ActivatesExistingWindow()
    {
        var (operations, _, _) = Operations();
        var (accounts, admin, _) = Accounts();
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(work),
            settings: AppServices(accounts, admin, operations));
        Assert.IsTrue(desktop.OpenPackages());
        var first = desktop.Windows.ActiveWindow!.Application;
        Assert.IsTrue(desktop.OpenSettings());
        Assert.IsTrue(desktop.OpenPackages());
        Assert.AreSame(first, desktop.Windows.ActiveWindow!.Application);
        Assert.AreEqual(2, desktop.Windows.Count);
    }

    [TestMethod]
    public void Lists_InstalledPackages()
    {
        var app = App();
        CollectionAssert.AreEqual(new[] { "app", "libfoo", "musl", "tetris" }, Ids(app));
        Assert.IsTrue(app.Items[2].Native);
        Assert.IsFalse(app.Items[3].Native, "tetris ist ein altes Wasm-Paket.");
        Assert.IsNotNull(app.remove);
        Assert.IsFalse(app.StatusIsError, app.Status);
    }

    [TestMethod]
    public void NormalUser_SeesList_NoRemoveButton()
    {
        var app = App(administrator: false);
        Assert.AreEqual(4, app.Items.Length);
        Assert.IsNull(app.remove);
    }

    [TestMethod]
    public void Remove_Confirmed_RemovesAndRefreshes()
    {
        var app = App();
        SelectAndRemove(app, "tetris");
        Assert.IsTrue(app.ConfirmOpen);
        ConfirmDialog(app);
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsFalse(app.StatusIsError, app.Status);
        Assert.AreEqual("Paket tetris entfernt.", app.Status);
        CollectionAssert.AreEqual(new[] { "app", "libfoo", "musl" }, Ids(app));
    }

    [TestMethod]
    public void Remove_Fails_ShowsMessage()
    {
        var app = App();
        SelectAndRemove(app, "musl");
        ConfirmDialog(app);
        Assert.IsTrue(app.StatusIsError);
        StringAssert.Contains(app.Status, "libfoo");
        CollectionAssert.Contains(Ids(app), "musl");
    }

    [TestMethod]
    public void Remove_CommandDenied_ShowsError()
    {
        var app = App(authorize: _ => ResultErr.CreateFailure(ResultCode.Failure, "Befehl pkg ist gesperrt."));
        SelectAndRemove(app, "tetris");
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsTrue(app.StatusIsError);
        Assert.AreEqual("Befehl pkg ist gesperrt.", app.Status);
        CollectionAssert.Contains(Ids(app), "tetris");
    }

    [TestMethod]
    public void Close_WhileJobRuns_AsksThenCancels()
    {
        var tasks = new BackgroundTaskService();
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool hold = false;
        try
        {
            var app = App(tasks: tasks, step: _ =>
            {
                if (!Volatile.Read(ref hold)) return;
                reached.Set();
                release.Wait(10000);
            });
            Volatile.Write(ref hold, true);
            SelectAndRemove(app, "app");
            ConfirmDialog(app);
            Assert.IsTrue(reached.Wait(10000));
            Assert.IsTrue(app.IsBusy);
            Assert.IsFalse(app.RequestClose(), "Laufender Auftrag: erst fragen.");
            Assert.IsTrue(app.ConfirmOpen);
            Assert.IsTrue(app.CapturesEscape);
            Assert.IsFalse(app.IsCloseRequested);
            ConfirmDialog(app);
            Assert.IsTrue(app.IsCloseRequested);
            Assert.IsTrue(app.RequestClose());
            app.Close();
            release.Set();
        }
        finally
        {
            release.Set();
            Assert.IsTrue(tasks.StopAll(5000));
        }
    }

    [TestMethod]
    public void Confirm_Open_CapturesEscape()
    {
        var app = App();
        Assert.IsFalse(app.CapturesEscape);
        SelectAndRemove(app, "tetris");
        Assert.IsTrue(app.CapturesEscape);
        Key(app, PhysicalKey.Escape);
        Assert.IsFalse(app.ConfirmOpen);
        Assert.IsFalse(app.CapturesEscape);
        CollectionAssert.Contains(Ids(app), "tetris");
    }

    // Bedienbarkeit S7: Reiter „Verfuegbar“.
    private PackageManagerApp CatalogApp(bool administrator = true, BackgroundTaskService? tasks = null, Func<ResultObject<IPackageSource>>? open = null,
        Func<string, ResultErr>? authorize = null, bool trust = true, UiPainter? painter = null)
    {
        var operations = SourceOperations(open: open);
        // Ohne Trust: dasselbe Verzeichnis, aber ein Store ohne Paketschluessel (wie ein Build ohne ZehOSPackageKeyPath).
        if (!trust) operations = new PackageOperations(new PackageStore(Root, null, Kernel), Installed().Item2, () => ResultObjectFactory.CreateSuccess<IPackageSource>(new DirectoryPackageSource(Repo)), true);
        var (accounts, admin, user) = Accounts();
        var app = new PackageManagerApp(painter ?? Golden.Painter(), operations, AppServices(accounts, administrator ? admin : user, operations, tasks, authorize));
        Draw(app);
        return app;
    }

    private static void Pump(PackageManagerApp app)
    {
        for (int i = 0; i < 1000 && app.IsBusy; i++) { app.Update(0); Thread.Sleep(10); }
        Assert.IsFalse(app.IsBusy);
        Draw(app);
    }

    private static void OpenAvailable(PackageManagerApp app)
    {
        Click(app, app.TabButton(1));
        Pump(app);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(true, 2)]
    public void Available_ButtonsFitIn800AndShowLabel(bool largeFont, int expectedRows)
    {
        var painter = largeFont ? Golden.Painter() : new UiPainter(new byte[4096], 8, 16);
        var app = CatalogApp(painter: painter);
        OpenAvailable(app);
        UiButton[] buttons = [app.upgrade!, app.install!, app.refresh!, app.cancel!];
        Assert.AreEqual(expectedRows, buttons.Select(button => button.Bounds.Y).Distinct().Count());
        int catalogBottom = app.catalogList.Bounds.Y + app.catalogList.Bounds.Height;
        int progressTop = 560 - 2 * (painter.GlyphHeight + 4) - 18;
        foreach (var button in buttons)
        {
            Assert.IsTrue(button.Bounds.X + button.Bounds.Width <= 800, button.Label);
            Assert.IsTrue(button.Label.Length * painter.GlyphWidth <= button.Bounds.Width - 16, button.Label);
            Assert.IsTrue(button.Bounds.Y >= catalogBottom, button.Label);
            Assert.IsTrue(button.Bounds.Y + button.Bounds.Height <= progressTop, button.Label);
        }
    }

    [TestMethod]
    public void Available_TooWideButtonStaysWithinContent()
    {
        const int width = 224, height = 560;
        var app = CatalogApp();
        OpenAvailable(app);
        app.Draw(new PixelSurface(width, height, new int[width * height]), 0, 0, width, height, true);
        foreach (var button in new[] { app.upgrade!, app.install!, app.refresh!, app.cancel! })
            Assert.IsTrue(button.Bounds.X + button.Bounds.Width <= width - 16, button.Label);
    }

    [TestMethod]
    public void Available_ListsOnlyNotInstalled()
    {
        var app = CatalogApp();
        Assert.IsNull(app.Catalog, "Der Katalog wird erst mit dem Reiter geladen.");
        OpenAvailable(app);
        Assert.AreEqual(1, app.Tab);
        CollectionAssert.AreEqual(new[] { "tool" }, app.Catalog!.Select(entry => entry.Id).ToArray());
        Assert.AreEqual(1, app.catalogList.Count);
    }

    [TestMethod]
    public void Install_ShowsProgress_ThenAppearsInInstalled()
    {
        var tasks = new BackgroundTaskService();
        try
        {
            var app = CatalogApp(tasks: tasks);
            OpenAvailable(app);
            app.catalogList.Select(0);
            Click(app, app.install!);
            Pump(app);
            Assert.IsFalse(app.StatusIsError, app.Status);
            StringAssert.Contains(app.Status, "tool 1.0.0-r1");
            CollectionAssert.Contains(Ids(app), "tool");
            Assert.AreEqual(0, app.catalogList.Count);
        }
        finally { Assert.IsTrue(tasks.StopAll(5000)); }
    }

    [TestMethod]
    public void Install_Cancel_LeavesNothingInstalled()
    {
        var tasks = new BackgroundTaskService();
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool hold = false;
        try
        {
            var app = CatalogApp(tasks: tasks, open: () =>
            {
                if (Volatile.Read(ref hold)) { reached.Set(); release.Wait(10000); }
                return ResultObjectFactory.CreateSuccess<IPackageSource>(new DirectoryPackageSource(Repo));
            });
            OpenAvailable(app);
            app.catalogList.Select(0);
            Volatile.Write(ref hold, true);
            Click(app, app.install!);
            Assert.IsTrue(reached.Wait(10000));
            Assert.IsTrue(app.IsBusy);
            Click(app, app.cancel);
            release.Set();
            Pump(app);
            CollectionAssert.DoesNotContain(Ids(app), "tool");
        }
        finally
        {
            release.Set();
            Assert.IsTrue(tasks.StopAll(5000));
        }
    }

    [TestMethod]
    public void Catalog_SourceUnreachable_ShowsMessage()
    {
        var app = CatalogApp(open: () => ResultObjectFactory.CreateFailure<IPackageSource>(ResultCode.Failure, "Quelle nicht erreichbar."));
        OpenAvailable(app);
        Assert.IsTrue(app.StatusIsError);
        Assert.AreEqual("Quelle nicht erreichbar.", app.Status);
    }

    [TestMethod]
    public void Admin_WithoutPkgRight_NoAvailableTab() =>
        AssertNoCatalog(CatalogApp(authorize: command => command == "pkg" ? ResultErr.CreateFailure(ResultCode.Failure, "pkg gesperrt") : ResultErr.CreateSuccess()));

    [TestMethod]
    public void Admin_WithoutTrust_NoAvailableTab() => AssertNoCatalog(CatalogApp(trust: false));

    private static void AssertNoCatalog(PackageManagerApp app)
    {
        Click(app, app.TabButton(1));
        Assert.AreEqual(0, app.Tab);
        Assert.IsNull(app.Catalog, "Ohne Trust/pkg-Recht wird kein Katalog geladen.");
        Assert.IsFalse(app.IsBusy);
    }

    [TestMethod]
    public void NormalUser_NoAvailableTab()
    {
        var app = CatalogApp(administrator: false);
        Click(app, app.TabButton(1));
        Assert.AreEqual(0, app.Tab);
        Assert.IsNull(app.Catalog, "Normalbenutzer laedt keinen Katalog.");
        Assert.IsNull(app.install);
        Assert.IsNull(app.upgrade);
    }
}
