using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S5: Seite „Speicher“ der Einstellungen.</summary>
[TestClass]
[DoNotParallelize]
public sealed class StoragePageTests
{
    private static readonly InputEvent Enter = new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter);
    private static readonly InputEvent Tab = new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab);

    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!, user = null!;
    private FakeStorage storage = null!;
    private int changed, closeAsked;
    private bool closeAllowed = true;
    private string? denied;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-storage-page-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = NetworkPreferencesTests.CreateAccounts(root);
        (admin, user) = NetworkPreferencesTests.SetupAdminAndUser(accounts);
        storage = new FakeStorage();
        changed = closeAsked = 0; closeAllowed = true; denied = null;
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private SettingsServices Services(UserSession actor) => new()
    {
        Accounts = accounts, Actor = actor, Storage = storage, StorageChanged = () => changed++,
        DiskSpace = _ => ResultObjectFactory.CreateSuccess((100L << 20, 40L << 20)),
        RequestCloseAll = () => { closeAsked++; return closeAllowed; },
        Authorize = command => denied == command ? ResultErr.CreateFailure(ResultCode.Failure, "Befehl gesperrt.") : accounts.Authorize(actor, command),
    };

    private SettingsApp App(SettingsServices services)
    {
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, services, "speicher");
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        return app;
    }

    [TestMethod]
    [DataRow(1006, 655)]
    [DataRow(1198, 780)]
    public void ButtonLabelsFit(int width, int height)
    {
        var app = App(Services(admin));
        app.Resize(width, height);
        var page = app.PageOf<StoragePage>();
        int right = 0;
        foreach (var button in new[] { page.mount, page.unmount, page.refresh })
        {
            var b = button.Bounds;
            Assert.IsTrue(button.Label.Length * Golden.Painter().GlyphWidth <= b.Width - 16, $"{button.Label} ist bei {width} abgeschnitten ({b.Width} px).");
            Assert.IsTrue(b.X >= right && b.X + b.Width <= width - 24, $"{b}");
            right = b.X + b.Width;
        }
    }

    private static void Click(SettingsApp app, UiControl control)
    {
        var b = control.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
    }

    // Rueckfrage: Fokus liegt auf „Abbrechen“, ein Tab dahinter auf der Bestaetigung.
    private static void ConfirmYes(SettingsApp app) { app.Handle(Tab); app.Handle(Enter); }

    private (SettingsApp App, StoragePage Page) Open(int select)
    {
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.devices.SelectedIndex == select ? page.refresh : page.devices);
        page.devices.Select(select);
        app.Draw(new PixelSurface(1024, 655, new int[1024 * 655]), 0, 0, 1024, 655, true);
        return (app, page);
    }

    [TestMethod]
    public void Page_HiddenForNormalUser()
    {
        CollectionAssert.Contains(App(Services(admin)).SidebarIds(), "speicher");
        var app = App(Services(user));
        CollectionAssert.DoesNotContain(app.SidebarIds(), "speicher");
        Assert.AreEqual("anzeige", app.PageId);
    }

    [TestMethod]
    public void Page_HiddenWithoutStorage()
    {
        foreach (var services in new[] { Services(admin) with { Storage = null }, Services(admin) with { Accounts = null }, new SettingsServices() })
            CollectionAssert.DoesNotContain(App(services).SidebarIds(), "speicher");
    }

    [TestMethod]
    public void Lists_DevicesWithSizes()
    {
        var page = App(Services(admin)).PageOf<StoragePage>();
        Assert.AreEqual(2, page.devices.Count);
        Assert.IsTrue(page.Visible);
    }

    [TestMethod]
    public void Unmount_DirtyEditor_AbortsBeforePrompt()
    {
        closeAllowed = false;
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        Assert.AreEqual(1, closeAsked);
        Assert.IsFalse(page.ConfirmOpen);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual(0, storage.Unmounts);
    }

    [TestMethod]
    public void Unmount_Confirmed_CallsServiceAndStorageChanged()
    {
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        Assert.IsTrue(page.ConfirmOpen);
        Assert.IsTrue(page.CapturesEscape);
        StringAssert.Contains(page.ConfirmMessage, "abgemeldet");
        ConfirmYes(app);
        Assert.AreEqual(1, storage.Unmounts);
        Assert.AreEqual(1, changed);
        Assert.IsFalse(page.StatusIsError);
    }

    [TestMethod]
    public void Unmount_Cancelled_DoesNothing()
    {
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        app.Handle(Enter);
        Assert.IsFalse(page.ConfirmOpen);
        Assert.AreEqual(0, storage.Unmounts);
        Assert.AreEqual(0, changed);
    }

    [TestMethod]
    public void Mount_OtherDisk_PromptNamesDisk()
    {
        var (app, page) = Open(1);
        Click(app, page.mount);
        StringAssert.Contains(page.ConfirmMessage, "sdb0");
        ConfirmYes(app);
        CollectionAssert.AreEqual(new[] { "sdb0" }, storage.Mounted);
        Assert.AreEqual(1, changed);
    }

    [TestMethod]
    public void Mount_Sata0_PromptWithoutDiskName()
    {
        var (app, page) = Open(0);
        Click(app, page.mount);
        Assert.IsFalse(page.ConfirmMessage.Contains("Datenplatte"));
        ConfirmYes(app);
        CollectionAssert.AreEqual(new[] { "sata0" }, storage.Mounted);
    }

    [TestMethod]
    public void Unmount_ServiceFails_ShowsMessage_NoStorageChanged()
    {
        storage.Fail = "Linux-Programm laeuft.";
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        ConfirmYes(app);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "Linux-Programm");
        Assert.AreEqual(0, changed);
    }

    [TestMethod]
    public void Action_Denied_ShowsError()
    {
        denied = "disk";
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        Assert.IsTrue(page.StatusIsError);
        Assert.IsFalse(page.ConfirmOpen);
        Assert.AreEqual(0, closeAsked);
        Assert.AreEqual(0, storage.Unmounts);
    }

    [TestMethod]
    public void Unmount_DisabledWhenNotMounted()
    {
        var app = App(Services(admin) with { DiskSpace = _ => ResultObjectFactory.CreateFailure<(long, long)>(ResultCode.Failure, "nicht eingebunden") });
        var page = app.PageOf<StoragePage>();
        Assert.IsFalse(page.unmount.Enabled);
    }

    [TestMethod]
    public void Run_DeniedAfterPrompt_DoesNotUnmount()
    {
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        denied = "disk";
        ConfirmYes(app);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual(0, storage.Unmounts);
        Assert.AreEqual(0, changed);
    }

    [TestMethod]
    public void Run_WindowDirtyAfterPrompt_Aborts()
    {
        var app = App(Services(admin));
        var page = app.PageOf<StoragePage>();
        Click(app, page.unmount);
        closeAllowed = false;
        ConfirmYes(app);
        Assert.AreEqual(2, closeAsked);
        Assert.IsTrue(page.StatusIsError);
        Assert.AreEqual(0, storage.Unmounts);
    }

    [TestMethod]
    public void Mount_ServiceFails_ShowsMessage()
    {
        storage.Fail = "Mount gescheitert.";
        var (app, page) = Open(1);
        Click(app, page.mount);
        ConfirmYes(app);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "gescheitert");
        Assert.AreEqual(0, changed);
    }

    private sealed class FakeStorage : IStorageService
    {
        public int Unmounts;
        public string? Fail;
        public System.Collections.Generic.List<string> Mounted = [];
        private ResultErr Result() => Fail == null ? ResultErr.CreateSuccess() : ResultErr.CreateFailure(ResultCode.Failure, Fail);
        public ResultObject<StorageDeviceInfo[]> GetDevices() =>
            ResultObjectFactory.CreateSuccess<StorageDeviceInfo[]>([new("sata0", 64UL << 20, 1), new("sdb0", 1UL << 30, 2)]);
        public ResultErr InitializeTestDisk(string? deviceName, bool confirmLarge, bool confirmOverwrite) => throw new NotSupportedException();
        public ResultErr Mount(string? deviceName) { Mounted.Add(deviceName!); return Result(); }
        public ResultErr MountData(out string? setupBlockedReason) => throw new NotSupportedException();
        public ResultErr UseDataDisk(string? deviceName) => throw new NotSupportedException();
        public ResultErr Unmount() { Unmounts++; return Result(); }
    }
}
