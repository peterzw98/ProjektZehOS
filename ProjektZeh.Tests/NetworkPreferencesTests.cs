using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit S3: gespeicherte Netzwerkwahl (.zehos-network.conf).</summary>
[TestClass]
[DoNotParallelize]
public sealed class NetworkPreferencesTests
{
    internal const string Password = "network-settings-password-1";
    private string root = null!;
    private AccountService accounts = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), $"zehos-network-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        accounts = CreateAccounts(root);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    internal static AccountService CreateAccounts(string root) => new(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
    {
        IsDataMounted = () => true,
        SetupWindowOpen = true,
    };

    /// <summary>Ein Administrator "admin" und eine Benutzerin "alice", beide angemeldet.</summary>
    internal static (UserSession Admin, UserSession User) SetupAdminAndUser(AccountService accounts)
    {
        Assert.AreEqual(ResultCode.NotFound, accounts.Load().Code);
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.SetupWork(admin, "admin", Password)()().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, Password)().IsOK());
        var user = accounts.CreateSession();
        Assert.IsTrue(accounts.CoinLogin(user, "alice").IsOK());
        return (admin, user);
    }

    internal static NetworkSettings Static() => new()
    {
        Dhcp = false, Address = "192.168.10.20", Mask = "255.255.255.0", Gateway = "192.168.10.1", Dns = "192.168.10.2", TimeServer = "time.example.org",
    };

    private string ConfigPath => Path.Combine(root, NetworkPreferences.FileName);

    [TestMethod]
    public void Parse_Empty_IsDhcp()
    {
        var value = NetworkSettings.Parse("");
        Assert.IsTrue(value.Dhcp);
        Assert.AreEqual("", value.Address);
        Assert.AreEqual(NetworkAutoConfiguration.TimeServer, value.TimeServer);
        Assert.AreEqual(new NetworkSettings(), value);
    }

    [TestMethod]
    public void SerializeParse_RoundTrips()
    {
        var original = Static();
        string text = original.Serialize();
        StringAssert.StartsWith(text, "version=1\n");
        Assert.AreEqual(original, NetworkSettings.Parse(text));
        Assert.AreEqual(text, NetworkSettings.Parse(text).Serialize());
        // DHCP schreibt keine Adressen; ein Zeilenumbruch im Zeitserver kann keine Einstellung einschleusen.
        Assert.AreEqual("version=1\ndhcp=true\ntimeServer=pool.ntp.org\n", new NetworkSettings { Address = "1.2.3.4" }.Serialize());
        Assert.AreEqual(NetworkAutoConfiguration.TimeServer, NetworkSettings.Parse(new NetworkSettings { TimeServer = "a\ndhcp=false" }.Serialize()).TimeServer);
        var injected = NetworkSettings.Parse((Static() with { Gateway = "192.168.10.1\ntimeServer=evil.example" }).Serialize());
        Assert.IsTrue(injected.Dhcp);
        Assert.AreEqual("time.example.org", injected.TimeServer);
    }

    [TestMethod]
    public void Parse_StaticWithBadMask_FallsBackToDhcp()
    {
        var bad = NetworkSettings.Parse(Static().Serialize().Replace("mask=255.255.255.0", "mask=255.0.255.0", StringComparison.Ordinal));
        Assert.IsTrue(bad.Dhcp);
        Assert.AreEqual("", bad.Address);
        Assert.AreEqual("time.example.org", bad.TimeServer, "Defekte Werte fallen einzeln: der Zeitserver bleibt.");
        Assert.IsTrue(NetworkSettings.Parse("dhcp=false\naddress=10.0.0.5\n").Dhcp, "Fehlende Adressen = DHCP");
        Assert.IsTrue(NetworkSettings.Parse("dhcp=vielleicht\n").Dhcp);
    }

    [TestMethod]
    public void Parse_TimeServerWithSpace_FallsBackToDefault()
    {
        foreach (string value in new[] { "pool ntp.org", "", "zeit_server", "zähler.de", new string('a', 254) })
            Assert.AreEqual(NetworkAutoConfiguration.TimeServer, NetworkSettings.Parse("timeServer=" + value + "\n").TimeServer, value);
        Assert.AreEqual("de.pool.ntp.org", NetworkSettings.Parse("timeServer=de.pool.ntp.org\n").TimeServer);
        Assert.AreEqual(new string('a', 253), NetworkSettings.Parse("timeServer=" + new string('a', 253) + "\n").TimeServer);
    }

    [TestMethod]
    public void Apply_User_Denied()
    {
        var (_, user) = SetupAdminAndUser(accounts);
        var preferences = new NetworkPreferences(accounts);
        Assert.AreEqual(FileAccessControl.Denied().Message, preferences.Apply(user, Static()).Message);
        Assert.IsFalse(File.Exists(ConfigPath));
        Assert.IsTrue(preferences.Settings.Dhcp);
    }

    [TestMethod]
    public void Apply_Admin_SavesAndLoads()
    {
        var (admin, _) = SetupAdminAndUser(accounts);
        var preferences = new NetworkPreferences(accounts);
        Assert.IsTrue(preferences.Load().IsOK(), "fehlende Datei = Standard");
        Assert.IsTrue(preferences.Settings.Dhcp);
        Assert.IsTrue(preferences.Apply(admin, Static()).IsOK());
        Assert.AreEqual(Static(), preferences.Settings);

        // Ungueltige Werte werden abgelehnt, statt still DHCP zu speichern; die alte Wahl bleibt.
        Assert.AreEqual(ResultCode.InvalidArgument, preferences.Apply(admin, Static() with { Mask = "255.0.255.0" }).Code);
        Assert.AreEqual(ResultCode.InvalidArgument, preferences.Apply(admin, Static() with { TimeServer = "a b" }).Code);
        Assert.AreEqual(Static(), preferences.Settings);

        // Wie nach einem Neustart: neue Kontenverwaltung, noch niemand angemeldet.
        var reloaded = CreateAccounts(root);
        Assert.IsTrue(reloaded.Load().IsOK());
        var again = new NetworkPreferences(reloaded);
        Assert.IsTrue(again.Load().IsOK());
        Assert.AreEqual(Static(), again.Settings);

        Assert.IsTrue(preferences.Apply(admin, new NetworkSettings()).IsOK());
        Assert.IsTrue(again.Load().IsOK());
        Assert.IsTrue(again.Settings.Dhcp);
    }

    /// <summary>Wie LoginConfig_ProtectedLikeCommandTable_ForFilesAndShell: nur Apply eines Administrators schreibt die Datei.</summary>
    [TestMethod]
    public void File_NotWritableByNormalUser()
    {
        var (admin, user) = SetupAdminAndUser(accounts);
        var preferences = new NetworkPreferences(accounts);
        Assert.IsTrue(preferences.Apply(admin, Static()).IsOK());
        string before = File.ReadAllText(ConfigPath);
        string home = Path.Combine(root, "home", "alice");
        string decoy = Path.Combine(home, "decoy.txt");
        foreach (var (actor, name) in new[] { (user, "alice"), (admin, "admin") })
        {
            var files = new FileService(home, access: accounts.Access, session: actor);
            Assert.IsTrue(name == "admin" || files.WriteText(decoy, "dhcp=true\n").IsOK(), "Gegenprobe: eigene Datei schreibbar");
            Assert.IsFalse(files.WriteText(ConfigPath, "dhcp=true\n").IsOK(), name + " WriteText");
            Assert.IsFalse(files.Touch(ConfigPath).IsOK(), name + " Touch");
            Assert.IsFalse(files.DeleteFile(ConfigPath).IsOK(), name + " DeleteFile");
            Assert.IsFalse(files.CopyFile(decoy, ConfigPath).IsOK(), name + " CopyFile hin");
            Assert.IsFalse(files.MoveFile(ConfigPath, Path.Combine(home, "weg.conf")).IsOK(), name + " MoveFile weg");
        }
        Assert.AreEqual(before, File.ReadAllText(ConfigPath));
        Assert.IsTrue(new NetworkPreferences(accounts).Load().IsOK());
    }
}
