using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket V: Kontonamen ohne Anmeldung und Anmeldung nach gewonnenem Muenzwurf.</summary>
[TestClass]
[DoNotParallelize]
public sealed class LoginNamesTests
{
    private const string Password = "login-names-password-1";
    private string root = null!;
    private AccountService accounts = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-login-names-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            IsDataMounted = () => true,
            SetupWindowOpen = true,
        };
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    /// <summary>Legt <paramref name="administrator"/> als ersten Administrator an, dazu je ein normales Konto aus <paramref name="users"/>.</summary>
    private UserSession Setup(string administrator, params string[] users)
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, administrator, Password)()().IsOK());
        foreach (string user in users) Assert.IsTrue(accounts.PrepareCreateUser(admin, user, false, Password)().IsOK(), user);
        return admin;
    }

    [TestMethod]
    public void LoginNames_NotReady_IsEmpty()
    {
        Assert.AreEqual(0, accounts.LoginNames().Length, "vor dem Laden");
        Setup("admin", "alice");
        accounts.Lock();
        Assert.IsFalse(accounts.IsReady);
        Assert.AreEqual(0, accounts.LoginNames().Length, "gesperrt");
    }

    [TestMethod]
    public void LoginNames_SortedWithoutIdsOrRoles()
    {
        var admin = Setup("zoe");
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "Admin", true, Password)().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "bob", false, Password)().IsOK());

        // Ohne angemeldete Sitzung lesbar; nur Namen, keine Ids oder Rollen wie bei ListUsers.
        CollectionAssert.AreEqual(new[] { "Admin", "bob", "zoe" }, accounts.LoginNames());
    }

    [TestMethod]
    public void CoinLogin_User_LogsInWithHome()
    {
        Setup("admin", "alice");
        var session = accounts.CreateSession();
        Assert.IsTrue(accounts.AllowsCoinLogin("alice"));

        Assert.IsTrue(accounts.CoinLogin(session, "alice").IsOK());

        Assert.AreEqual("alice", session.UserName);
        Assert.IsFalse(session.IsAdministrator);
        Assert.AreEqual(Path.Combine(root, "home", "alice"), session.HomeDirectory);
        Assert.IsNotNull(session.UserId);
        // Wie nach einer Kennwortanmeldung: Die Sitzung gilt als aktuelles Konto, ihr Heimatverzeichnis ist erreichbar.
        Assert.IsTrue(accounts.Access.Check(session, Path.Combine(root, "home", "alice"), FilePermission.Write).IsOK());
    }

    [TestMethod]
    public void CoinLogin_Administrator_Denied()
    {
        Setup("admin", "alice");
        var session = accounts.CreateSession();
        Assert.IsFalse(accounts.AllowsCoinLogin("admin"));
        Assert.IsFalse(accounts.AllowsCoinLogin("ADMIN"), "Namen ohne Beachtung der Gross-/Kleinschreibung wie bei der Anmeldung");

        Assert.IsFalse(accounts.CoinLogin(session, "admin").IsOK());
        Assert.IsFalse(accounts.CoinLogin(session, "ADMIN").IsOK());
        Assert.IsNull(session.UserId);
    }

    [TestMethod]
    public void CoinLogin_UnknownName_Denied()
    {
        Setup("admin", "alice");
        var session = accounts.CreateSession();
        Assert.IsFalse(accounts.AllowsCoinLogin("mallory"));
        Assert.IsFalse(accounts.CoinLogin(session, "mallory").IsOK());
        Assert.IsNull(session.UserId);

        // Gesperrte Konten: auch ein bekannter Name wird nicht mehr angeboten.
        accounts.Lock();
        Assert.IsFalse(accounts.AllowsCoinLogin("alice"));
        Assert.IsFalse(accounts.CoinLogin(session, "alice").IsOK());
        Assert.IsNull(session.UserId);
    }

    [TestMethod]
    public void CoinLogin_AlreadyLoggedIn_Denied()
    {
        var admin = Setup("admin", "alice", "bob");
        var session = accounts.CreateSession();
        Assert.IsTrue(accounts.CoinLogin(session, "alice").IsOK());
        int generation = session.Generation;

        Assert.IsFalse(accounts.CoinLogin(session, "bob").IsOK());
        Assert.AreEqual("alice", session.UserName);
        Assert.AreEqual(generation, session.Generation, "Die bestehende Anmeldung bleibt unberuehrt.");

        // Auch die Sitzung eines angemeldeten Administrators wird nicht ersetzt.
        Assert.IsFalse(accounts.CoinLogin(admin, "bob").IsOK());
        Assert.AreEqual("admin", admin.UserName);
    }
}
