using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class AccountServiceTests
{
    [TestMethod]
    public void UserCreationDoesNotAdoptExistingHomesAndRecoveryPreservesOversizedMetadata()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));
            var admin = accounts.CreateSession();
            Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
            string home = Path.Combine(root, "home", "existing");
            Directory.CreateDirectory(home);
            Assert.IsFalse(accounts.PrepareCreateUser(admin, "existing", false, "user-password-123")().IsOK());
            Assert.IsFalse(accounts.Access.Contains(home));
            string corrupt = new('x', 70000);
            File.WriteAllText(Path.Combine(root, ".zehos-security.db"), corrupt);
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsTrue(accounts.PrepareRecovery(admin, "rescued", "admin-password-456")().IsOK());
            string[] backups = Directory.GetFiles(root, ".zehos-security-recovery-*");
            Assert.AreEqual(1, backups.Length);
            Assert.AreEqual(corrupt, File.ReadAllText(backups[0]));
            Assert.IsTrue(accounts.Load().IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void FreeCharacters_WiredToStoredMetadata()
    {
        // Review F1: CopyTree prueft den Platz nur, wenn der AccountService den Haken setzt; bei null entfiele die Pruefung still.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));
            var admin = accounts.CreateSession();
            Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
            string metadata = Path.Combine(root, AccountService.MetadataFile);
            Assert.IsNotNull(accounts.Access.FreeCharacters);
            Assert.AreEqual(1024 * 1024 - File.ReadAllText(metadata).Length, accounts.Access.FreeCharacters!());

            int before = accounts.Access.FreeCharacters!();
            var files = new FileService(root, access: accounts.Access, session: admin);
            Assert.IsTrue(files.CreateDirectory("neu").IsOK());
            Assert.AreEqual(1024 * 1024 - File.ReadAllText(metadata).Length, accounts.Access.FreeCharacters!());
            Assert.IsTrue(accounts.Access.FreeCharacters!() < before, "Jeder neue Eintrag belegt Platz.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void MissingAccountFile_OffersSetupOnlyWhenNotBlockedByDiskSelection()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));

            accounts.IsDataMounted = () => true;
            accounts.SetupWindowOpen = true;
            accounts.SetupBlockedReason = "cause='AmbiguousDataDisk'";
            var blocked = accounts.Load();
            Assert.IsFalse(blocked.IsOK());
            Assert.IsFalse(accounts.NeedsSetup, "kein Konto auf einem falsch gewaehlten Laufwerk");
            StringAssert.Contains(blocked.Message, "AmbiguousDataDisk");
            Assert.IsFalse(accounts.SetupWork(accounts.CreateSession(), "admin", "admin-password-123")()().IsOK());

            accounts.SetupBlockedReason = null;
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsTrue(accounts.NeedsSetup, "ohne Sperre bleibt die Ersteinrichtung wie bisher");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SecurityDirectory_HoldsAccountFilesOutsideRoot()
    {
        // Etappe 4.3, Root-Profil: Konten unter /etc/zehos, Verwaltungswurzel / (Spec Etappe 4, Abschnitt 1).
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string security = Path.Combine(root, "etc", "zehos");
        Directory.CreateDirectory(security);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)), StringComparison.Ordinal, null,
                securityDirectory: security)
            {
                IsDataMounted = () => true,
                SetupWindowOpen = true,
            };
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsTrue(accounts.NeedsSetup);
            int saved = 0;
            accounts.Saved = () => saved++;
            Assert.IsTrue(accounts.SetupWork(accounts.CreateSession(), "admin", "admin-password-123")()().IsOK());
            Assert.IsTrue(saved > 0, "Saved nach erfolgreichem Speichern (Root-Marker ready)");
            Assert.IsTrue(File.Exists(Path.Combine(security, AccountService.MetadataFile)));
            Assert.IsFalse(File.Exists(Path.Combine(root, AccountService.MetadataFile)));

            var reloaded = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)), StringComparison.Ordinal, null,
                securityDirectory: security);
            Assert.IsTrue(reloaded.Load().IsOK(), "Konten aus dem Sicherheitsverzeichnis geladen");
        }
        finally { Directory.Delete(root, true); }
    }

    [DataTestMethod]
    [DataRow(true, true, false, true)]
    [DataRow(false, true, false, false)]
    [DataRow(true, false, false, false)]
    [DataRow(true, true, true, false)]
    [DataRow(false, false, false, false)]
    public void MaySetUp_NeedsMountedBootAndNoAccountsFile(bool mounted, bool atBoot, bool hasAccountsFile, bool expected)
    {
        Assert.AreEqual(expected, AccountService.MaySetUp(mounted, atBoot, hasAccountsFile));
    }

    [TestMethod]
    public void MissingAccountFile_DefaultsNeverOfferSetup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));

            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsFalse(accounts.NeedsSetup, "ohne ausdrueckliches Bootfenster und eingebundenes /data nie eine Ersteinrichtung");
            accounts.SetupWindowOpen = true;
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsFalse(accounts.NeedsSetup, "auch im Bootfenster gilt /data ohne ausdrueckliche Angabe als nicht eingebunden");
            accounts.SetupWindowOpen = false;
            accounts.IsDataMounted = () => true;
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsFalse(accounts.NeedsSetup, "nur das geoeffnete Bootfenster erlaubt sie");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void MissingAccountFile_NoSetupWhenDataNotMountedOrAfterBoot()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));
            bool mounted = false;
            accounts.IsDataMounted = () => mounted;
            accounts.SetupWindowOpen = true;

            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsFalse(accounts.NeedsSetup, "ohne eingebundenes /data keine Ersteinrichtung, auch wenn die Datei 'fehlt'");

            mounted = true;
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsTrue(accounts.NeedsSetup, "beim Boot mit eingebundenem /data bleibt die Ersteinrichtung moeglich");

            accounts.SetupWindowOpen = false;
            var afterBoot = accounts.Load();
            Assert.IsFalse(afterBoot.IsOK());
            Assert.IsFalse(accounts.NeedsSetup, "im laufenden Betrieb gesperrt statt eingerichtet");
            StringAssert.Contains(afterBoot.Message, "nur beim Boot");
            Assert.IsFalse(accounts.SetupWork(accounts.CreateSession(), "admin", "admin-password-123")()().IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void AccountsPermissionsAndIdsPersistAndCorruptionLocksEverySession()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));
            var admin = accounts.CreateSession();
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
            Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, "alice-password-123")().IsOK());
            Assert.IsTrue(accounts.PrepareCreateUser(admin, "bob", false, "bob-password-123")().IsOK());
            var alice = accounts.CreateSession();
            var bob = accounts.CreateSession();
            Assert.IsTrue(accounts.PrepareLogin(alice, "alice", "alice-password-123")().IsOK());
            Assert.IsTrue(accounts.PrepareLogin(bob, "bob", "bob-password-123")().IsOK());
            string aliceId = alice.UserId!;
            var pendingLogin = accounts.PrepareLogin(alice, "alice", "alice-password-123");
            Assert.IsTrue(accounts.Load().IsOK());
            Assert.IsFalse(pendingLogin().IsOK(), "Ein vor dem Neuladen vorbereitetes Login darf Sitzungen nicht wiederbeleben.");
            Assert.IsNull(alice.UserId);
            Assert.IsTrue(accounts.PrepareLogin(alice, "alice", "alice-password-123")().IsOK());
            Assert.IsTrue(accounts.PrepareLogin(bob, "bob", "bob-password-123")().IsOK());
            Assert.IsTrue(accounts.PrepareLogin(admin, "admin", "admin-password-123")().IsOK());
            var files = new FileService(alice.HomeDirectory!, access: accounts.Access, session: alice);
            Assert.IsTrue(files.WriteText("hello.txt", "hello").IsOK());
            string path = Path.Combine(alice.HomeDirectory!, "hello.txt");
            Assert.IsTrue(accounts.Grant(alice, path, "bob", FilePermission.Read).IsOK());
            Assert.IsTrue(accounts.Grant(admin, alice.HomeDirectory!, "bob", FilePermission.Read).IsOK());
            Assert.IsFalse(accounts.PrepareCreateUser(alice, "evil", true, "evil-password-123")().IsOK());
            var rebooted = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));
            Assert.IsTrue(rebooted.Load().IsOK());
            var restored = rebooted.CreateSession();
            Assert.IsTrue(rebooted.PrepareLogin(restored, "alice", "alice-password-123")().IsOK());
            Assert.AreEqual(aliceId, restored.UserId);
            Assert.IsTrue(rebooted.Access.Check(bob, path, FilePermission.Read).IsOK());
            Assert.IsFalse(rebooted.Access.Check(bob, path, FilePermission.Write).IsOK());
            File.WriteAllText(Path.Combine(root, ".zehos-security.db"), "corrupt");
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsNull(admin.UserId);
            Assert.IsNull(alice.UserId);
            Assert.IsFalse(files.ReadText("hello.txt").IsOK());
            Assert.IsFalse(accounts.PrepareLogin(bob, "bob", "bob-password-123")().IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void AdoptionAfterARunDoesNotLockAccountsWhenTheRightsFileCannotBeWritten()
    {
        // Review #862, Befund 21 (Gegenreview): Die Zuordnung der Dateien eines Programmlaufs speichert die Rechtedatei. Scheitert das
        // Schreiben (etwa weil das Programm die Platte gefuellt hat), sperrte Save alle Konten bis zum Neustart. Der Test geht durch
        // das echte Save, nicht durch einen Ersatz fuer Persist.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        bool fail = false;
        Func<string, bool, ResultErr> guard = (path, _) => fail && path.Contains(".zehos-security", StringComparison.Ordinal)
            ? ResultErr.CreateFailure(ResultCode.Failure, "cause='DiskFull' message='Kein Platz.'")
            : ResultErr.CreateSuccess();
        try
        {
            var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)), StringComparison.Ordinal, guard);
            var admin = accounts.CreateSession();
            Assert.IsFalse(accounts.Load().IsOK());
            Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
            Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, "alice-password-123")().IsOK());
            var alice = accounts.CreateSession();
            Assert.IsTrue(accounts.PrepareLogin(alice, "alice", "alice-password-123")().IsOK());
            var files = new FileService(alice.HomeDirectory!, access: accounts.Access, session: alice);
            string downloads = Path.Combine(alice.HomeDirectory!, "Downloads");
            Assert.IsTrue(files.CreateDirectory(downloads).IsOK());
            string left = Path.Combine(downloads, "vom-programm.bin");
            File.WriteAllText(left, "x"); // wie ein Paketlauf: an der Rechteverwaltung vorbei

            fail = true;
            Assert.IsTrue(files.AuthorizeProcessRoot(downloads, out int adopted).IsOK());
            Assert.AreEqual(-1, adopted, "gefunden, aber nicht speicherbar");
            Assert.IsTrue(accounts.IsReady, "ein Schreibfehler bei der Zuordnung sperrt die Konten nicht");
            Assert.IsNotNull(alice.UserId, "die Sitzung bleibt angemeldet");
            Assert.IsFalse(accounts.Access.Contains(left), "die neue Zuordnung ist zurueckgenommen");
            Assert.IsTrue(files.ListDirectory(alice.HomeDirectory!).IsOK(), "der Dateidienst arbeitet weiter");

            fail = false;
            Assert.IsTrue(files.AuthorizeProcessRoot(downloads, out adopted).IsOK());
            Assert.AreEqual(1, adopted);
            var rebooted = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)), StringComparison.Ordinal, null);
            Assert.IsTrue(rebooted.Load().IsOK());
            Assert.IsTrue(rebooted.Access.Contains(left), "nach dem zweiten Versuch gespeichert");
        }
        finally { Directory.Delete(root, true); }
    }

    // Review #862, Befund 4: Konten mit einer Datei, die ein Programmlauf ohne Rechteeintrag hinterliess.
    private static (AccountService Accounts, FileService Files, string Downloads, string Left) PrepareAdoption(string root)
    {
        var accounts = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)), StringComparison.Ordinal, null);
        var admin = accounts.CreateSession();
        Assert.IsFalse(accounts.Load().IsOK());
        Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, "alice-password-123")().IsOK());
        var alice = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareLogin(alice, "alice", "alice-password-123")().IsOK());
        var files = new FileService(alice.HomeDirectory!, access: accounts.Access, session: alice);
        string downloads = Path.Combine(alice.HomeDirectory!, "Downloads");
        Assert.IsTrue(files.CreateDirectory(downloads).IsOK());
        string left = Path.Combine(downloads, "vom-programm.bin");
        File.WriteAllText(left, "x");
        return (accounts, files, downloads, left);
    }

    [TestMethod]
    public void AdoptionKeepsTheAssignmentWhenOnlyTheBackupCannotBeDeleted()
    {
        // Review #862, Befund 4: Die neue Rechtedatei ist schon aktiv, nur das Loeschen der Sicherung scheitert. Vorher nahm die
        // Zuordnung ihre Eintraege im Speicher zurueck, waehrend die Platte sie schon enthielt (nach dem Neustart wieder da).
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var (accounts, files, downloads, left) = PrepareAdoption(root);
            accounts.MetadataFiles.ReplaceDelete = path =>
            {
                if (path.EndsWith(".bak", StringComparison.Ordinal)) throw new IOException("Sicherung nicht loeschbar");
                File.Delete(path);
            };

            Assert.IsTrue(files.AuthorizeProcessRoot(downloads, out int adopted).IsOK());
            Assert.AreEqual(1, adopted, "die gespeicherte Zuordnung gilt");
            Assert.IsTrue(accounts.IsReady);
            Assert.IsTrue(accounts.Access.Contains(left), "Speicher wie Platte");
            var rebooted = new AccountService(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)), StringComparison.Ordinal, null);
            Assert.IsTrue(rebooted.Load().IsOK());
            Assert.IsTrue(rebooted.Access.Contains(left));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void AdoptionLocksAccountsWhenTheRightsFileCannotBeRestored()
    {
        // Review #862, Befund 4: Austausch und Wiederherstellung scheitern, die Kontendatei fehlt am Ziel. Die Verwaltung darf dann
        // nicht offen bleiben, als waere der Altstand gespeichert.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var (accounts, files, downloads, left) = PrepareAdoption(root);
            accounts.MetadataFiles.ReplaceMove = (source, destination, overwrite) =>
            {
                if (source.EndsWith(".tmp", StringComparison.Ordinal) || source.EndsWith(".bak", StringComparison.Ordinal))
                    throw new IOException("Umbenennung fehlgeschlagen");
                File.Move(source, destination, overwrite);
            };

            Assert.IsTrue(files.AuthorizeProcessRoot(downloads, out int adopted).IsOK());
            Assert.AreEqual(-1, adopted);
            Assert.IsFalse(accounts.IsReady, "unklarer Stand sperrt");
            Assert.IsFalse(accounts.Access.Contains(left));
        }
        finally { Directory.Delete(root, true); }
    }
}
