using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>
/// Review #862, Befund 6 (Nachreview): Ein Programm ersetzt in ~/Downloads einen freigegebenen Namen. Die Rücknahme der Freigabe gilt sofort
/// (vorgemerkt in <see cref="FileAccessControl"/>, bevor ein Leser den Ersatz sieht), nicht erst nach dem Lauf, und geht weder bei
/// übersprungenem Abschluss noch bei Speicherfehlern oder neu geladenem Stand verloren.
/// </summary>
[TestClass]
public sealed class ProcessRootRevocationTests
{
    private sealed class Setup : IDisposable
    {
        public string Root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public string Home, Downloads, Shared, Outside;
        public FileAccessControl Access;
        public FileService Alice, Bob, Admin;
        public DirectoryFileStore? Store; // nur auf Unix-Hosts: DirectoryFileStore.Open verlangt eine Wurzel mit '/'
        public int Saves;
        public string Saved = "";
        public ResultErr SaveResult = ResultErr.CreateSuccess();
        public bool WriteBlocked;
        public UserSession BobSession;

        public Setup()
        {
            Home = Path.Combine(Root, "home", "alice");
            Downloads = Path.Combine(Home, "Downloads");
            Shared = Path.Combine(Downloads, "shared.txt");
            Outside = Path.Combine(Home, "anders.txt");
            Directory.CreateDirectory(Downloads);
            Access = new FileAccessControl(Root, StringComparison.OrdinalIgnoreCase, null, () => WriteBlocked ? null : new Lease());
            Access.Initialize();
            Access.Persist = () =>
            {
                if (!SaveResult.IsOK()) return SaveResult;
                Saves++;
                Saved = Access.Serialize();
                return SaveResult;
            };
            Access.Assign(Root, "0");
            Access.Grant(Root, "*", FilePermission.Read);
            foreach (string parent in new[] { Path.Combine(Root, "home"), Home, Downloads })
            {
                Access.Assign(parent, "1");
                Access.Grant(parent, "2", FilePermission.Read); // Bob kommt bis zur Datei durch; entschieden wird an der Datei
            }

            File.WriteAllText(Shared, "oeffentlich");
            File.WriteAllText(Outside, "daneben");
            foreach (string path in new[] { Shared, Outside })
            {
                Access.Assign(path, "1");
                Access.Grant(path, "2", FilePermission.Read);
            }

            Saved = Access.Serialize();
            BobSession = new UserSession("2", "bob", false, Root);
            Alice = new FileService(Root, access: Access, session: new UserSession("1", "alice", false, Home));
            Bob = new FileService(Root, access: Access, session: BobSession);
            Admin = new FileService(Root, access: Access, session: new UserSession("0", "admin", true, Root));
            // Verdrahtung wie im Kernel (CosmosLinuxRun.MountHome, Kernel): jeder gemeldete Name geht als absoluter Pfad an Revoke.
            if (!OperatingSystem.IsWindows())
            {
                var opened = DirectoryFileStore.Open(Downloads, new HostLinuxDiskLinks(), StringComparison.OrdinalIgnoreCase);
                Assert.IsTrue(opened.IsOK(), "DirectoryFileStore.Open");
                Store = opened.Value!;
                Store.NameChanged = Report;
            }

            Saves = 0;
        }

        public bool BobReads(string path) => Bob.ReadBytes(path, 100).IsOK();
        public bool AliceReads(string path) => Alice.ReadBytes(path, 100).IsOK();

        // Meldeweg des Stores (NameChanged): jeder Name relativ zu Downloads mit '/' geht als absoluter Pfad an Revoke.
        private void Report(string name) =>
            Access.Revoke(Downloads, Downloads + Path.DirectorySeparatorChar + name.Replace('/', Path.DirectorySeparatorChar));

        private string Host(string name) => Path.Combine(Downloads, name.Replace('/', Path.DirectorySeparatorChar));

        // Änderungen des Programms: auf Unix über den echten Store (er meldet unter StorageLock), auf Windows mit System.IO
        // und derselben Meldung von Hand, damit die Rechtelogik auch dort läuft.
        public void Create(string name)
        {
            if (Store != null)
            {
                Assert.AreEqual(0L, Store.CreateFile(name, 0x180, out var file));
                file!.Close();
                return;
            }

            File.WriteAllBytes(Host(name), Array.Empty<byte>());
            Report(name);
        }

        public void Replace(string name, string content)
        {
            Create(name);
            File.WriteAllText(Host(name), content);
        }

