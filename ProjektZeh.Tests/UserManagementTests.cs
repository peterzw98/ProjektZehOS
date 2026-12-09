using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.Terminal;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Runtime;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class UserManagementTests
{
    private const string AdminPassword = "admin-password-123";
    private const string UserPassword = "alice-password-123";
    private string root = null!;
    private AccountService accounts = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-users-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            // Wie der Boot: eingebundenes /data, Ersteinrichtungsfenster offen.
            IsDataMounted = () => true,
            SetupWindowOpen = true,
        };
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private UserSession SetupAdministrator()
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", AdminPassword)()().IsOK());
        return admin;
    }

    private ShellService CreateShell(UserSession identity)
    {
        var files = new FileService(root, access: accounts.Access, session: identity);
        ShellService? shell = null;
        shell = new ShellService(
            [.. new AccountShellCommands(accounts, identity, files, prepare => shell!.BeginSecretInput(prepare), false,
                name => shell!.HasCommand(name)).Commands,
             new ShellCommand("reboot", "reboot", "Testbefehl.", false, (_, output) => output.WriteLine("rebooted"))],
            authorize: command => accounts.Authorize(identity, command));
        return shell;
    }

    private static void WaitForPassword(Func<bool> poll)
    {
        var watch = Stopwatch.StartNew();
        while (!poll()) Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(30), "Kennwortpruefung endet nicht.");
    }

    [TestMethod]
    public void ManyFilesDoNotLockSecurityMetadata()
    {
        var admin = SetupAdministrator();
        var files = new FileService(root, access: accounts.Access, session: admin);
        // Rund 90 Zeichen je Rechteeintrag: 1000 Dateien liegen deutlich ueber der frueheren 64-KiB-Textgrenze.
        Directory.CreateDirectory(Path.Combine(root, "home", "admin", "viele"));
        Assert.IsTrue(accounts.Adopt(admin, Path.Combine(root, "home", "admin", "viele"), "admin").IsOK());
        for (int index = 0; index < 1000; index++)
            Assert.IsTrue(files.WriteText(Path.Combine(root, "home", "admin", "viele", $"notiz-{index:D4}.txt"), "x").IsOK(), index.ToString(CultureInfo.InvariantCulture));
        Assert.IsTrue(accounts.IsAdmin(admin), "Sitzung darf nicht gesperrt werden.");
        var reloaded = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));
        Assert.IsTrue(reloaded.Load().IsOK());
        // Auch die Rechte der letzten Datei muessen den Neustart ueberstehen.
        var again = reloaded.CreateSession();
        WaitForPassword(() => reloaded.LoginWork(again, "admin", AdminPassword)()().IsOK());
        var reloadedFiles = new FileService(root, access: reloaded.Access, session: again);
        Assert.AreEqual("x", reloadedFiles.ReadText(Path.Combine(root, "home", "admin", "viele", "notiz-0999.txt")).Value);
    }

    [TestMethod]
    public void Setup_OnlyWhileDatabaseIsMissing()
    {
        var admin = SetupAdministrator();
        Assert.IsFalse(accounts.NeedsSetup);
        Assert.IsTrue(accounts.IsAdmin(admin));
        Assert.IsFalse(accounts.SetupWork(accounts.CreateSession(), "other", AdminPassword)()().IsOK());
        Assert.IsTrue(accounts.Load().IsOK());

        File.WriteAllText(Path.Combine(root, ".zehos-security.db"), "kaputt");
        Assert.AreEqual(ResultCode.Failure, accounts.Load().Code);
        Assert.IsFalse(accounts.NeedsSetup, "Beschaedigte Konten duerfen keine neue Einrichtung erlauben.");
        Assert.IsFalse(accounts.SetupWork(accounts.CreateSession(), "intruder", AdminPassword)()().IsOK());
        Assert.AreEqual("kaputt", File.ReadAllText(Path.Combine(root, ".zehos-security.db")));
    }

    [TestMethod]
    public void CommandTable_RestrictsNonAdministratorsAndPersists()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());

        Assert.IsFalse(accounts.Authorize(alice, "reboot").IsOK());
        Assert.IsFalse(accounts.Authorize(alice, "user").IsOK());
        Assert.IsTrue(accounts.Authorize(alice, "ls").IsOK());
        Assert.IsTrue(accounts.Authorize(admin, "reboot").IsOK());
        Assert.IsFalse(accounts.SetCommandAccess(alice, "ls", true).IsOK());
        Assert.IsFalse(accounts.SetCommandAccess(admin, "login", true).IsOK());
        Assert.IsTrue(accounts.SetCommandAccess(admin, "ls", true).IsOK());
        Assert.IsTrue(accounts.SetCommandAccess(admin, "reboot", false).IsOK());

        Assert.IsTrue(accounts.Load().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        Assert.IsFalse(accounts.Authorize(alice, "ls").IsOK());
        Assert.IsTrue(accounts.Authorize(alice, "reboot").IsOK());

        File.WriteAllText(Path.Combine(root, ".zehos-commands.db"), "kaputt");
        Assert.IsFalse(accounts.Load().IsOK());
        Assert.IsNull(alice.UserId);
    }

    [TestMethod]
    public void Shell_DeniedCommandDoesNotRunAndChpermChecksCommand()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        var output = new TerminalBuffer(120);

        Assert.IsFalse(CreateShell(alice).ExecuteLine("reboot", output).IsOK());
        Assert.AreEqual(0, output.Count);
        var adminShell = CreateShell(admin);
        Assert.AreEqual(ResultCode.NotFound, adminShell.ExecuteLine("chperm gibtsnicht *", output).Code);
        Assert.IsTrue(adminShell.ExecuteLine("chperm reboot *", output).IsOK());
        Assert.IsTrue(CreateShell(alice).ExecuteLine("reboot", output).IsOK());
        Assert.AreEqual("rebooted", output.GetLine(output.Count - 1));
    }

    private UserSession CreateAlice(UserSession admin)
    {
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        return alice;
    }

    private bool CanRead(UserSession identity, string path) =>
        new FileService(root, access: accounts.Access, session: identity).ReadText(Path.Combine(root, path)).IsOK();

    [TestMethod]
    public void Shell_WhoamiAndLogout_ShowIdentityAndEndOnlyThatSession()
    {
        var admin = SetupAdministrator();
        var other = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(other, "admin", AdminPassword)().IsOK());
        var shell = CreateShell(admin);
        var output = new TerminalBuffer(400);

        Assert.IsTrue(shell.ExecuteLine("whoami", output).IsOK());
        Assert.AreEqual($"admin ({admin.UserId}) admin; Home: {admin.HomeDirectory}", output.GetLine(output.Count - 1));

        Assert.IsTrue(shell.ExecuteLine("logout", output).IsOK());
        Assert.IsNull(admin.UserId);
        Assert.IsNotNull(other.UserId, "Abmelden betrifft nur die eigene Sitzung.");
        Assert.IsTrue(shell.ExecuteLine("whoami", output).IsOK());
        Assert.AreEqual("Nicht angemeldet.", output.GetLine(output.Count - 1));
    }

    [TestMethod]
    public void Shell_UserList_ShowsAccountsToAdministratorOnly()
    {
        var admin = SetupAdministrator();
        var alice = CreateAlice(admin);
        var output = new TerminalBuffer(120);

        Assert.IsTrue(CreateShell(admin).ExecuteLine("user list", output).IsOK());
        CollectionAssert.AreEqual(accounts.ListUsers(admin), new[] { output.GetLine(0), output.GetLine(1) });
        StringAssert.Contains(output.GetLine(0) + output.GetLine(1), "alice", StringComparison.Ordinal);

        int before = output.Count;
        Assert.IsFalse(CreateShell(alice).ExecuteLine("user list", output).IsOK());
        Assert.AreEqual(before, output.Count, "Ohne Administratorrechte erscheint keine Kontenliste.");
    }

    [TestMethod]
    public void Shell_Perms_ListsCommandRightsAfterChperm()
    {
        var admin = SetupAdministrator();
        var shell = CreateShell(admin);
        var output = new TerminalBuffer(120);
        Assert.IsTrue(shell.ExecuteLine("chperm whoami admin", output).IsOK());
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("chperm whoami user", output).Code);

        Assert.IsTrue(shell.ExecuteLine("perms", output).IsOK());

        Assert.AreEqual("Administratoren duerfen alles; nicht aufgefuehrte Befehle sind frei.", output.GetLine(0));
        bool listed = false;
        for (int index = 1; index < output.Count; index++) listed |= output.GetLine(index) == "whoami: admin";
        Assert.IsTrue(listed, "Der eben beschraenkte Befehl fehlt in der Liste.");
    }

    [TestMethod]
    public void Shell_Grant_NeedsFileAndHomeRightAndRevokesReadAccess()
    {
        var admin = SetupAdministrator();
        var alice = CreateAlice(admin);
        string file = Path.GetRelativePath(root, Path.Combine(admin.HomeDirectory!, "geheim.txt")).Replace('\\', '/');
        Assert.IsTrue(new FileService(root, access: accounts.Access, session: admin).WriteText(Path.Combine(root, file), "x").IsOK());
        var shell = CreateShell(admin);
        var output = new TerminalBuffer(120);
        Assert.IsFalse(CanRead(alice, file));

        Assert.IsTrue(shell.ExecuteLine($"grant {file} alice r", output).IsOK());
        Assert.IsFalse(CanRead(alice, file), "Ohne Leserecht auf dem fremden Home bleibt die Datei unerreichbar.");
        Assert.IsTrue(shell.ExecuteLine($"grant {Path.GetDirectoryName(file)!.Replace('\\', '/')} alice r", output).IsOK());
        Assert.IsTrue(CanRead(alice, file));

        Assert.IsTrue(shell.ExecuteLine($"grant {file} alice none", output).IsOK());
        Assert.IsFalse(CanRead(alice, file));

        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine($"grant {file} alice x", output).Code);
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine($"grant {file} alice", output).Code);
        Assert.IsFalse(shell.ExecuteLine($"grant {file} niemand r", output).IsOK());
    }

    [TestMethod]
    public void Shell_SecurityAdopt_AssignsExistingFileAndRefusesSetupAndRecovery()
    {
        var admin = SetupAdministrator();
        var alice = CreateAlice(admin);
        File.WriteAllText(Path.Combine(root, "alt.txt"), "x");
        var shell = CreateShell(admin);
        var output = new TerminalBuffer(120);
        Assert.IsFalse(CanRead(alice, "alt.txt"), "Nicht zugeordnete Bestandsdateien bleiben gesperrt.");

        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("security adopt alt.txt", output).Code);
        Assert.IsTrue(shell.ExecuteLine("security adopt alt.txt alice", output).IsOK());
        Assert.IsTrue(CanRead(alice, "alt.txt"));

        StringAssert.Contains(shell.ExecuteLine("security setup zweiter", output).Message, "bereits Konten", StringComparison.Ordinal);
        StringAssert.Contains(shell.ExecuteLine("security recover admin", output).Message, "Recovery erfordert", StringComparison.Ordinal);
        Assert.IsFalse(shell.IsSecretInput, "Abgelehnte Aufrufe duerfen keine Kennworteingabe oeffnen.");
    }

    [TestMethod]
    public void DeleteUser_LogsOutTransfersFilesAndKeepsDatabaseLoadable()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        var files = new FileService(alice.HomeDirectory!, access: accounts.Access, session: alice);
        Assert.IsTrue(files.WriteText("notiz.txt", "hallo").IsOK());

        Assert.IsFalse(accounts.DeleteUser(alice, "admin").IsOK());
        Assert.IsFalse(accounts.DeleteUser(admin, "admin").IsOK());
        Assert.IsTrue(accounts.DeleteUser(admin, "alice").IsOK());
        Assert.IsNull(alice.UserId);
        Assert.IsFalse(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        Assert.IsTrue(accounts.Load().IsOK(), "Verwaiste Rechte duerfen die Kontodatei nicht sperren.");
        Assert.IsTrue(accounts.PrepareLogin(admin, "admin", AdminPassword)().IsOK());
        var adminFiles = new FileService(root, access: accounts.Access, session: admin);
        Assert.AreEqual("hallo", adminFiles.ReadText(Path.Combine(root, "home", "alice", "notiz.txt")).Value);
    }

    // Bedienbarkeit S2: Kontenliste und Rollenwechsel fuer die Seite „Benutzer“.
    [TestMethod]
    public void Accounts_NormalUser_Empty()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        Assert.AreEqual(0, accounts.Accounts(alice).Length);
        Assert.AreEqual(0, accounts.Accounts(accounts.CreateSession()).Length);
    }

    [TestMethod]
    public void Accounts_Admin_ListsSortedWithSelfFlag()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "zora", false, UserPassword)().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "Bob", true, UserPassword)().IsOK());
        CollectionAssert.AreEqual(new[]
        {
            new AccountInfo("admin", true, true), new AccountInfo("Bob", true, false), new AccountInfo("zora", false, false),
        }, accounts.Accounts(admin));
    }

    [TestMethod]
    public void SetRole_PromotesUser_LogsOutAllItsSessions()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var desktop = accounts.CreateSession();
        var terminal = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(desktop, "alice", UserPassword)().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(terminal, "alice", UserPassword)().IsOK());
        Assert.IsTrue(accounts.SetRole(admin, "alice", true).IsOK());
        Assert.IsNull(desktop.UserId);
        Assert.IsNull(terminal.UserId, "Auch die Terminalsitzung des Kontos wird abgemeldet.");
        Assert.IsNotNull(admin.UserId, "Der Ausfuehrende bleibt angemeldet.");
        Assert.IsTrue(accounts.Load().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(admin, "admin", AdminPassword)().IsOK(), "Load meldet alle Sitzungen ab.");
        var again = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(again, "alice", UserPassword)().IsOK());
        Assert.IsTrue(again.IsAdministrator, "Die neue Rolle ist gespeichert.");
        Assert.IsTrue(accounts.SetRole(admin, "alice", false).IsOK());
        Assert.IsTrue(accounts.PrepareLogin(again, "alice", UserPassword)().IsOK());
        Assert.IsFalse(again.IsAdministrator);
    }

    [TestMethod]
    public void SetRole_OwnAccount_Rejected()
    {
        var admin = SetupAdministrator();
        var result = accounts.SetRole(admin, "admin", false);
        Assert.AreEqual(ResultCode.InvalidArgument, result.Code);
        Assert.IsTrue(admin.IsAdministrator);
        Assert.IsTrue(accounts.Accounts(admin)[0].Administrator);
    }

    [TestMethod]
    public void SetRole_UnknownName_Denied()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        Assert.IsFalse(accounts.SetRole(admin, "niemand", true).IsOK());
        Assert.IsFalse(accounts.SetRole(alice, "alice", true).IsOK(), "Ohne Administratorrolle abgelehnt.");
        Assert.IsFalse(alice.IsAdministrator);
        Assert.IsNotNull(alice.UserId);
    }

    [TestMethod]
    public void SetRole_SaveFails_RoleUnchanged()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        accounts.MetadataFiles.OpenTemporary = _ => throw new IOException("No space left on device");
        var result = accounts.SetRole(admin, "alice", true);
        accounts.MetadataFiles.OpenTemporary = null;
        StringAssert.Contains(result.Message, FileAccessControl.UnsavedMessage);
        Assert.IsTrue(accounts.IsReady, "Ein sauber gescheitertes Speichern sperrt nicht.");
        Assert.IsFalse(accounts.Accounts(admin)[1].Administrator, "Die Rolle bleibt im Speicher unveraendert.");
        Assert.IsNotNull(alice.UserId, "Ohne gespeicherte Aenderung bleibt die Sitzung angemeldet.");
        Assert.IsTrue(accounts.Load().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(admin, "admin", AdminPassword)().IsOK(), "Load meldet alle Sitzungen ab.");
        Assert.IsFalse(accounts.Accounts(admin)[1].Administrator);
    }

    [TestMethod]
    public void Password_OwnChangeWorksForeignChangeNeedsAdministrator()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());

        Assert.IsFalse(accounts.PasswordWork(alice, "admin", "neues-kennwort-1")()().IsOK());
        Assert.IsTrue(accounts.PasswordWork(alice, "alice", "neues-kennwort-1")()().IsOK());
        Assert.IsTrue(accounts.Load().IsOK());
        Assert.IsFalse(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", "neues-kennwort-1")().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(admin, "admin", AdminPassword)().IsOK());
        Assert.IsTrue(accounts.PasswordWork(admin, "alice", "admin-gesetzt-1")()().IsOK());
    }

    [TestMethod]
    public void LoginFlow_SetupRequiresMatchingPasswordsThenLogsIn()
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var identity = accounts.CreateSession();
        var shell = CreateShell(identity);
        var output = new TerminalBuffer(120);
        var login = new LoginFlow(accounts, shell, output);
        Assert.IsTrue(login.IsActive);
        Assert.AreEqual("Administrator anlegen", login.Title);

        login.Submit("admin");
        Assert.IsTrue(login.IsSecret);
        login.Submit(AdminPassword);
        Assert.IsFalse(login.Submit("anderes-kennwort").IsOK());
        // Anfuehrungszeichen im Namen duerfen die erzeugte Befehlszeile nicht veraendern.
        login.Submit("admin\" x");
        login.Submit(AdminPassword);
        Assert.IsFalse(login.Submit(AdminPassword).IsOK());
        Assert.IsFalse(shell.IsBusy);

        login.Submit("admin");
        login.Submit(AdminPassword);
        Assert.IsTrue(login.Submit(AdminPassword).IsOK());
        WaitForPassword(() => shell.Poll(output));
        Assert.AreEqual("admin", identity.UserName);
        Assert.AreEqual("Anmelden", login.Title);
    }

    [TestMethod]
    public void LockedReason_NamesMissingDataDriveInsteadOfRecoveryBuild()
    {
        // Fehlstart ohne Laufwerk und disk unmount: kein Recovery-Build noetig, der Neustart mit Laufwerk genuegt.
        accounts.IsDataMounted = () => false;
        Assert.IsFalse(accounts.Load().IsOK());
        Assert.IsFalse(accounts.IsReady);
        Assert.IsFalse(accounts.NeedsSetup);
        StringAssert.Contains(accounts.LockedReason, "/data nicht eingebunden");
        Assert.IsFalse(accounts.LockedReason.Contains("Recovery-Build"));
    }

    [TestMethod]
    public void LockedReason_NamesRecoveryBuildForDamagedMetadataOnMountedDrive()
    {
        File.WriteAllText(Path.Combine(root, ".zehos-security.db"), "kaputt");
        Assert.IsFalse(accounts.Load().IsOK());
        Assert.IsFalse(accounts.IsReady);
        StringAssert.Contains(accounts.LockedReason, "Recovery-Build");
    }

    [TestMethod]
    public void LockedReason_FollowsUnmountAfterLogin()
    {
        SetupAdministrator();
        Assert.IsTrue(accounts.Load().IsOK());
        accounts.IsDataMounted = () => false;
        accounts.Lock();
        StringAssert.Contains(accounts.LockedReason, "nicht eingebunden");
    }

    [TestMethod]
    public void LockedReason_MountedLockAfterLoginGivesRecoveryText()
    {
        SetupAdministrator();
        accounts.Lock();
        StringAssert.Contains(accounts.LockedReason, "Recovery-Build");
    }

    [TestMethod]
    public void LockedReason_BothTextsFitLoginWindowColumns()
    {
        // Der Gast zeichnet mit 16 px Glyphbreite (Gastfoto 1920x1080): 680 px fassen 42 Spalten.
        int columns = 680 / 16;
        SetupAdministrator();
        accounts.Lock();
        Assert.IsTrue(accounts.LockedReason.Length <= columns, accounts.LockedReason);
        accounts.IsDataMounted = () => false;
        accounts.Lock();
        Assert.IsTrue(accounts.LockedReason.Length <= columns, accounts.LockedReason);
    }

    [TestMethod]
    public void LockedReason_IsCachedUntilNextLockOrLoad()
    {
        SetupAdministrator();
        accounts.Lock();
        StringAssert.Contains(accounts.LockedReason, "Recovery-Build");
        accounts.IsDataMounted = () => false;
        StringAssert.Contains(accounts.LockedReason, "Recovery-Build");
        accounts.Lock();
        StringAssert.Contains(accounts.LockedReason, "nicht eingebunden");
    }

    [TestMethod]
    public void Desktop_LockedAccounts_RenderLoginWindowWithoutInputFields()
    {
        // Prueft nur, dass das gesperrte Fenster ohne Ausnahme gezeichnet wird; der Text selbst ist im Gastlauf
        // (test-desktop-guest.py --nodisk) per Pixelspanne geprueft.
        accounts.IsDataMounted = () => false;
        Assert.IsFalse(accounts.Load().IsOK());
        var identity = accounts.CreateSession();
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(root), session: new DesktopSession(accounts, CreateShell(identity), identity));
        var pixels = new int[1024 * 768];
        desktop.Render(new PixelSurface(1024, 768, pixels), 0, 10, 10, PointerButtons.None);
        Assert.IsTrue(Array.Exists(pixels, value => value != 0));
    }

    [TestMethod]
    public void UserSession_LoginAsCopiesIdentityAndCountsChanges()
    {
        var admin = SetupAdministrator();
        var terminal = accounts.CreateSession();
        int generation = terminal.Generation;
        terminal.LoginAs(admin);
        Assert.AreEqual(admin.UserId, terminal.UserId);
        Assert.AreNotEqual(generation, terminal.Generation);
        admin.Logout();
        Assert.IsNotNull(terminal.UserId, "Terminals behalten nach der Uebernahme ihre eigene Identitaet.");
    }

    [TestMethod]
    public void Desktop_LoginScreenGatesInputAndIdentityChangeClosesWindows()
    {
        var admin = SetupAdministrator();
        var identity = accounts.CreateSession();
        var shell = CreateShell(identity);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(root), session: new DesktopSession(accounts, shell, identity));
        var surface = new PixelSurface(1024, 768, new int[1024 * 768]);
        desktop.Render(surface, 0, 10, 10, PointerButtons.None);

        // Die Terminal-Schaltflaeche der Leiste bleibt ohne Anmeldung wirkungslos.
        desktop.Handle(new(InputEventType.PointerDown, X: 240, Y: 740, Button: PointerButtons.Left));
        Assert.AreEqual(0, desktop.Windows.Count);
        foreach (string line in new[] { AdminPassword })
        {
            foreach (char character in line) desktop.Handle(new(InputEventType.Text, Character: character));
            desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        }
        WaitForPassword(() => { desktop.Update(0); return identity.UserId != null; });
        Assert.AreEqual("admin", identity.UserName);

        desktop.OpenTerminal();
        Assert.AreEqual(1, desktop.Windows.Count);
        // Abmelden und erneutes Anmelden ausserhalb des Desktops schliesst die Fenster vor jeder Eingabe.
        identity.Logout();
        identity.LoginAs(admin);
        desktop.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.AreEqual(0, desktop.Windows.Count);
        desktop.Render(surface, 0, 10, 10, PointerButtons.None);
        Assert.IsNotNull(admin.UserId);
    }

    [TestMethod]
    public void Desktop_LoginScreen_UsesSceneCacheForPointerMoves_AndRedrawsOnInputAndCompletion()
    {
        SetupAdministrator();
        var identity = accounts.CreateSession();
        var shell = CreateShell(identity);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(root), session: new DesktopSession(accounts, shell, identity));
        var pixels = new int[1024 * 768];
        var surface = new PixelSurface(1024, 768, pixels);
        Assert.IsNull(desktop.Render(surface, 0, 10, 10, PointerButtons.None));

        // Ohne Aenderung der Anmeldung loest weder Update noch Zeigerbewegung ein neues Bild aus.
        pixels[0] = 12345;
        desktop.Update(100);
        desktop.Handle(new(InputEventType.PointerMove, X: 300, Y: 200));
        Assert.AreEqual((10, 10), desktop.Render(surface, 100, 300, 200, PointerButtons.None));
        Assert.AreEqual(12345, pixels[0]);

        desktop.Handle(new(InputEventType.Text, Character: 'a'));
        Assert.IsNull(desktop.Render(surface, 100, 300, 200, PointerButtons.None));
        Assert.AreNotEqual(12345, pixels[0]);

        // Der Name steht in der Liste; getippt wird nur das Kennwort.
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Backspace));
        foreach (char character in AdminPassword) desktop.Handle(new(InputEventType.Text, Character: character));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        desktop.Render(surface, 100, 300, 200, PointerButtons.None);
        // Die abgeschlossene Pruefung muss das Bild ohne weitere Eingabe erneuern.
        WaitForPassword(() => { desktop.Update(100); return identity.UserId != null; });
        Assert.IsNull(desktop.Render(surface, 100, 300, 200, PointerButtons.None));
    }

    [TestMethod]
    public void Abmelden_WithPendingPromptOrRunningWorker_StillLogsOut()
    {
        var admin = SetupAdministrator();
        var identity = accounts.CreateSession();
        identity.LoginAs(admin);
        var shell = CreateShell(identity);
        var output = new TerminalBuffer(120);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(root), session: new DesktopSession(accounts, shell, identity));
        var surface = new PixelSurface(1024, 768, new int[1024 * 768]);
        desktop.Render(surface, 0, 10, 10, PointerButtons.None);

        Assert.IsTrue(shell.ExecuteLine("passwd", output).IsOK());
        Assert.IsTrue(shell.IsSecretInput);
        Logout(desktop);
        Assert.IsNull(identity.UserId);
        Assert.IsFalse(shell.IsSecretInput, "Abmelden darf nicht als Kennwort der offenen Abfrage enden.");

        identity.LoginAs(admin);
        Assert.IsTrue(shell.ExecuteLine("user add bob user", output).IsOK());
        Assert.IsTrue(shell.ExecuteLine("bob-password-1234", output).IsOK());
        Assert.IsTrue(shell.IsBusy);
        Logout(desktop);
        Assert.IsNull(identity.UserId);
        WaitForPassword(() => shell.Poll(output));
        Assert.IsTrue(accounts.ListUsers(admin).Length == 1, "Nach dem Abmelden darf die Berechnung kein Konto mehr anlegen.");
    }

    [TestMethod]
    public void DesktopIdentityChangeReloadsPreferencesAndClearsPrivateAppearance()
    {
        var admin = SetupAdministrator();
        var identity = accounts.CreateSession();
        identity.LoginAs(admin);
        var shell = CreateShell(identity);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(identity.HomeDirectory ?? root), session: new DesktopSession(accounts, shell, identity));
        var preferences = desktop.Preferences;
        preferences.Apply(preferences.Settings with { Dark = false, Wallpaper = 2 });
        identity.Logout();
        desktop.Update(1000);
        Assert.AreNotSame(preferences, desktop.Preferences);
        Assert.IsTrue(desktop.Preferences.Settings.Dark);
        Assert.AreEqual(0, desktop.Preferences.Settings.Wallpaper);
        identity.LoginAs(admin);
        desktop.Update(2000);
        Assert.IsFalse(desktop.Preferences.Settings.Dark);
        Assert.AreEqual(2, desktop.Preferences.Settings.Wallpaper);
    }

    [TestMethod]
    public void LogoutRemainsAvailableWithEightOpenWindows()
    {
        var admin = SetupAdministrator();
        var identity = accounts.CreateSession();
        identity.LoginAs(admin);
        var shell = CreateShell(identity);
        var desktop = new Desktop(1024, 768, new byte[4096], 8, 16, () => new ShellService(),
            () => new FileService(root), session: new DesktopSession(accounts, shell, identity));
        while (desktop.OpenTerminal()) { }
        Assert.AreEqual(Desktop.MaximumWindows, desktop.Windows.Count);
        Logout(desktop);
        Assert.IsNull(identity.UserId);
    }

    private static void Logout(Desktop desktop)
    {
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Alt));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.F1));
        desktop.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Alt));
        // Suche -> Kacheln -> Ein/Aus; Enter oeffnet das Untermenue, dessen erster Eintrag Abmelden ist.
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        desktop.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
    }

    [TestMethod]
    public void LoginWork_IdentityChangedWhileHashing_DoesNotApply()
    {
        var admin = SetupAdministrator();
        var identity = accounts.CreateSession();
        identity.LoginAs(admin);
        var apply = accounts.LoginWork(identity, "admin", AdminPassword)();
        identity.Logout();
        Assert.IsFalse(apply().IsOK());
        Assert.IsNull(identity.UserId, "Ein vor dem Abmelden gestartetes Login darf den Desktop nicht entsperren.");
    }

    [TestMethod]
    public void LoginFlow_StalePromptDoesNotSwallowLogin()
    {
        var admin = SetupAdministrator();
        var identity = accounts.CreateSession();
        identity.LoginAs(admin);
        var shell = CreateShell(identity);
        var output = new TerminalBuffer(120);
        Assert.IsTrue(shell.ExecuteLine("passwd", output).IsOK());
        identity.Logout();

        var login = new LoginFlow(accounts, shell, output);
        login.Submit("admin");
        Assert.IsTrue(login.Submit(AdminPassword).IsOK());
        WaitForPassword(() => shell.Poll(output));
        Assert.AreEqual("admin", identity.UserName);
    }

    [TestMethod]
    public void PasswordWork_ActorRemovedWhileHashing_DoesNotApply()
    {
        var admin = SetupAdministrator();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "second", true, "second-password-1")().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, UserPassword)().IsOK());
        var second = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(second, "second", "second-password-1")().IsOK());

        var apply = accounts.PasswordWork(second, "alice", "geaendert-12345")();
        Assert.IsTrue(accounts.DeleteUser(admin, "second").IsOK());
        Assert.IsFalse(apply().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", UserPassword)().IsOK());
    }
}
