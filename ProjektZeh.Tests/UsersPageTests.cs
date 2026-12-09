using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S2: Seite „Benutzer“.</summary>
[TestClass]
[DoNotParallelize]
public sealed class UsersPageTests
{
    private const string AdminPassword = "admin-password-123";
    private const string UserPassword = "alice-password-123";
    private string root = null!;
    private AccountService accounts = null!;
    private UserSession admin = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-userspage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            IsDataMounted = () => true,
            SetupWindowOpen = true,
        };
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", AdminPassword)()().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private (SettingsApp App, UsersPage Page) Open(UserSession actor, PasswordJobs? passwords = null, Func<string, ResultErr>? authorize = null)
    {
        var services = new SettingsServices
        {
            Accounts = accounts,
            Actor = actor,
            Passwords = passwords ?? new PasswordJobs(),
            Authorize = authorize ?? (command => accounts.Authorize(actor, command)),
        };
        var app = new SettingsApp(Golden.Painter(), new DesktopPreferences(new FileService(root)), null, () => 0, services, "benutzer");
        return (app, app.PageOf<UsersPage>());
    }

    private static void SelectName(SettingsApp app, UsersPage page, string name)
    {
        int index = Array.IndexOf(Names(page), name);
        Assert.IsTrue(index >= 0, name + " fehlt in der Liste.");
        page.list.Select(index);
        app.Handle(new(InputEventType.Reset));
    }

    private static string[] Names(UsersPage page)
    {
        var names = new string[page.list.Count];
        // Die Zeile beginnt mit dem Namen, gefolgt von zwei Leerzeichen.
        for (int index = 0; index < names.Length; index++) names[index] = page.ItemText(index).Split("  ")[0];
        return names;
    }

    private static void Wait(SettingsApp app, UsersPage page)
    {
        var watch = Stopwatch.StartNew();
        while (page.Busy)
        {
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(30), "Kennwortarbeit endet nicht.");
            app.Update(0);
            Thread.Sleep(5);
        }
        app.Handle(new(InputEventType.Reset));
    }

    private static void Click(SettingsApp app, UiButton button)
    {
        var b = button.Bounds;
        app.Handle(new(InputEventType.PointerDown, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: b.X + 2, Y: b.Y + 2, Button: PointerButtons.Left));
    }

    private static void Fill(SettingsApp app, UsersPage page, string name, string password, string repeat)
    {
        Click(app, page.create);
        page.name.SetText(name);
        page.password.SetText(password);
        page.repeat.SetText(repeat);
    }

    [TestMethod]
    public void Page_HiddenForNormalUser()
    {
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        var (app, _) = Open(alice);
        CollectionAssert.DoesNotContain(app.SidebarIds(), "benutzer");
        var (adminApp, page) = Open(admin);
        CollectionAssert.Contains(adminApp.SidebarIds(), "benutzer");
        Assert.AreEqual("benutzer", adminApp.PageId);
        CollectionAssert.AreEqual(new[] { "admin", "alice" }, Names(page));
        StringAssert.Contains(page.ItemText(0), "(Sie)");
    }

    [TestMethod]
    public void Create_MismatchedPasswords_ShowsError_NoAccount()
    {
        var (app, page) = Open(admin);
        Fill(app, page, "bob", "bob-password-123", "bob-password-124");
        Click(app, page.save);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "stimmen nicht");
        Assert.AreEqual("", page.password.Text);
        Assert.AreEqual("", page.repeat.Text);
        Assert.IsFalse(page.Busy);
        Assert.AreEqual(2, accounts.Accounts(admin).Length);
    }

    [TestMethod]
    public void Create_Valid_AddsAccount_ClearsPasswordFields()
    {
        var (app, page) = Open(admin);
        Fill(app, page, "bob", "bob-password-123", "bob-password-123");
        page.administrator.Checked = true;
        Click(app, page.save);
        Assert.AreEqual("", page.password.Text, "Kennwortfelder sind gleich nach dem Versuch leer.");
        Assert.AreEqual("", page.repeat.Text);
        Wait(app, page);
        Assert.IsFalse(page.StatusIsError, page.Status);
        Assert.AreEqual("Konto angelegt.", page.Status);
        CollectionAssert.AreEqual(new[] { "admin", "alice", "bob" }, Names(page));
        Assert.IsTrue(accounts.Accounts(admin)[2].Administrator);
        var bob = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(bob, "bob", "bob-password-123")().IsOK());
    }

    [TestMethod]
    public void Create_CommandDenied_ShowsError()
    {
        var (app, page) = Open(admin, authorize: command => ResultErr.CreateFailure(ResultCode.Failure, $"{command}: Zugriff verweigert."));
        Fill(app, page, "bob", "bob-password-123", "bob-password-123");
        Click(app, page.save);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "user: Zugriff verweigert");
        Assert.IsFalse(page.Busy);
        Assert.AreEqual(2, accounts.Accounts(admin).Length);
    }

    [TestMethod]
    public void Create_PasswordServiceBusy_ShowsMessage()
    {
        var passwords = new PasswordJobs();
        using var release = new ManualResetEvent(false);
        try
        {
            for (int index = 0; index < PasswordJobs.MaximumRunning; index++)
                Assert.IsTrue(passwords.Post(() => { release.WaitOne(); return () => ResultErr.CreateSuccess(); }).IsOK());
            var (app, page) = Open(admin, passwords);
            Fill(app, page, "bob", "bob-password-123", "bob-password-123");
            Click(app, page.save);
            Assert.IsTrue(page.StatusIsError);
            Assert.AreEqual(PasswordJobs.BusyMessage, page.Status);
            Assert.IsFalse(page.Busy);
            Assert.AreEqual("", page.password.Text);
        }
        finally { release.Set(); }
    }

    [TestMethod]
    public void Delete_Self_Disabled()
    {
        var (app, page) = Open(admin);
        SelectName(app, page, "admin");
        Assert.IsFalse(page.delete.Enabled);
        Assert.IsFalse(page.role.Enabled);
        Click(app, page.delete);
        Assert.IsFalse(page.confirm.IsOpen);
        SelectName(app, page, "alice");
        Assert.IsTrue(page.delete.Enabled);
        Assert.IsTrue(page.role.Enabled);
    }

    [TestMethod]
    public void Delete_Confirmed_RemovesAccount()
    {
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        var (app, page) = Open(admin);
        SelectName(app, page, "alice");
        Click(app, page.delete);
        Assert.IsTrue(page.confirm.IsOpen);
        Assert.IsTrue(app.CapturesEscape, "Esc gehoert der offenen Rueckfrage.");
        // Tab vom anfangs fokussierten "Abbrechen" zum bestaetigenden Knopf, dann Enter.
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Tab));
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter));
        Assert.IsFalse(page.confirm.IsOpen);
        Assert.AreEqual("Konto geloescht.", page.Status);
        CollectionAssert.AreEqual(new[] { "admin" }, Names(page));
        Assert.IsNull(alice.UserId);
    }

    [TestMethod]
    public void Delete_Cancelled_KeepsAccount()
    {
        var (app, page) = Open(admin);
        SelectName(app, page, "alice");
        Click(app, page.delete);
        Assert.IsTrue(page.confirm.IsOpen);
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Escape));
        Assert.IsFalse(page.confirm.IsOpen);
        Assert.AreEqual(2, accounts.Accounts(admin).Length);
        CollectionAssert.AreEqual(new[] { "admin", "alice" }, Names(page));
    }

    [TestMethod]
    public void Role_Confirmed_PromotesAndShowsNewRole()
    {
        var (app, page) = Open(admin);
        SelectName(app, page, "alice");
        Click(app, page.role);
        Assert.IsTrue(page.confirm.IsOpen);
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Tab));
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter));
        Assert.AreEqual("Rolle geaendert.", page.Status);
        Assert.IsTrue(accounts.Accounts(admin)[1].Administrator);
        StringAssert.Contains(page.ItemText(1), "Administrator");
        Assert.AreEqual(1, page.list.SelectedIndex, "Die Auswahl bleibt beim Konto.");
    }

    [TestMethod]
    [DataRow("bo b", "Ungueltiger Name")]
    [DataRow("Alice", "gibt es schon")]
    public void Create_InvalidOrDuplicateName_ShowsOwnMessage(string name, string expected)
    {
        var (app, page) = Open(admin);
        Fill(app, page, name, "bob-password-123", "bob-password-123");
        Click(app, page.save);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, expected);
        Assert.IsFalse(page.Status.Contains("Zugriff verweigert", StringComparison.Ordinal), page.Status);
        Assert.IsFalse(page.Busy);
        Assert.AreEqual("", page.password.Text);
        Assert.AreEqual(2, accounts.Accounts(admin).Length);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DeleteOrRole_CommandDenied_NoQuestion(bool delete)
    {
        var (app, page) = Open(admin, authorize: command => ResultErr.CreateFailure(ResultCode.Failure, $"{command}: Zugriff verweigert."));
        SelectName(app, page, "alice");
        Click(app, delete ? page.delete : page.role);
        Assert.IsFalse(page.confirm.IsOpen);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "user: Zugriff verweigert");
        Assert.AreEqual(2, accounts.Accounts(admin).Length);
        Assert.IsFalse(accounts.Accounts(admin)[1].Administrator);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DeleteOrRole_ChpermWhileAsking_ConfirmChangesNothing(bool delete)
    {
        // chperm zwischen Rueckfrage und Bestaetigung: Run prueft erneut und aendert nichts.
        bool denied = false;
        var (app, page) = Open(admin, authorize: command => denied
            ? ResultErr.CreateFailure(ResultCode.Failure, $"{command}: Zugriff verweigert.")
            : accounts.Authorize(admin, command));
        SelectName(app, page, "alice");
        Click(app, delete ? page.delete : page.role);
        Assert.IsTrue(page.confirm.IsOpen);
        denied = true;
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Tab));
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter));
        Assert.IsFalse(page.confirm.IsOpen);
        Assert.IsTrue(page.StatusIsError);
        StringAssert.Contains(page.Status, "user: Zugriff verweigert");
        CollectionAssert.AreEqual(new[] { "admin", "alice" }, Names(page));
        Assert.IsFalse(accounts.Accounts(admin)[1].Administrator);
    }

    [TestMethod]
    public void Role_Confirmed_DemotesAdministrator()
    {
        Assert.IsTrue(accounts.SetRole(admin, "alice", true).IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        var (app, page) = Open(admin);
        SelectName(app, page, "alice");
        StringAssert.Contains(page.ItemText(1), "Administrator");
        Click(app, page.role);
        Assert.IsTrue(page.confirm.IsOpen);
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Tab));
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Enter));
        Assert.AreEqual("Rolle geaendert.", page.Status);
        Assert.IsFalse(accounts.Accounts(admin)[1].Administrator);
        StringAssert.Contains(page.ItemText(1), "Benutzer");
        Assert.IsNull(alice.UserId, "Herabstufen meldet das Konto ab.");
    }

    [TestMethod]
    public void Role_Cancelled_KeepsRole()
    {
        var (app, page) = Open(admin);
        SelectName(app, page, "alice");
        Click(app, page.role);
        Assert.IsTrue(page.confirm.IsOpen);
        app.Handle(new(InputEventType.KeyDown, (byte)PhysicalKey.Escape));
        Assert.IsFalse(page.confirm.IsOpen);
        Assert.IsFalse(accounts.Accounts(admin)[1].Administrator);
        StringAssert.Contains(page.ItemText(1), "Benutzer");
    }
    // SE-Gastbefund: im Fenster bei 1024 x 768 kappte der dritte Knopf "Rolle aendern" zu "Rolle aende".
    [DataTestMethod]
    [DataRow(1008, 690)]
    [DataRow(1200, 800)]
    public void ListButtons_ShowWholeLabels(int width, int height)
    {
        var (app, page) = Open(admin);
        app.Resize(width, height);
        int glyph = Golden.Painter().GlyphWidth;
        UiButton[] buttons = [page.create, page.delete, page.role];
        foreach (var button in buttons)
            Assert.IsTrue(button.Bounds.Width - 16 >= button.Label.Length * glyph, $"{button.Label} gekappt bei {width}");
        for (int index = 1; index < buttons.Length; index++)
            Assert.IsTrue(buttons[index - 1].Bounds.X + buttons[index - 1].Bounds.Width < buttons[index].Bounds.X, "Knoepfe ueberlappen");
        Assert.IsTrue(page.role.Bounds.X + page.role.Bounds.Width <= page.list.Bounds.X + page.list.Bounds.Width, "Knopf ragt aus der Seite");
    }
}