        public void Delete(string name)
        {
            if (Store != null)
            {
                Assert.AreEqual(0L, Store.DeleteFile(name));
                return;
            }

            File.Delete(Host(name));
            Report(name);
        }

        public void Rename(string from, string to)
        {
            if (Store != null)
            {
                Assert.AreEqual(0L, Store.Rename(from, to));
                return;
            }

            File.Move(Host(from), Host(to), true);
            Report(from);
            Report(to);
        }

        public void MakeDirectory(string name)
        {
            if (Store != null)
            {
                Assert.AreEqual(0L, Store.CreateDirectory(name, 0x1ED));
                return;
            }

            Directory.CreateDirectory(Host(name));
            Report(name);
        }

        public void RemoveDirectory(string name)
        {
            if (Store != null)
            {
                Assert.AreEqual(0L, Store.DeleteDirectory(name));
                return;
            }

            Directory.Delete(Host(name));
            Report(name);
        }

        // Zweiter Zustand aus dem Gespeicherten: so sähe ein neuer Start oder ein Wiedereinhängen die Rechte.
        public FileAccessControl Reload(string text)
        {
            var other = new FileAccessControl(Root, StringComparison.OrdinalIgnoreCase);
            Assert.IsTrue(other.Restore(text).IsOK());
            return other;
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    private sealed class Lease : IDisposable
    {
        public void Dispose() { }
    }

    [TestMethod]
    public void ReplacedDownloadIsDeniedToOthersImmediatelyWithoutAnyProcessingStep()
    {
        using var s = new Setup();
        Assert.IsTrue(s.BobReads(s.Shared), "Vorbedingung: die Freigabe gilt");
        s.Delete("shared.txt");
        s.Replace("shared.txt", "privat");

        Assert.IsFalse(s.BobReads(s.Shared), "Bob darf den Ersatz nicht lesen, obwohl nichts verarbeitet wurde");
        Assert.IsTrue(s.AliceReads(s.Shared), "der Eigentümer behält den Zugriff");
        Assert.IsTrue(s.Admin.ReadBytes(s.Shared, 100).IsOK(), "Administratoren auch");
        CollectionAssert.DoesNotContain(s.Bob.ListEntries(s.Downloads).Value!, s.Shared, "auch die Liste zeigt ihn Bob nicht");
        CollectionAssert.Contains(s.Alice.ListEntries(s.Downloads).Value!, s.Shared);
        Assert.IsTrue(s.BobReads(s.Outside), "ein Pfad außerhalb der Wurzel bleibt freigegeben");
    }

    [TestMethod]
    public void SkippedCompletionStepNeitherLosesNorReopensTheRevocation()
    {
        using var s = new Setup();
        string old = s.Access.Serialize(); // enthält Bobs Freigabe
        s.Delete("shared.txt");
        s.Replace("shared.txt", "privat");

        // Kein AdoptLinuxHome (abgemeldet, /data fehlte): nur der nächste Start läuft die Zuordnung.
        Assert.IsTrue(s.Alice.AuthorizeProcessRoot(s.Downloads, out _).IsOK());
        Assert.IsFalse(s.BobReads(s.Shared), "die Zuordnung öffnet den Namen nicht wieder");

        // Aushängen und Einhängen: der alte gespeicherte Stand mit der Freigabe wird geladen.
        s.Access.Lock();
        Assert.IsTrue(s.Access.Restore(old).IsOK());
        Assert.IsFalse(s.BobReads(s.Shared), "die vorgemerkte Rücknahme überlebt das Neuladen");

        Assert.IsTrue(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(1, changed);
        Assert.IsFalse(s.Reload(s.Saved).Check(s.BobSession, s.Shared, FilePermission.Read).IsOK(), "gespeichert ohne Bobs Freigabe");
        Assert.IsFalse(s.Access.HasPendingRevocations);
        Assert.IsFalse(s.BobReads(s.Shared));
        Assert.IsTrue(s.AliceReads(s.Shared));
    }

    [TestMethod]
    public void FailedSaveKeepsPathsPendingAndDeniedAndRetriesWithoutNewChange()
    {
        using var s = new Setup();
        s.Delete("shared.txt");
        s.Replace("shared.txt", "privat");
        s.SaveResult = ResultErr.CreateFailure(ResultCode.Failure, "Platte voll");

        Assert.IsFalse(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(1, changed);
        Assert.IsTrue(s.Access.HasPendingRevocations, "bleibt vorgemerkt");
        Assert.IsTrue(s.Access.IsReady, "die Verwaltung wird nicht gesperrt");
        Assert.IsFalse(s.BobReads(s.Shared));
        // Zweiter Versuch: im Speicher ist nichts mehr zu ändern, die Platte hat aber noch die Freigabe: es muss trotzdem gespeichert werden.
        Assert.IsFalse(s.Access.ProcessPendingRevocations(out changed).IsOK());
        Assert.AreEqual(0, changed);
        Assert.AreEqual(0, s.Saves);

        s.SaveResult = ResultErr.CreateSuccess();
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out _).IsOK());
        Assert.AreEqual(1, s.Saves);
        Assert.IsFalse(s.Access.HasPendingRevocations);
        Assert.IsFalse(s.Reload(s.Saved).Check(s.BobSession, s.Shared, FilePermission.Read).IsOK());
    }

    [TestMethod]
    public void ProcessingWaitsWhileTheDriveIsBlockedOrTheRegistryNotReady()
    {
        using var s = new Setup();
        s.Delete("shared.txt");
        s.Replace("shared.txt", "privat");

        s.WriteBlocked = true;
        Assert.IsFalse(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(0, changed);
        s.WriteBlocked = false;
        string text = s.Access.Serialize();
        s.Access.Lock();
        Assert.IsFalse(s.Access.ProcessPendingRevocations(out _).IsOK());
        Assert.IsTrue(s.Access.HasPendingRevocations, "die Menge bleibt unberührt");
        Assert.IsTrue(s.Access.Restore(text).IsOK());
        Assert.IsFalse(s.BobReads(s.Shared));
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out changed).IsOK());
        Assert.AreEqual(1, changed);
    }

