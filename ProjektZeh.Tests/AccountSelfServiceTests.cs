using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>
/// #1032: Seite „Konto“ im Kontodienst. Eigenes Kennwort und eigener Name; beim Umbenennen ziehen Verzeichnis, Rechte und das
/// Hintergrundbild mit, und jeder gescheiterte Schritt laesst den alten Stand vollstaendig stehen.
/// </summary>
[TestClass]
public sealed class AccountSelfServiceTests
{

    // Verknuepfungen anzulegen braucht unter Windows besondere Rechte; ohne sie ist der Test nicht aussagekraeftig statt rot.
    private static void CreateDirLinkOrSkip(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("Symlinks sind hier nicht erlaubt: " + exception.Message);
        }
    }

    private const string BobPassword = "bob-password-1234";
    private const string NoSpace = "No space left on device";
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private AccountService accounts = null!;
    private UserSession admin = null!;
    private UserSession bob = null!;
    private UserSession bobTerminal = null!;
    private string OldHome => Path.Combine(root, "home", "bob");
    private string NewHome => Path.Combine(root, "home", "robert");
    private string Marker => Path.Combine(root, AccountService.RenameMarkerFile);
    private static string Settings(string home) => File.ReadAllText(Path.Combine(home, DesktopPreferences.FileName));

    /// <summary>Stromausfall: Der Lauf endet an dieser Stelle, nichts danach (auch kein Zuruecknehmen) laeuft mehr.</summary>
    private sealed class PowerLoss : Exception;

    /// <summary>Neustart: neuer Dienst auf derselben Platte, Load wie beim Boot; danach meldet sich bob an.</summary>
    private (AccountService Service, UserSession Bob) Restart(string name)
    {
        var restarted = NewService(root);
        Assert.IsTrue(restarted.Load().IsOK());
        var session = restarted.CreateSession();
        Assert.IsTrue(restarted.PrepareLogin(session, name, BobPassword)().IsOK(), name);
        return (restarted, session);
    }

    private static AccountService NewService(string root) => new(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));

    [TestInitialize]
    public void Setup()
    {
        Directory.CreateDirectory(root);
        accounts = NewService(root);
        admin = accounts.CreateSession();
        bob = accounts.CreateSession();
        bobTerminal = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "bob", false, BobPassword)().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(bob, "bob", BobPassword)().IsOK());
        bobTerminal.LoginAs(bob);
        // Daten im Verzeichnis: Datei, Unterordner mit Datei, eine Freigabe an admin und ein eigenes Hintergrundbild.
        var files = new FileService(OldHome, access: accounts.Access, session: bob);
        Assert.IsTrue(files.WriteText("brief.txt", "Hallo").IsOK());
        Assert.IsTrue(files.CreateDirectory("Bilder").IsOK());
        Assert.IsTrue(files.WriteText("Bilder/bild.bmp", "BM").IsOK());
        Assert.IsTrue(accounts.Grant(bob, Path.Combine(OldHome, "brief.txt"), "admin", FilePermission.Read).IsOK());
        Assert.IsTrue(files.WriteText(DesktopPreferences.FileName,
            $"version=2\ndark=False\naccent=2\nwallpaper=4\nimage={OldHome}/Bilder/bild.bmp\nshortcuts=Dateien|Terminal\n").IsOK());
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    /// <summary>Alles, was ein Umbenennen beruehren darf: Kontendatei und jede Datei unter home samt Inhalt.</summary>
    private string Snapshot()
    {
        var text = new StringBuilder(File.ReadAllText(Path.Combine(root, AccountService.MetadataFile)));
        foreach (string path in Directory.EnumerateFileSystemEntries(Path.Combine(root, "home"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            text.Append('\n').Append(path).Append('=').Append(File.Exists(path) ? File.ReadAllText(path) : "<dir>");
        return text.ToString();
    }

    private ResultErr Rename(UserSession actor, string name, string password = BobPassword) => accounts.RenameSelfWork(actor, name, password)()();

    private void AssertOldStateIntact(string before, string because)
    {
        Assert.AreEqual(before, Snapshot(), because);
        Assert.IsFalse(File.Exists(Marker), "Vormerkung entfernt: " + because);
        Assert.IsTrue(accounts.IsReady, because);
        var reloaded = NewService(root);
        Assert.IsTrue(reloaded.Load().IsOK(), because);
        Assert.AreEqual(accounts.Access.Serialize(), reloaded.Access.Serialize(), because);
        var probe = reloaded.CreateSession();
        Assert.IsTrue(reloaded.PrepareLogin(probe, "bob", BobPassword)().IsOK(), because);
        Assert.AreEqual(OldHome, reloaded.OwnHome(probe), because);
        Assert.IsTrue(reloaded.Access.Check(probe, Path.Combine(OldHome, "brief.txt"), FilePermission.Write).IsOK(), because);
    }

    [TestMethod]
    public void OwnNameAndHome_OnlyForLoggedInAccount()
    {
        Assert.AreEqual("bob", accounts.OwnName(bob));
        Assert.AreEqual(OldHome, accounts.OwnHome(bob));
        Assert.AreEqual("admin", accounts.OwnName(admin));
        var nobody = accounts.CreateSession();
        Assert.IsNull(accounts.OwnName(nobody));
        Assert.IsNull(accounts.OwnHome(nobody));
        accounts.Lock();
        Assert.IsNull(accounts.OwnName(new UserSession(bob.UserId ?? "x", "bob", false, OldHome)));
    }

    [TestMethod]
    public void ChangeOwnPassword_NeedsOldPasswordAndIsStored()
    {
        string before = Snapshot();
        var wrong = accounts.ChangeOwnPasswordWork(bob, "falsches-kennwort-1", "neues-kennwort-123")()();
        Assert.IsFalse(wrong.IsOK());
        StringAssert.Contains(wrong.Message, "Kennwort falsch");
        var tooShort = accounts.ChangeOwnPasswordWork(bob, BobPassword, "kurz")()();
        Assert.AreEqual(ResultCode.InvalidArgument, tooShort.Code);
        Assert.AreEqual(before, Snapshot());

        Assert.IsTrue(accounts.ChangeOwnPasswordWork(bob, BobPassword, "neues-kennwort-123")()().IsOK());
        var reloaded = NewService(root);
        Assert.IsTrue(reloaded.Load().IsOK());
        Assert.IsFalse(reloaded.PrepareLogin(reloaded.CreateSession(), "bob", BobPassword)().IsOK());
        Assert.IsTrue(reloaded.PrepareLogin(reloaded.CreateSession(), "bob", "neues-kennwort-123")().IsOK());
        Assert.AreEqual("bob", bob.UserName, "Kennwortaenderung meldet nicht ab");
    }

    [TestMethod]
    public void ChangeOwnPassword_RefusedWithoutLoginOrAfterLogoutInBetween()
    {
        Assert.IsFalse(accounts.ChangeOwnPasswordWork(accounts.CreateSession(), BobPassword, "neues-kennwort-123")()().IsOK());
        var work = accounts.ChangeOwnPasswordWork(bob, BobPassword, "neues-kennwort-123")();
        bob.Logout();
        Assert.IsFalse(work().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(bob, "bob", BobPassword)().IsOK());
    }

    [TestMethod]
    public void ChangeOwnPassword_FullDiskKeepsOldPassword()
    {
        accounts.MetadataFiles.OpenTemporary = _ => throw new IOException(NoSpace);
        var result = accounts.ChangeOwnPasswordWork(bob, BobPassword, "neues-kennwort-123")()();
        StringAssert.Contains(result.Message, FileAccessControl.UnsavedMessage);
        accounts.MetadataFiles.OpenTemporary = null;
        Assert.IsTrue(accounts.IsReady);
        Assert.IsTrue(accounts.PrepareLogin(accounts.CreateSession(), "bob", BobPassword)().IsOK());
    }

    [TestMethod]
    public void Rename_MovesHomeRightsAndWallpaperAndLogsOutEverySession()
    {
        Assert.IsTrue(accounts.PrepareLogin(admin, "admin", "admin-password-123")().IsOK());
        var result = Rename(bob, "robert");
        Assert.IsTrue(result.IsOK(), result.Message);

        Assert.IsFalse(Directory.Exists(OldHome));
        Assert.AreEqual("Hallo", File.ReadAllText(Path.Combine(NewHome, "brief.txt")));
        Assert.AreEqual("BM", File.ReadAllText(Path.Combine(NewHome, "Bilder", "bild.bmp")));
        string conf = File.ReadAllText(Path.Combine(NewHome, DesktopPreferences.FileName));
        StringAssert.Contains(conf, $"image={NewHome}/Bilder/bild.bmp\n");
        StringAssert.Contains(conf, "shortcuts=Dateien|Terminal\n");
        Assert.IsNull(bob.UserId, "Desktopsitzung abgemeldet");
        Assert.IsNull(bobTerminal.UserId, "Terminal abgemeldet");
        Assert.AreEqual("admin", admin.UserName, "andere Konten bleiben angemeldet");

        var reloaded = NewService(root);
        Assert.IsTrue(reloaded.Load().IsOK());
        Assert.AreEqual(accounts.Access.Serialize(), reloaded.Access.Serialize());
        Assert.IsFalse(reloaded.PrepareLogin(reloaded.CreateSession(), "bob", BobPassword)().IsOK());
        var robert = reloaded.CreateSession();
        Assert.IsTrue(reloaded.PrepareLogin(robert, "robert", BobPassword)().IsOK());
        Assert.AreEqual(NewHome, robert.HomeDirectory);
        Assert.AreEqual(NewHome, reloaded.OwnHome(robert));
        foreach (string path in new[] { NewHome, Path.Combine(NewHome, "brief.txt"), Path.Combine(NewHome, "Bilder", "bild.bmp") })
            Assert.IsTrue(reloaded.Access.Check(robert, path, FilePermission.Write).IsOK(), path);
        string Encoded(string path) => Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
        StringAssert.Contains(reloaded.Access.Serialize(), $"G|{Encoded(Path.Combine(NewHome, "brief.txt"))}|{admin.UserId}|{(int)FilePermission.Read}\n",
            "Freigabe zieht mit");
        Assert.IsFalse(reloaded.Access.Serialize().Contains(Encoded(OldHome)), "kein Eintrag mit altem Pfad");
        var parsed = DesktopSettings.Parse(conf);
        Assert.AreEqual(DesktopSettings.CustomWallpaper, parsed.Wallpaper);
        Assert.AreEqual(NewHome + "/Bilder/bild.bmp", parsed.Image, "Parse behaelt den neuen Pfad");
        Assert.IsTrue(new FileService(NewHome, access: reloaded.Access, session: robert).ReadBytes(parsed.Image, 16).IsOK(), "Bild erreichbar");
    }

    [TestMethod]
    public void Rename_OrphanEntriesOfTheTargetAreReplaced()
    {
        // Ein Eintrag ohne Datei (etwa nach Stromausfall) unter dem Zielnamen blockiert nicht und erbt nichts.
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "robert", false, "robert-password-1")().IsOK());
        Assert.IsTrue(accounts.DeleteUser(admin, "robert").IsOK());
        Directory.Delete(NewHome);
        Assert.IsTrue(accounts.Access.Contains(NewHome));
        Assert.IsTrue(Rename(bob, "robert").IsOK());
        var robert = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(robert, "robert", BobPassword)().IsOK());
        Assert.IsTrue(accounts.Access.IsOwner(NewHome, robert.UserId!));
    }

    [TestMethod]
    public void Rename_WithoutHomeDirectoryRenamesAccountOnly()
    {
        Directory.Delete(OldHome, true);
        Assert.IsTrue(Rename(bob, "robert").IsOK());
        Assert.IsFalse(Directory.Exists(NewHome));
        Assert.IsTrue(accounts.PrepareLogin(accounts.CreateSession(), "robert", BobPassword)().IsOK());
    }

    [DataTestMethod]
    [DataRow("", "Ungueltiger Name")]
    [DataRow("ro bert", "Ungueltiger Name")]
    [DataRow("../admin", "Ungueltiger Name")]
    [DataRow("abcdefghijklmnopqrstuvwxyz0123456", "Ungueltiger Name")]
    [DataRow("admin", "vergeben")]
    [DataRow("ADMIN", "vergeben")]
    [DataRow("bob", "Gross-/Kleinschreibung")]
    [DataRow("Bob", "Gross-/Kleinschreibung")]
    public void Rename_InvalidOrTakenNameChangesNothing(string name, string message)
    {
        string before = Snapshot();
        var result = Rename(bob, name);
        Assert.IsFalse(result.IsOK(), name);
        StringAssert.Contains(result.Message, message, name);
        Assert.AreEqual("bob", bob.UserName);
        AssertOldStateIntact(before, name);
    }

    [DataTestMethod]
    [DataRow("dir")]
    [DataRow("file")]
    public void Rename_ExistingTargetChangesNothing(string kind)
    {
        if (kind == "dir") Directory.CreateDirectory(NewHome);
        else File.WriteAllText(NewHome, "fremd");
        string before = Snapshot();
        var result = Rename(bob, "robert");
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, "TargetExists");
        Assert.AreEqual("bob", bob.UserName);
        AssertOldStateIntact(before, kind);
    }

    [TestMethod]
    public void Rename_WrongPasswordChangesNothing()
    {
        string before = Snapshot();
        var result = Rename(bob, "robert", "falsches-kennwort-1");
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, "Kennwort falsch");
        Assert.AreEqual("bob", bob.UserName);
        AssertOldStateIntact(before, "Kennwort");
    }

    [TestMethod]
    public void Rename_RefusedWhileProgramsOrFileTasksRun()
    {
        string before = Snapshot();
        accounts.RenameBlockedReason = () => "Ein Linux-Programm laeuft.";
        var result = Rename(bob, "robert");
        StringAssert.Contains(result.Message, "Linux-Programm");
        accounts.RenameBlockedReason = () => throw new InvalidOperationException();
        Assert.IsFalse(Rename(bob, "robert").IsOK(), "Ausnahme sperrt");
        accounts.RenameBlockedReason = null;
        accounts.Access.CopyTargets.Add(Path.Combine(OldHome, "kopie.txt"));
        StringAssert.Contains(Rename(bob, "robert").Message, "Dateivorgaenge");
        accounts.Access.CopyTargets.Clear();
        AssertOldStateIntact(before, "laufende Arbeit");
    }

    [TestMethod]
    public void Rename_RefusedWithoutLoginOrAfterLogoutOrChangeInBetween()
    {
        Assert.IsFalse(Rename(accounts.CreateSession(), "robert").IsOK());
        var work = accounts.RenameSelfWork(bob, "robert", BobPassword)();
        bob.Logout();
        Assert.IsFalse(work().IsOK(), "abgemeldet");
        Assert.IsTrue(accounts.PrepareLogin(bob, "bob", BobPassword)().IsOK());
        work = accounts.RenameSelfWork(bob, "robert", BobPassword)();
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "robert", false, "robert-password-1")().IsOK());
        Assert.IsFalse(work().IsOK(), "Name inzwischen vergeben");
        Assert.AreEqual("bob", bob.UserName);
        Assert.IsTrue(Directory.Exists(OldHome));
    }

    [TestMethod]
    public void Rename_SettingsWriteFails_NothingChanged()
    {
        string before = Snapshot();
        accounts.HomeFiles = home => new FileService(home) { OpenTemporary = _ => throw new IOException(NoSpace) };
        var result = Rename(bob, "robert");
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, NoSpace);
        AssertOldStateIntact(before, "Einstellungen");
    }

    [TestMethod]
    public void Rename_WallpaperPathWouldGetTooLong_NothingChanged()
    {
        var files = new FileService(OldHome, access: accounts.Access, session: bob);
        string deep = "Bilder/" + new string('x', DesktopSettings.MaximumImageLength - OldHome.Length - 8);
        Assert.IsTrue(files.WriteText(DesktopPreferences.FileName, $"wallpaper=4\nimage={OldHome}/{deep}\n").IsOK());
        string before = Snapshot();
        var result = Rename(bob, "robert-mit-langem-namen");
        StringAssert.Contains(result.Message, "zu lang");
        AssertOldStateIntact(before, "Bildpfad");
    }

    [TestMethod]
    public void Rename_DirectoryMoveFails_SettingsRestored()
    {
        string before = Snapshot();
        accounts.MoveDirectory = (_, _) => throw new IOException("Geraetefehler");
        var result = Rename(bob, "robert");
        StringAssert.Contains(result.Message, "HomeMoveFailed");
        AssertOldStateIntact(before, "Umzug");
    }

    [DataTestMethod]
    [DataRow("anlegen")]
    [DataRow("schreiben")]
    [DataRow("sichern")]
    public void Rename_AccountFileUnchanged_DirectoryAndSettingsMoveBack(string fault)
    {
        string before = Snapshot();
        string rights = accounts.Access.Serialize();
        Break(fault);
        var result = Rename(bob, "robert");
        Repair();
        StringAssert.Contains(result.Message, FileAccessControl.UnsavedMessage, fault);
        Assert.AreEqual(rights, accounts.Access.Serialize(), "Rechte im Speicher zurueck");
        Assert.AreEqual("bob", accounts.OwnName(bob));
        AssertOldStateIntact(before, fault);
    }

    [TestMethod]
    public void Rename_AccountFileUnchangedButMoveBackFails_LocksAndKeepsData()
    {
        string metadata = File.ReadAllText(Path.Combine(root, AccountService.MetadataFile));
        int moves = 0;
        accounts.MoveDirectory = (from, to) => { if (++moves == 2) throw new IOException("Geraetefehler"); Directory.Move(from, to); };
        Break("anlegen");
        var result = Rename(bob, "robert");
        Repair();
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, NewHome);
        Assert.IsFalse(accounts.IsReady, "gesperrt statt halb umgezogen");
        Assert.IsNull(bob.UserId);
        Assert.AreEqual(metadata, File.ReadAllText(Path.Combine(root, AccountService.MetadataFile)), "Kontendatei unveraendert");
        Assert.AreEqual("Hallo", File.ReadAllText(Path.Combine(NewHome, "brief.txt")), "Daten erhalten");
        // Review #1032 P2 (a): Die Vormerkung bleibt; der naechste Boot holt das Verzeichnis zurueck.
        Assert.IsTrue(File.Exists(Marker));
        var (restarted, session) = Restart("bob");
        Assert.AreEqual(OldHome, restarted.OwnHome(session));
        Assert.AreEqual("Hallo", File.ReadAllText(Path.Combine(OldHome, "brief.txt")));
        Assert.IsFalse(Directory.Exists(NewHome));
        Assert.IsFalse(File.Exists(Marker));
    }

    [TestMethod]
    public void Rename_PowerLossAfterMoveBeforeSave_RestartRollsBack()
    {
        // Review #1032 P2 (a): Verzeichnis schon unter neuem Namen, Kontendatei noch alt.
        string before = Snapshot();
        accounts.MoveDirectory = (from, to) => { Directory.Move(from, to); throw new PowerLoss(); };
        Assert.ThrowsException<PowerLoss>(() => Rename(bob, "robert"));
        Assert.IsTrue(Directory.Exists(NewHome) && !Directory.Exists(OldHome), "Ausgangslage: Konto ohne Home");
        StringAssert.Contains(Settings(NewHome), "image=" + NewHome + "/Bilder/bild.bmp");

        var (restarted, session) = Restart("bob");
        Assert.AreEqual(before, Snapshot(), "Verzeichnis, Daten und Hintergrundbild wie vorher");
        Assert.IsFalse(File.Exists(Marker));
        Assert.AreEqual(OldHome, restarted.OwnHome(session));
        Assert.IsTrue(restarted.Access.Check(session, Path.Combine(OldHome, "brief.txt"), FilePermission.Write).IsOK());
        // Danach geht das Umbenennen normal.
        Assert.IsTrue(restarted.RenameSelfWork(session, "robert", BobPassword)()().IsOK());
        Assert.AreEqual("Hallo", File.ReadAllText(Path.Combine(NewHome, "brief.txt")));
        Assert.IsFalse(File.Exists(Marker));
    }

    [TestMethod]
    public void Rename_PowerLossBeforeMove_RestartRestoresSettings()
    {
        // Schritt 1 geschrieben (Bild zeigt auf den neuen Pfad), Verzeichnis noch nicht umbenannt.
        string before = Snapshot();
        accounts.MoveDirectory = (_, _) => throw new PowerLoss();
        Assert.ThrowsException<PowerLoss>(() => Rename(bob, "robert"));
        StringAssert.Contains(Settings(OldHome), "image=" + NewHome + "/Bilder/bild.bmp");
        Restart("bob");
        Assert.AreEqual(before, Snapshot());
        Assert.IsFalse(File.Exists(Marker));
    }

    [TestMethod]
    public void Rename_PowerLossAfterSave_RestartKeepsNewName()
    {
        // Gespeichert, aber die Vormerkung wurde nicht mehr geloescht.
        string id = bob.UserId!;
        Assert.IsTrue(Rename(bob, "robert").IsOK());
        string after = Snapshot();
        File.WriteAllText(Marker, $"ZEHOS-RENAME-1\n{id}|bob|robert\n");
        var restarted = NewService(root);
        Assert.IsTrue(restarted.Load().IsOK());
        Assert.IsFalse(File.Exists(Marker));
        Assert.AreEqual(after, Snapshot());
        var session = restarted.CreateSession();
        Assert.IsTrue(restarted.PrepareLogin(session, "robert", BobPassword)().IsOK());
        Assert.AreEqual(NewHome, restarted.OwnHome(session));
    }

    [TestMethod]
    public void Rename_PowerLossInsideMove_AliasIsReportedNotDeleted()
    {
        // Cosmos-FAT legt den neuen Eintrag vor dem Loeschen des alten an: nach Ausfall dazwischen zeigen beide Namen auf dieselben
        // Cluster (Review #1032 P2). Auf dem Host bildet ein Verzeichnis-Link das nach: dieselben Daten unter zwei Namen.
        accounts.MoveDirectory = (from, to) =>
        {
            CreateDirLinkOrSkip(to, from);
            throw new PowerLoss();
        };
        Assert.ThrowsException<PowerLoss>(() => Rename(bob, "robert"));
        File.WriteAllText(Path.Combine(NewHome, "neu.txt"), "Alias");
        Assert.AreEqual("Alias", File.ReadAllText(Path.Combine(OldHome, "neu.txt")), "Ausgangslage: ein Ordner, zwei Namen");

        var (restarted, session) = Restart("bob");
        Assert.AreEqual(OldHome, restarted.OwnHome(session));
        Assert.AreEqual("Hallo", File.ReadAllText(Path.Combine(OldHome, "brief.txt")));
        Assert.IsTrue(Directory.Exists(NewHome), "keiner der beiden Namen wird angeruehrt");
        Assert.IsTrue(File.Exists(Marker), "bleibt fuer den Administrator");
        // Laut gemeldet: Kernel schreibt RenameNotice ins Systemprotokoll, user list zeigt es nur Administratoren.
        string notice = restarted.RenameNotice!;
        StringAssert.Contains(notice, NewHome + " NICHT loeschen");
        StringAssert.Contains(notice, "DERSELBE Ordner");
        var adminSession = restarted.CreateSession();
        Assert.IsTrue(restarted.PrepareLogin(adminSession, "admin", "admin-password-123")().IsOK());
        Assert.IsTrue(restarted.ListUsers(adminSession).Contains("WARNUNG: " + notice));
        Assert.AreEqual(0, restarted.ListUsers(session).Length);
        StringAssert.Contains(restarted.RenameSelfWork(session, "robert", BobPassword)()().Message, "TargetExists");
        // Jedes weitere Laden meldet es erneut, bis jemand von Hand aufloest.
        Assert.IsTrue(restarted.Load().IsOK());
        Assert.AreEqual(notice, restarted.RenameNotice);
        // Von Hand aufgeloest (auf dem Host nur der Link; auf FAT braeuchte das eine Funktion, die keine Cluster freigibt).
        Directory.Delete(NewHome);
        Assert.IsTrue(restarted.Load().IsOK());
        Assert.IsNull(restarted.RenameNotice);
        Assert.IsFalse(File.Exists(Marker));
    }

    [TestMethod]
    public void Rename_PowerLoss_ReconcileWaitsWhileMutationsBlocked()
    {
        // Review #1032 P3: Der Abgleich ist eine Mutation und haelt sich an die Sperre bei Rootfehlern.
        accounts.MoveDirectory = (from, to) => { Directory.Move(from, to); throw new PowerLoss(); };
        Assert.ThrowsException<PowerLoss>(() => Rename(bob, "robert"));
        var blocked = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)))
        {
            MutationBlockedReason = () => "Identitaet unklar",
        };
        Assert.IsTrue(blocked.Load().IsOK());
        Assert.IsTrue(Directory.Exists(NewHome) && !Directory.Exists(OldHome), "nichts bewegt");
        Assert.IsTrue(File.Exists(Marker));
        StringAssert.Contains(blocked.RenameNotice, "Identitaet unklar");
        var (restarted, session) = Restart("bob");
        Assert.AreEqual(OldHome, restarted.OwnHome(session));
        Assert.IsNull(restarted.RenameNotice);
    }

    [TestMethod]
    public void Rename_MountBelowNewHome_Refused()
    {
        // Review #1032 P3: symmetrisch zum Abgleich; ein Mount am Zielpfad wuerde das umbenannte Verzeichnis verdecken.
        string before = Snapshot();
        accounts.MountBelow = folder => folder == NewHome ? NewHome : null;
        var result = Rename(bob, "robert");
        StringAssert.Contains(result.Message, "eingehaengt");
        AssertOldStateIntact(before, "Mount am Ziel");
    }

    [TestMethod]
    public void Rename_MountBelowHome_Refused()
    {
        // Review #1032 P2 (b): z. B. ~/Downloads eines laufenden Programms oder ein eingehaengtes Laufwerk.
        string before = Snapshot();
        string? asked = null;
        accounts.MountBelow = folder => { asked = folder; return folder == OldHome ? OldHome + "/Downloads" : null; };
        var result = Rename(bob, "robert");
        Assert.AreEqual(OldHome, asked);
        StringAssert.Contains(result.Message, "eingehaengt");
        Assert.AreEqual("bob", accounts.OwnName(bob));
        AssertOldStateIntact(before, "Mount");
    }

    [TestMethod]
    public void Rename_SaveLocksButFileIsOld_DirectoryMovesBack()
    {
        // Sicherung halb angelegt: Save sperrt, die Kontendatei hat aber nachweislich den alten Inhalt.
        string before = Snapshot();
        Break("halb gesichert");
        var result = Rename(bob, "robert");
        Repair();
        Assert.IsFalse(result.IsOK());
        Assert.IsFalse(accounts.IsReady);
        foreach (string backup in Directory.GetFiles(root, "*.bak")) File.Delete(backup);
        Assert.IsTrue(accounts.Load().IsOK());
        AssertOldStateIntact(before, "halb gesichert");
    }

    [TestMethod]
    public void Rename_SaveLeavesFileInDoubt_LocksAndKeepsDataAtNewName()
    {
        Break("nicht zurueck");
        var result = Rename(bob, "robert");
        Repair();
        Assert.IsFalse(result.IsOK());
        Assert.IsFalse(accounts.IsReady);
        StringAssert.Contains(result.Message, "Recovery");
        StringAssert.Contains(result.Message, NewHome);
        Assert.AreEqual("Hallo", File.ReadAllText(Path.Combine(NewHome, "brief.txt")));
    }

    private static bool Is(string path, string extension) => path.EndsWith(extension, StringComparison.Ordinal);

    private sealed class FullStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1)
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer[..(buffer.Length / 2)]);
            throw new IOException(NoSpace);
        }
    }

    /// <summary>Wie FullDiskAccountTests: Fehler an einem Schritt des Ersetzens der Kontendatei.</summary>
    private void Break(string fault)
    {
        var metadata = accounts.MetadataFiles;
        switch (fault)
        {
            case "anlegen": metadata.OpenTemporary = _ => throw new IOException(NoSpace); break;
            case "schreiben": metadata.OpenTemporary = path => new FullStream(path); break;
            default:
                metadata.ReplaceMove = (from, to, overwrite) =>
                {
                    if (fault == "sichern" && Is(to, ".bak")) throw new IOException(NoSpace);
                    if (fault == "halb gesichert" && Is(to, ".bak")) { File.Copy(from, to); throw new IOException("Geraetefehler"); }
                    if (Is(from, ".tmp")) throw new IOException(NoSpace);
                    if (fault == "nicht zurueck" && Is(from, ".bak")) throw new IOException("Geraetefehler");
                    File.Move(from, to, overwrite);
                };
                break;
        }
    }

    private void Repair()
    {
        accounts.MetadataFiles.OpenTemporary = null;
        accounts.MetadataFiles.ReplaceMove = File.Move;
    }
}
