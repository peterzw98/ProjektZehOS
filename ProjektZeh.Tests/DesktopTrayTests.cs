using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit D5: Netzwerk-Ausklapper mit Knopf „Netzwerkeinstellungen“.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopTrayTests
{
    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!, user = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-desktop-tray-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = NetworkPreferencesTests.CreateAccounts(root);
        (admin, user) = NetworkPreferencesTests.SetupAdminAndUser(accounts);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private Desktop Create(UserSession actor, int width = 1024, int height = 768, int glyphWidth = 8, int glyphHeight = 16)
    {
        var services = new SettingsServices
        {
            Accounts = accounts, Actor = actor, Network = new FakeNetwork(), NetworkPreferences = new NetworkPreferences(accounts),
            Authorize = command => accounts.Authorize(actor, command),
        };
        return new Desktop(width, height, new byte[256 * glyphHeight * ((glyphWidth + 7) / 8)], glyphWidth, glyphHeight, () => new ShellService(),
            () => new FileService(root), getNetwork: () => new NetworkStatus(true, true, "10.0.2.15"), settings: services);
    }

    private static void Click(Desktop desktop, int x, int y)
    {
        desktop.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }

    private static void Click(Desktop desktop, UiRect bounds) => Click(desktop, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);

    [TestMethod]
    public void TrayClick_TogglesFlyout()
    {
        var desktop = Create(admin);
        Click(desktop, desktop.TrayBounds);
        Assert.IsTrue(desktop.IsNetworkFlyoutOpen);
        Click(desktop, desktop.TrayBounds);
        Assert.IsFalse(desktop.IsNetworkFlyoutOpen);
    }

    [TestMethod]
    public void FlyoutButton_OpensNetworkPage()
    {
        var desktop = Create(admin);
        Click(desktop, desktop.TrayBounds);
        Assert.AreEqual(156, desktop.NetworkFlyoutBounds.Height);
        var button = desktop.NetworkSettingsButton;
        Assert.IsNotNull(button);
        Assert.IsTrue(desktop.NetworkFlyoutBounds.Contains(button.Bounds.X, button.Bounds.Y));
        Assert.IsTrue(desktop.NetworkFlyoutBounds.Contains(button.Bounds.X + button.Bounds.Width - 1, button.Bounds.Y + button.Bounds.Height - 1));
        Click(desktop, button.Bounds);
        Assert.IsFalse(desktop.IsNetworkFlyoutOpen);
        var settings = desktop.Windows.ActiveWindow?.Application as SettingsApp;
        Assert.IsNotNull(settings);
        Assert.AreEqual("netzwerk", settings.PageId);
        Assert.AreEqual(1, desktop.Windows.Count);
    }

    [TestMethod]
    public void FlyoutButton_LargeFont_LabelFitsAndLinesDoNotOverlap()
    {
        // 16x32-Schrift wie im Gast bei 1920x1080: im Gast war die Beschriftung abgeschnitten.
        var desktop = Create(admin, 1920, 1080, 16, 32);
        Click(desktop, desktop.TrayBounds);
        var b = desktop.NetworkFlyoutBounds;
        var button = desktop.NetworkSettingsButton!.Bounds;
        Assert.IsTrue(button.Width >= "Netzwerkeinstellungen".Length * 16 + 16, $"Knopf {button.Width} px");
        Assert.IsTrue(button.Height >= 32 + 8);
        // Drei Textzeilen (16 + 3 x 40) enden ueber dem Knopf; Knopf und Ausklapper bleiben im Bild.
        Assert.IsTrue(b.Y + 16 + 3 * 40 <= button.Y);
        Assert.IsTrue(button.Y + button.Height <= b.Y + b.Height - 8);
        Assert.IsTrue(b.X >= 8 && b.X + b.Width <= 1920 && b.Y + b.Height <= desktop.TrayBounds.Y);
        Click(desktop, button);
        Assert.AreEqual("netzwerk", (desktop.Windows.ActiveWindow?.Application as SettingsApp)?.PageId);
    }

    [TestMethod]
    public void FlyoutButton_HiddenForNormalUser()
    {
        var desktop = Create(user);
        Click(desktop, desktop.TrayBounds);
        Assert.IsTrue(desktop.IsNetworkFlyoutOpen);
        Assert.IsNull(desktop.NetworkSettingsButton);
        // Ohne Knopf bleibt der Ausklapper so klein wie vor D5.
        Assert.AreEqual(112, desktop.NetworkFlyoutBounds.Height);
        Click(desktop, desktop.NetworkFlyoutBounds);
        Assert.IsTrue(desktop.IsNetworkFlyoutOpen);
        Assert.AreEqual(0, desktop.Windows.Count);
    }

    [TestMethod]
    public void FlyoutButton_HiddenWithoutNetworkServices()
    {
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(), () => new FileService(root),
            getNetwork: () => default);
        Click(desktop, desktop.TrayBounds);
        Assert.IsTrue(desktop.IsNetworkFlyoutOpen);
        Assert.IsNull(desktop.NetworkSettingsButton);
    }

    [TestMethod]
    public void ClickInsideFlyout_KeepsItOpen()
    {
        var desktop = Create(admin);
        Assert.IsTrue(desktop.OpenTerminal());
        var window = desktop.Windows.ActiveWindow;
        Click(desktop, desktop.TrayBounds);
        var b = desktop.NetworkFlyoutBounds;
        // Text oberhalb des Knopfs; der Klick erreicht weder Knopf noch ein Fenster darunter.
        Click(desktop, b.X + 20, b.Y + 20);
        Assert.IsTrue(desktop.IsNetworkFlyoutOpen);
        Assert.AreEqual(1, desktop.Windows.Count);
        Assert.AreSame(window, desktop.Windows.ActiveWindow);
        // Druecken auf dem Knopf, Loslassen daneben im Ausklapper: keine Aktion.
        var button = desktop.NetworkSettingsButton!.Bounds;
        desktop.Handle(new(InputEventType.PointerDown, X: button.X + 4, Y: button.Y + 4, Button: PointerButtons.Left));
        desktop.Handle(new(InputEventType.PointerUp, X: b.X + 20, Y: b.Y + 20, Button: PointerButtons.Left));
        Assert.IsTrue(desktop.IsNetworkFlyoutOpen);
        Assert.AreEqual(1, desktop.Windows.Count);
    }

    [TestMethod]
    public void ClickOutside_Closes()
    {
        var desktop = Create(admin);
        Click(desktop, desktop.TrayBounds);
        var b = desktop.NetworkFlyoutBounds;
        Click(desktop, b.X - 20, b.Y - 20);
        Assert.IsFalse(desktop.IsNetworkFlyoutOpen);
        Assert.AreEqual(0, desktop.Windows.Count);
        // Danach gehoert die Flaeche wieder dem Desktop: Ein Klick dorthin oeffnet nichts.
        Click(desktop, b.X + 20, b.Y + 20);
        Assert.IsFalse(desktop.IsNetworkFlyoutOpen);
    }

    [TestMethod]
    public void HandleEscape_ClosesFlyoutFirst()
    {
        var desktop = Create(admin);
        Click(desktop, desktop.TrayBounds);
        Assert.IsTrue(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
        Assert.IsFalse(desktop.IsNetworkFlyoutOpen);
        // Das zweite Esc gehoert wieder der Textshell.
        Assert.IsFalse(desktop.HandleEscape(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Escape)));
    }

    [TestMethod]
    public void Render_WithButton_DrawsFlyoutInsideScreen()
    {
        var desktop = Create(admin);
        Click(desktop, desktop.TrayBounds);
        var b = desktop.NetworkFlyoutBounds;
        Assert.IsTrue(b.X >= 0 && b.Y >= 0 && b.X + b.Width <= 1024 && b.Y + b.Height <= desktop.TrayBounds.Y);
        var pixels = new int[1024 * 768];
        desktop.Update(0);
        desktop.Render(new PixelSurface(1024, 768, pixels), 0, 0, 0, PointerButtons.None);
        var button = desktop.NetworkSettingsButton!.Bounds;
        Assert.AreNotEqual(pixels[(b.Y + 20) * 1024 + b.X + 200], pixels[(button.Y + button.Height / 2) * 1024 + button.X + 4]);
    }

    private sealed class FakeNetwork : INetworkService
    {
        public NetworkStatus Status => new(true, true, "10.0.2.15");
        public ResultObject<string> Execute(string operation, string[] arguments, CancellationToken cancellation) =>
            ResultObjectFactory.CreateSuccess("gesetzt.");
    }
}
