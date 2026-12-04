using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>
/// Ladybird V8, Review P1: <c>run</c> gibt dem Programm Schreibzugriff auf den ganzen Unterbaum des Shellverzeichnisses. Die
/// Prozesswurzel braucht deshalb Schreib- und Verwaltungsrecht; fremde Homes, die Verwaltungswurzel und Systempfade sind gesperrt.
/// </summary>
[TestClass]
public sealed class ProcessRootAccessTests
{
    [TestMethod]
    public void ForeignHomeReadableByAllIsNoProcessRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string home = Path.Combine(root, "home");
        string alice = Path.Combine(home, "alice");
        Directory.CreateDirectory(alice);
        try
        {
            var access = NewAccess(root);
            access.Assign(home, "0");
            access.Grant(home, "*", FilePermission.Read);
            access.Assign(alice, "1");
            // Wie /data/home: Lesen für alle, damit cd gelingt; das darf kein Schreibzugriff für run werden.
            access.Grant(alice, "*", FilePermission.Read);
            var bob = new FileService(root, access: access, session: new UserSession("2", "bob", false, root));

            Assert.IsTrue(bob.ChangeDirectory(alice).IsOK(), "Vorbedingung: cd prüft nur Lesen.");
            ResultErr denied = bob.AuthorizeProcessRoot(alice);
            Assert.IsFalse(denied.IsOK());
            StringAssert.Contains(denied.Message, "ProcessRootDenied");

            access.Grant(alice, "2", FilePermission.Write);
            Assert.IsFalse(bob.AuthorizeProcessRoot(alice).IsOK(), "Schreibfreigabe ohne Eigentum ist kein Verwaltungsrecht.");

            var owner = new FileService(alice, access: access, session: new UserSession("1", "alice", false, alice));
            Assert.IsTrue(owner.AuthorizeProcessRoot(alice).IsOK(), owner.AuthorizeProcessRoot(alice).Message);
            var admin = new FileService(root, access: access, session: new UserSession("0", "admin", true, root));
            Assert.IsTrue(admin.AuthorizeProcessRoot(alice).IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ForeignEntryBelowOwnRootBlocksIt()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string alice = Path.Combine(root, "alice");
        string sub = Path.Combine(alice, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "bob.txt"), "b");
        File.WriteAllText(Path.Combine(sub, "unzugeordnet.txt"), "x");
        try
        {
            var access = NewAccess(root);
            access.Assign(alice, "1");
            access.Assign(sub, "1");
            var files = new FileService(alice, access: access, session: new UserSession("1", "alice", false, alice));
            Assert.IsTrue(files.AuthorizeProcessRoot(alice).IsOK(), "Einträge ohne Zuordnung (frühere Läufe) bleiben erlaubt.");

            access.Assign(Path.Combine(sub, "bob.txt"), "2");
            ResultErr denied = files.AuthorizeProcessRoot(alice);
            Assert.IsFalse(denied.IsOK());
            StringAssert.Contains(denied.Message, "bob.txt");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ManagedRootAndLegacySystemDataAreNoProcessRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string apps = Path.Combine(root, ".zehos-apps");
        Directory.CreateDirectory(Path.Combine(apps, "spiel"));
        try
        {
            var access = NewAccess(root);
            // .zehos-Namen sind schon keine verwalteten Pfade (keine Zuordnung möglich); die Sperre gilt trotzdem für Administratoren.
            var admin = new FileService(root, access: access, session: new UserSession("0", "admin", true, root));
            Assert.IsFalse(admin.AuthorizeProcessRoot(root).IsOK(), "Die Verwaltungswurzel (/data) ist nie Prozesswurzel.");
            Assert.IsFalse(admin.AuthorizeProcessRoot(apps).IsOK());
            Assert.IsFalse(admin.AuthorizeProcessRoot(Path.Combine(apps, "spiel")).IsOK());
            Assert.IsFalse(new FileService(root, access: access, session: new UserSession()).AuthorizeProcessRoot(apps).IsOK(),
                "Ohne Anmeldung gibt es keine Prozesswurzel.");
            Assert.IsFalse(new FileService(root).AuthorizeProcessRoot(apps).IsOK(), "Ohne Rechteverwaltung gibt es keine Prozesswurzel.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void RootProfileSystemDirectoriesAreNoProcessRoot()
    {
        // Root-Profil: Verwaltungswurzel ist das Dateisystem selbst. Abgelehnt wird vor jedem Zugriff auf die Platte.
        // Wurzel des Hostlaufwerks statt "/": Unter Windows ist "/" kein voll qualifizierter Pfad, ResolvePath scheiterte dort
        // schon an Path.GetFullPath (Muster wie SystemDataPathTests); im Kernel ist die Wurzel "/".
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        var access = new FileAccessControl(root, StringComparison.Ordinal);
        access.Initialize();
        var admin = new FileService(root, access: access, session: new UserSession("0", "admin", true, Path.Combine(root, "root")));
        foreach (string relative in new[] { "", "etc", "etc/zehos", "etc/ssl", "var/lib", "var/lib/zehos/apps", "boot/efi" })
        {
            string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            ResultErr result = admin.AuthorizeProcessRoot(path);
            Assert.IsFalse(result.IsOK(), path);
            StringAssert.Contains(result.Message, "ProcessRootDenied", path);
        }
    }

    [TestMethod]
    public void EntriesLeftByARunBecomeVisibleToTheOwnerAfterAdoption()
    {
        // Review #862, Befund 21: Ein Paketlauf schreibt in ~/Downloads an der Rechteverwaltung vorbei. Ohne Zuordnung zeigte der
        // Dateidienst die Dateien nicht, und der Benutzer konnte sie weder öffnen noch löschen.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string alice = Path.Combine(root, "alice");
        string downloads = Path.Combine(alice, "Downloads");
        string sub = Path.Combine(downloads, "bilder");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(downloads, "datei.pdf"), "pdf");
        File.WriteAllText(Path.Combine(sub, "foto.png"), "png");
        File.WriteAllText(Path.Combine(downloads, ".zehos-fremd"), "x");
        Directory.CreateDirectory(Path.Combine(downloads, ".zehos-ordner"));
        File.WriteAllText(Path.Combine(downloads, ".zehos-ordner", "kind.txt"), "k");
        try
        {
            var access = NewAccess(root);
            int saved = 0;
            access.Persist = () => { saved++; return ResultErr.CreateSuccess(); };
            access.Assign(alice, "1");
            access.Assign(downloads, "1");
            var files = new FileService(alice, access: access, session: new UserSession("1", "alice", false, alice));
            Assert.AreEqual(0, files.ListDirectory(downloads).Value!.Length, "Vorbedingung: ohne Zuordnung unsichtbar.");

            Assert.IsTrue(files.AuthorizeProcessRoot(downloads).IsOK());
            Assert.AreEqual(0, files.ListDirectory(downloads).Value!.Length, "Die bloße Prüfung ordnet nichts zu.");

            Assert.IsTrue(files.AuthorizeProcessRoot(downloads, out int adopted).IsOK());
            Assert.AreEqual(3, adopted, "Ordner, Datei darin und Datei daneben");
            Assert.AreEqual(1, saved, "einmal gespeichert, nicht je Eintrag");
            Assert.AreEqual(2, files.ListDirectory(downloads).Value!.Length);
            Assert.AreEqual(1, files.ListDirectory(sub).Value!.Length);
            Assert.IsTrue(access.IsOwner(Path.Combine(sub, "foto.png"), "1"));
            Assert.IsFalse(access.Contains(Path.Combine(downloads, ".zehos-fremd")), "Systemnamen bleiben ohne Zuordnung.");
            Assert.IsFalse(access.Contains(Path.Combine(downloads, ".zehos-ordner")));
            Assert.IsFalse(access.Contains(Path.Combine(downloads, ".zehos-ordner", "kind.txt")), "auch nichts unter einem Systemordner");
            Assert.IsTrue(files.DeleteFile(Path.Combine(downloads, "datei.pdf")).IsOK(), "Der Benutzer kann aufräumen.");

            int before = saved; // das Löschen hat die Rechte selbst gespeichert
            Assert.IsTrue(files.AuthorizeProcessRoot(downloads, out adopted).IsOK());
            Assert.AreEqual(0, adopted, "nichts Neues");
            Assert.AreEqual(before, saved, "ohne neue Zuordnung wird nicht gespeichert");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void AdoptionAssignsOnlyToTheOwnerOfTheRootAndNeverWhenTheCheckFails()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string alice = Path.Combine(root, "alice");
        string downloads = Path.Combine(alice, "Downloads");
        Directory.CreateDirectory(downloads);
        File.WriteAllText(Path.Combine(downloads, "neu.txt"), "n");
        File.WriteAllText(Path.Combine(downloads, "bob.txt"), "b");
        try
        {
            var access = NewAccess(root);
            access.Assign(alice, "1");
            access.Assign(downloads, "1");

            // Ein Administrator darf die Wurzel verwalten, bekommt aber nicht die Dateien des anderen Kontos.
            var admin = new FileService(root, access: access, session: new UserSession("0", "admin", true, root));
            Assert.IsTrue(admin.AuthorizeProcessRoot(downloads, out int adopted).IsOK());
            Assert.AreEqual(0, adopted);
            Assert.IsFalse(access.Contains(Path.Combine(downloads, "neu.txt")));

            // Ein fremder Eintrag sperrt die Wurzel; dann wird auch daneben nichts zugeordnet.
            access.Assign(Path.Combine(downloads, "bob.txt"), "2");
            var owner = new FileService(alice, access: access, session: new UserSession("1", "alice", false, alice));
            Assert.IsFalse(owner.AuthorizeProcessRoot(downloads, out adopted).IsOK());
            Assert.AreEqual(0, adopted);
            Assert.IsFalse(access.Contains(Path.Combine(downloads, "neu.txt")));

            // Volle Rechtedatei: Die Wurzel bleibt erlaubt, die Zuordnung wird zurückgenommen.
            access.Assign(Path.Combine(downloads, "bob.txt"), "1");
            access.Persist = () => ResultErr.CreateFailure(ResultCode.Failure, FileAccessControl.FullMessage);
            Assert.IsTrue(owner.AuthorizeProcessRoot(downloads, out adopted).IsOK(), "Die Prüfung selbst ist bestanden.");
            Assert.AreEqual(-1, adopted, "gefunden, aber nicht gespeichert");
            Assert.IsFalse(access.Contains(Path.Combine(downloads, "neu.txt")), "nicht gespeichert, also nicht zugeordnet");
            Assert.IsTrue(access.IsReady, "volle Rechtedatei sperrt nicht");

            // Jeder andere Speicherfehler (etwa volle Platte, die das Programm selbst gefüllt hat) nimmt ebenfalls nur zurück: Ein
            // Programm darf die Rechteverwaltung aller Konten nicht sperren können.
            access.Persist = () => ResultErr.CreateFailure(ResultCode.Failure, "cause='DiskFull' message='Kein Platz.'");
            Assert.IsTrue(owner.AuthorizeProcessRoot(downloads, out adopted).IsOK());
            Assert.AreEqual(-1, adopted);
            Assert.IsFalse(access.Contains(Path.Combine(downloads, "neu.txt")));
            Assert.IsTrue(access.IsReady, "Schreibfehler beim Zuordnen sperrt nicht");
            Assert.IsTrue(access.IsOwner(Path.Combine(downloads, "bob.txt"), "1"), "vorhandene Zuordnungen bleiben");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void AdoptionIsCappedPerCallAndSkipsFoldersOfOtherAccounts()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string alice = Path.Combine(root, "alice");
        string downloads = Path.Combine(alice, "Downloads");
        string shared = Path.Combine(downloads, "von-admin");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "darin.txt"), "x");
        for (int i = 0; i < FileService.MaximumAdoptedEntries + 20; i++) File.WriteAllText(Path.Combine(downloads, "d" + i + ".bin"), "x");
        try
        {
            var access = NewAccess(root);
            access.Assign(alice, "0");
            access.Assign(downloads, "0");
            access.Assign(shared, "1"); // gehört einem anderen Konto, der Administrator darf ihn verwalten
            var admin = new FileService(root, access: access, session: new UserSession("0", "admin", true, root));

            Assert.IsTrue(admin.AuthorizeProcessRoot(downloads, out int adopted).IsOK());
            Assert.AreEqual(FileService.MaximumAdoptedEntries, adopted, "je Aufruf begrenzt, damit ein Lauf die Rechtedatei nicht füllt");
            Assert.IsFalse(access.Contains(Path.Combine(shared, "darin.txt")), "nichts unter dem Ordner eines anderen Kontos");

            Assert.IsTrue(admin.AuthorizeProcessRoot(downloads, out adopted).IsOK());
            Assert.AreEqual(20, adopted, "der Rest folgt beim nächsten Aufruf");
            Assert.IsFalse(access.Contains(Path.Combine(shared, "darin.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    // Review #862, Befund 6: Alice teilt eine Datei in Downloads mit Bob; ein Programm entfernt oder ersetzt sie.
    private static (string Root, string Downloads, FileAccessControl Access, FileService Alice) SharedDownloads(params string[] files)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string alice = Path.Combine(root, "home", "alice");
        string downloads = Path.Combine(alice, "Downloads");
        Directory.CreateDirectory(downloads);
        var access = NewAccess(root);
        foreach (string parent in new[] { Path.Combine(root, "home"), alice, downloads })
        {
            access.Assign(parent, "1");
            access.Grant(parent, "*", FilePermission.Read); // damit Bob bis zur Datei durchkommt; Prüfung hängt an der Datei selbst
        }

        foreach (string name in files)
        {
            string path = Path.Combine(downloads, name);
            File.WriteAllText(path, "x");
            access.Assign(path, "1");
            access.Grant(path, "2", FilePermission.Read);
        }

        return (root, downloads, access, new FileService(root, access: access, session: new UserSession("1", "alice", false, alice)));
    }

    [TestMethod]
    public void RemovedNameLosesItsEntryAndReplacedNameLosesItsGrants()
    {
        (string root, string downloads, FileAccessControl access, FileService alice) = SharedDownloads("weg.txt", "neu.txt", "bleibt.txt");
        try
        {
            File.Delete(Path.Combine(downloads, "weg.txt"));
            File.WriteAllText(Path.Combine(downloads, "neu.txt"), "anderer Inhalt");
            Assert.IsTrue(alice.ResetProcessRootNames(downloads, new[] { "weg.txt", "neu.txt", "ohne-eintrag" }, false, out int reset).IsOK());
            Assert.AreEqual(2, reset);
            Assert.IsFalse(access.Contains(Path.Combine(downloads, "weg.txt")));
            Assert.IsTrue(access.IsOwner(Path.Combine(downloads, "neu.txt"), "1"));
            Assert.IsFalse(access.Check(new UserSession("2", "bob", false, root), Path.Combine(downloads, "neu.txt"), FilePermission.Read).IsOK(), "die alte Freigabe gilt nicht für den neuen Inhalt");
            Assert.IsTrue(access.Check(new UserSession("2", "bob", false, root), Path.Combine(downloads, "bleibt.txt"), FilePermission.Read).IsOK(), "andere Einträge bleiben");
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class WriteLease : IDisposable
    {
        public void Dispose() { }
    }

    [TestMethod]
    public void ResetChangesNothingWhileTheDataDriveIsBlockedForWriting()
    {
        // Gegenreview zu Befund 6 (P2): Wie die Zuordnung ändert das Zurücksetzen die Rechtedatei nur mit dem Schreibrecht auf /data.
        // Während Aushängen oder Migration bleibt alles, wie es ist, und der Aufrufer bekommt den Fehler.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string home = Path.Combine(root, "alice");
        string downloads = Path.Combine(home, "Downloads");
        string shared = Path.Combine(downloads, "a.txt");
        Directory.CreateDirectory(downloads);
        File.WriteAllText(shared, "neu");
        bool blocked = false;
        int saved = 0;
        try
        {
            var access = new FileAccessControl(root, StringComparison.Ordinal, null, () => blocked ? null : new WriteLease());
            access.Initialize();
            access.Persist = () => { saved++; return ResultErr.CreateSuccess(); };
            access.Assign(root, "0");
            access.Grant(root, "*", FilePermission.Read);
            access.Assign(home, "1");
            access.Grant(home, "*", FilePermission.Read);
            access.Assign(downloads, "1");
            access.Grant(downloads, "*", FilePermission.Read);
            access.Assign(shared, "1");
            access.Grant(shared, "2", FilePermission.Read);
            var alice = new FileService(root, access: access, session: new UserSession("1", "alice", false, home));
            var bob = new UserSession("2", "bob", false, root);

            blocked = true;
            Assert.IsFalse(alice.ResetProcessRootNames(downloads, new[] { "a.txt" }, false, out int reset).IsOK());
            Assert.AreEqual(0, reset);
            Assert.AreEqual(0, saved, "nichts gespeichert");
            Assert.IsTrue(access.Check(bob, shared, FilePermission.Read).IsOK(), "nichts geändert, solange /data gesperrt ist");

            blocked = false;
            Assert.IsTrue(alice.ResetProcessRootNames(downloads, new[] { "a.txt" }, false, out reset).IsOK());
            Assert.AreEqual(1, reset);
            Assert.AreEqual(1, saved);
            Assert.IsFalse(access.Check(bob, shared, FilePermission.Read).IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void UntouchedEntryKeepsItsGrant()
    {
        (string root, string downloads, FileAccessControl access, FileService alice) = SharedDownloads("a.txt", "b.txt");
        try
        {
            Assert.IsTrue(alice.ResetProcessRootNames(downloads, new[] { "a.txt" }, false, out int reset).IsOK());
            Assert.AreEqual(1, reset);
            Assert.IsTrue(access.Check(new UserSession("2", "bob", false, root), Path.Combine(downloads, "b.txt"), FilePermission.Read).IsOK(), "b.txt ist unberührt");
            Assert.IsFalse(access.Check(new UserSession("2", "bob", false, root), Path.Combine(downloads, "a.txt"), FilePermission.Read).IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void RemovedFolderTakesEntriesBelowItAndCaseDoesNotMatterOnFat()
    {
        (string root, string downloads, FileAccessControl access, FileService alice) = SharedDownloads("Ordner.txt");
        try
        {
            string folder = Path.Combine(downloads, "Ordner");
            Directory.CreateDirectory(folder);
            access.Assign(folder, "1");
            access.Assign(Path.Combine(folder, "darin.txt"), "1"); // Datei fehlt längst: Ordner wurde ersetzt
            Assert.IsTrue(alice.ResetProcessRootNames(downloads, new[] { "ordner" }, false, out int reset).IsOK());
            Assert.AreEqual(2, reset, "Ordner (anderer Schreibweise) und der Eintrag darunter");
            Assert.IsFalse(access.Contains(Path.Combine(folder, "darin.txt")));
            Assert.IsTrue(access.Contains(Path.Combine(downloads, "Ordner.txt")), "Namensanfang ist kein Oberordner");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void OverflowResetsEverythingBelowTheFolderButNothingOutside()
    {
        (string root, string downloads, FileAccessControl access, FileService alice) = SharedDownloads("a.txt", "b.txt");
        try
        {
            string outside = Path.Combine(root, "home", "alice", "anders.txt");
            File.WriteAllText(outside, "x");
            access.Assign(outside, "1");
            access.Grant(outside, "2", FilePermission.Read);
            Assert.IsTrue(alice.ResetProcessRootNames(downloads, Array.Empty<string>(), true, out int reset).IsOK());
            Assert.AreEqual(2, reset);
            var bob = new UserSession("2", "bob", false, root);
            Assert.IsFalse(access.Check(bob, Path.Combine(downloads, "a.txt"), FilePermission.Read).IsOK());
            Assert.IsFalse(access.Check(bob, Path.Combine(downloads, "b.txt"), FilePermission.Read).IsOK());
            Assert.IsTrue(access.Contains(downloads), "der Ordner selbst bleibt");
            Assert.IsTrue(access.Check(bob, outside, FilePermission.Read).IsOK(), "außerhalb unverändert");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void NonOwnerSessionResetsNothing()
    {
        (string root, string downloads, FileAccessControl access, FileService alice) = SharedDownloads("a.txt");
        try
        {
            var admin = new FileService(root, access: access, session: new UserSession("0", "admin", true, root));
            Assert.IsTrue(admin.ResetProcessRootNames(downloads, new[] { "a.txt" }, true, out int reset).IsOK());
            Assert.AreEqual(0, reset);
            Assert.IsTrue(access.Check(new UserSession("2", "bob", false, root), Path.Combine(downloads, "a.txt"), FilePermission.Read).IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void FailedSaveKeepsTheStricterMemoryStateAndReportsIt()
    {
        (string root, string downloads, FileAccessControl access, FileService alice) = SharedDownloads("a.txt");
        try
        {
            access.PersistAdopted = () => ResultErr.CreateFailure(ResultCode.Failure, "Platte voll");
            ResultErr result = alice.ResetProcessRootNames(downloads, new[] { "a.txt" }, false, out int reset);
            Assert.IsFalse(result.IsOK());
            Assert.AreEqual(1, reset);
            Assert.IsFalse(access.Check(new UserSession("2", "bob", false, root), Path.Combine(downloads, "a.txt"), FilePermission.Read).IsOK(), "keine Rücknahme: die alte Freigabe bleibt weg");
            Assert.IsTrue(access.IsReady, "Verwaltung bleibt offen");
        }
        finally { Directory.Delete(root, true); }
    }

    private static FileAccessControl NewAccess(string root)
    {
        var access = new FileAccessControl(root);
        access.Initialize();
        access.Assign(root, "0");
        access.Grant(root, "*", FilePermission.Read);
        access.Persist = ResultErr.CreateSuccess;
        return access;
    }
}