    [TestMethod]
    public void RenameOverSharedNameAndRenameAwayThenCreateBothRevoke()
    {
        using var s = new Setup();
        File.WriteAllText(Path.Combine(s.Downloads, "fremd.txt"), "ohne Eintrag");
        s.Rename("fremd.txt", "shared.txt"); // ersetzt das Ziel durch Umbenennen
        Assert.IsFalse(s.BobReads(s.Shared));

        using var t = new Setup();
        t.Rename("shared.txt", "weg.txt");
        t.Replace("shared.txt", "neu");
        Assert.IsFalse(t.BobReads(t.Shared), "neuer Inhalt unter dem alten Namen");
        Assert.IsFalse(t.BobReads(Path.Combine(t.Downloads, "weg.txt")), "der umbenannte Inhalt hat keinen Eintrag mehr");
        Assert.IsTrue(t.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(1, changed);
        Assert.IsTrue(t.Access.IsOwner(t.Shared, "1"));
    }

    [TestMethod]
    public void RemovedAndRecreatedDirectoryRevokesEntriesBelowIt()
    {
        using var s = new Setup();
        string sub = Path.Combine(s.Downloads, "sub");
        string inner = Path.Combine(sub, "f.txt");
        Directory.CreateDirectory(sub);
        File.WriteAllText(inner, "alt");
        foreach (string path in new[] { sub, inner })
        {
            s.Access.Assign(path, "1");
            s.Access.Grant(path, "2", FilePermission.Read);
        }

        Assert.IsTrue(s.BobReads(inner));
        s.Delete("sub/f.txt");
        s.RemoveDirectory("sub");
        s.MakeDirectory("sub");
        s.Create("sub/f.txt");
        Assert.IsFalse(s.BobReads(inner), "der Oberordner ist vorgemerkt");

        Assert.IsTrue(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(2, changed, "Ordner und Datei darunter");
        Assert.IsTrue(s.Access.IsOwner(inner, "1"));
        Assert.IsFalse(s.BobReads(inner));
        Assert.IsTrue(s.BobReads(s.Shared), "ein Nachbar bleibt freigegeben");
    }

    [TestMethod]
    public void EntriesOfRemovedPathsAndOfOtherOwnersAreDropped()
    {
        using var s = new Setup();
        string gone = Path.Combine(s.Downloads, "weg.txt");
        string foreign = Path.Combine(s.Downloads, "fremd.txt");
        File.WriteAllText(foreign, "x");
        s.Access.Assign(gone, "1");
        s.Access.Assign(foreign, "3"); // gehört einem anderen Konto
        s.Access.Revoke(s.Downloads, gone);
        s.Access.Revoke(s.Downloads, foreign);
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(2, changed);
        Assert.IsFalse(s.Access.Contains(gone));
        Assert.IsFalse(s.Access.Contains(foreign), "die spätere Zuordnung gibt ihn dem Ordnerbesitzer");
    }

    [TestMethod]
    public void OverflowMarksTheWholeRootButNothingOutside()
    {
        using var s = new Setup();
        for (int i = 0; i <= FileAccessControl.MaximumPendingPathsPerRoot; i++)
            s.Access.Revoke(s.Downloads, Path.Combine(s.Downloads, "n" + i));

        Assert.IsFalse(s.BobReads(s.Shared), "ganz Downloads ist vorgemerkt");
        Assert.IsTrue(s.BobReads(s.Outside), "außerhalb unverändert");
        Assert.IsTrue(s.AliceReads(s.Shared));
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(1, changed);
        Assert.IsTrue(s.Access.Contains(s.Downloads), "der Ordner selbst bleibt");
        Assert.IsTrue(s.BobReads(s.Outside));
        Assert.IsFalse(s.Access.HasPendingRevocations);
    }

    [TestMethod]
    public void RevocationDuringProcessingIsKeptForTheNextRound()
    {
        using var s = new Setup();
        s.Access.Revoke(s.Downloads, s.Shared);
        // Ein Speichern, bei dem das Programm denselben Namen noch einmal ersetzt: Der zweite Eintrag darf nicht mit dem ersten fallen.
        s.Access.Persist = () =>
        {
            s.Access.Revoke(s.Downloads, s.Shared);
            return ResultErr.CreateSuccess();
        };
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out _).IsOK());
        Assert.IsTrue(s.Access.HasPendingRevocations);
        s.Access.Persist = ResultErr.CreateSuccess;
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out _).IsOK());
        Assert.IsFalse(s.Access.HasPendingRevocations);
    }

    [TestMethod]
    public void TouchingNamesWithoutEntriesSavesNothingAndLeavesNothingPending()
    {
        using var s = new Setup();
        s.Replace("neu.txt", "x");
        s.MakeDirectory("ordner");
        s.Delete("neu.txt");
        Assert.IsTrue(s.BobReads(s.Shared), "ein unberührter Name bleibt freigegeben");

        Assert.IsTrue(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(0, changed);
        Assert.AreEqual(0, s.Saves, "ohne Änderung wird nicht gespeichert");
        Assert.IsFalse(s.Access.HasPendingRevocations);
    }

    [TestMethod]
    public void ReportedPathsAreNormalizedLikeRegistryKeys()
    {
        using var s = new Setup();
        char sep = Path.DirectorySeparatorChar;
        // Wurzel mit Trenner am Ende und "." im Pfad, Name hinter doppeltem Trenner: muss denselben Eintrag treffen.
        s.Access.Revoke(s.Home + sep + "." + sep + "Downloads" + sep, s.Downloads + sep + sep + "shared.txt");

        Assert.IsFalse(s.BobReads(s.Shared), "die Schreibweise des gemeldeten Pfads darf die Rücknahme nicht wirkungslos machen");
        Assert.IsTrue(s.BobReads(s.Outside));
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out int changed).IsOK());
        Assert.AreEqual(1, changed);
        Assert.IsFalse(s.Access.HasPendingRevocations);
        Assert.IsFalse(s.BobReads(s.Shared));
    }

    [TestMethod]
    public void MovingAPendingPathDoesNotCarryTheRevokedGrantAlong()
    {
        using var s = new Setup();
        s.Delete("shared.txt");
        s.Replace("shared.txt", "privat");
        string moved = Path.Combine(s.Downloads, "verschoben.txt");

        // Die Eigentümerin verschiebt den Ersatz, bevor die Rücknahme verarbeitet ist: Am neuen Namen ist nichts vorgemerkt.
        Assert.IsTrue(s.Alice.MoveFile(s.Shared, moved).IsOK());

        Assert.IsFalse(s.BobReads(moved), "die zurückgenommene Freigabe wandert nicht an den neuen Namen");
        Assert.IsTrue(s.AliceReads(moved));
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out _).IsOK());
        Assert.IsFalse(s.BobReads(moved));
        Assert.IsFalse(s.Reload(s.Saved).Check(s.BobSession, moved, FilePermission.Read).IsOK(), "auch gespeichert ohne Bobs Freigabe");
    }

    [TestMethod]
    public void NamesMatchWithoutRegardToCaseOnFat()
    {
        using var s = new Setup();
        s.Access.Revoke(s.Downloads.ToUpperInvariant(), Path.Combine(s.Downloads, "SHARED.TXT").ToUpperInvariant());
        Assert.IsFalse(s.BobReads(s.Shared));
    }
}
