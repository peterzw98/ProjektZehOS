using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Storage;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class SecuredFileServiceTests
{
    [TestMethod]
    public void CentralChecksProtectEveryOperationAndCanonicalPaths()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var access = new FileAccessControl(root);
            access.Initialize();
            access.Assign(root, "1");
            access.Grant(root, "*", FilePermission.Read);
            access.Persist = ResultErr.CreateSuccess;
            var alice = new UserSession("1", "alice", false, root);
            var bob = new UserSession("2", "bob", false, root);
            var first = new FileService(root, access: access, session: alice);
            var second = new FileService(root, access: access, session: bob);
            Assert.IsTrue(first.WriteText("private.txt", "secret").IsOK());
            Assert.IsFalse(second.ReadText("./private.txt").IsOK());
            Assert.IsFalse(second.WriteText("private.txt", "evil").IsOK());
            Assert.IsFalse(second.WriteText("new.txt", "evil").IsOK());
            Assert.IsFalse(second.CreateDirectory("new").IsOK());
            Assert.IsFalse(second.ChangeDirectory("..").IsOK());
            Assert.AreEqual(0, second.ListEntries(".").Value!.Length);
            access.Grant(Path.Combine(root, "private.txt"), "2", FilePermission.Read);
            Assert.AreEqual("secret", second.ReadText("private.txt").Value);
            Assert.IsFalse(second.WriteText("private.txt", "evil").IsOK());
            Assert.IsTrue(first.CreateDirectory("own").IsOK());
            Assert.IsTrue(first.ChangeDirectory("own").IsOK());
            Assert.AreEqual(root, second.CurrentDirectory);
            Assert.IsFalse(second.ChangeDirectory("own").IsOK());
            access.Persist = () => ResultErr.CreateFailure(ResultCode.Failure, "disk full");
            Assert.IsFalse(first.WriteText("new.txt", "secret").IsOK());
            Assert.IsFalse(File.Exists(Path.Combine(root, "own", "new.txt")));
            Assert.IsFalse(second.ReadText("private.txt").IsOK());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void FailedCreationLeavesNoOrphanedRightsEntry()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var access = new FileAccessControl(root);
            access.Initialize();
            access.Assign(root, "1");
            access.Grant(root, "*", FilePermission.Read | FilePermission.Write);
            int saves = 0;
            access.Persist = () => { saves++; return ResultErr.CreateSuccess(); };
            var bob = new FileService(root, (_, _, _) => throw new IOException("Datentraeger voll"),
                access, new UserSession("2", "bob", false, root));
            var alice = new FileService(root, access: access, session: new UserSession("3", "alice", false, root));
            string target = Path.Combine(root, "notiz.txt");

            Assert.IsFalse(bob.WriteText("notiz.txt", "x").IsOK());
            Assert.IsFalse(access.Contains(target), "Der Eintrag muss nach dem Schreibfehler zurueckgenommen sein.");
            Assert.AreEqual(2, saves, "Anlegen und Zuruecknehmen muessen beide gespeichert werden.");
            Assert.IsTrue(alice.WriteText("notiz.txt", "y").IsOK(), "Ein anderer Benutzer muss den Pfad danach anlegen duerfen.");
            Assert.IsTrue(access.IsOwner(target, "3"));
        }
        finally { Directory.Delete(root, true); }
    }

    // F1: Rekursive Auftraege laufen ueber die Einzeloperationen und damit durch dieselbe Rechtepruefung.
    private static (string Root, FileAccessControl Access) CreateManagedRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var access = new FileAccessControl(root);
        access.Initialize();
        access.Assign(root, "1");
        access.Grant(root, "*", FilePermission.Read | FilePermission.Write);
        access.Persist = ResultErr.CreateSuccess;
        return (root, access);
    }

    // baum/a.txt, baum/m.txt, baum/z.txt von alice; m.txt danach bob zugeordnet (ohne Freigabe fuer alice).
    private static FileService CreateTreeWithForeignFile(string root, FileAccessControl access)
    {
        var alice = new FileService(root, access: access, session: new UserSession("1", "alice", false, root));
        Assert.IsTrue(alice.CreateDirectory("baum").IsOK());
        foreach (string name in new[] { "a.txt", "m.txt", "z.txt" }) Assert.IsTrue(alice.WriteText($"baum/{name}", name).IsOK());
        access.Assign(Path.Combine(root, "baum", "m.txt"), "2");
        return alice;
    }

    [TestMethod]
    public void CopyTree_UnreadableFileInside_FailsAtThatFile()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            var alice = CreateTreeWithForeignFile(root, access);

            var copied = alice.CopyTree("baum", "kopie");

            Assert.IsFalse(copied.IsOK());
            StringAssert.Contains(copied.Status.Message, "nach 2 Eintraegen");
            Assert.IsTrue(File.Exists(Path.Combine(root, "kopie", "a.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "kopie", "m.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "kopie", "z.txt")), "Nach dem Fehler wird nicht weitergemacht.");
            Assert.IsFalse(access.Contains(Path.Combine(root, "kopie", "m.txt")), "Kein Rechteeintrag ohne Datei.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CopyTree_RightsFileTooFull_RejectedBeforeAnyChange()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            var alice = CreateTreeWithForeignFile(root, access);
            access.Assign(Path.Combine(root, "baum", "m.txt"), "1");
            int saves = 0;
            access.Persist = () => { saves++; return ResultErr.CreateSuccess(); };
            string target = Path.Combine(root, "kopie");
            // Vier Eintraege brauchen je Base64-Pfad plus 64 Zeichen; einer weniger als noetig reicht nicht.
            int needed = 4 * ((System.Text.Encoding.UTF8.GetByteCount(Path.Combine(target, "a.txt")) + 2) / 3 * 4 + 64);
            access.FreeCharacters = () => needed - 1;

            var copied = alice.CopyTree("baum", "kopie");

            Assert.IsFalse(copied.IsOK());
            StringAssert.Contains(copied.Status.Message, "Rechtedatenbank hat nicht genug Platz");
            Assert.IsFalse(Directory.Exists(target));
            Assert.IsFalse(access.Contains(target));
            Assert.AreEqual(0, saves);

            access.FreeCharacters = () => needed;
            Assert.AreEqual(4, alice.CopyTree("baum", "kopie").Value, "Mit genau genug Platz gelingt es.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CopyTree_Result_OwnedByActor()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            var alice = new FileService(root, access: access, session: new UserSession("1", "alice", false, root));
            Assert.IsTrue(alice.CreateDirectory("baum").IsOK());
            Assert.IsTrue(alice.CreateDirectory("baum/unter").IsOK());
            Assert.IsTrue(alice.WriteText("baum/unter/notiz.txt", "x").IsOK());
            foreach (string path in new[] { "baum", "baum/unter", "baum/unter/notiz.txt" })
                access.Grant(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)), "2", FilePermission.Read);
            var bob = new FileService(root, access: access, session: new UserSession("2", "bob", false, root));

            var copied = bob.CopyTree("baum", "kopie");

            Assert.AreEqual(3, copied.Value, copied.Status.Message);
            foreach (string path in new[] { "kopie", "kopie/unter", "kopie/unter/notiz.txt" })
                Assert.IsTrue(access.IsOwner(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)), "2"), path);
            Assert.IsTrue(access.IsOwner(Path.Combine(root, "baum", "unter", "notiz.txt"), "1"), "Die Quelle behaelt ihren Eigentuemer.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DeleteTree_ForeignFileInside_Fails_ForeignFileStays()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            var alice = CreateTreeWithForeignFile(root, access);

            var deleted = alice.DeleteTree("baum");

            // Review F1: Die Rechte werden vorab geprueft; nichts ist geloescht, und die Meldung nennt den fremden Eintrag.
            Assert.IsFalse(deleted.IsOK());
            StringAssert.Contains(deleted.Status.Message, Path.Combine(root, "baum", "m.txt"));
            Assert.IsTrue(File.Exists(Path.Combine(root, "baum", "z.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(root, "baum", "m.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(root, "baum", "a.txt")));
            Assert.IsTrue(access.IsOwner(Path.Combine(root, "baum", "m.txt"), "2"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DeleteTree_LeftoverTempFileInside_Rejected_NamesEntry_NothingDeleted()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            var admin = new FileService(root, access: access, session: new UserSession("1", "alice", true, root));
            Assert.IsTrue(admin.CreateDirectory("baum").IsOK());
            foreach (string name in new[] { "a.txt", "b.txt" }) Assert.IsTrue(admin.WriteText($"baum/{name}", name).IsOK());
            // Rest eines abgebrochenen Ersetzens; IsManagedPath lehnt .zehos-* immer ab, auch fuer Administratoren.
            string leftover = Path.Combine(root, "baum", ".zehos-0123.tmp");
            File.WriteAllText(leftover, "rest");

            var deleted = admin.DeleteTree("baum");

            Assert.IsFalse(deleted.IsOK());
            StringAssert.Contains(deleted.Status.Message, leftover);
            Assert.IsFalse(deleted.Status.Message.Contains("nach ", StringComparison.Ordinal), deleted.Status.Message);
            Assert.IsTrue(File.Exists(Path.Combine(root, "baum", "a.txt")));
            Assert.IsTrue(File.Exists(Path.Combine(root, "baum", "b.txt")));
            Assert.IsTrue(access.Contains(Path.Combine(root, "baum", "a.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DeleteTree_HomeDirectory_Rejected()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            string home = Path.Combine(root, "home", "alice");
            access.IsAccountHome = (path, id) => path == home && id == "1";
            var alice = new FileService(root, access: access, session: new UserSession("1", "alice", false, home));
            foreach (string path in new[] { "home", "home/alice", "home/alice/notizen" }) Assert.IsTrue(alice.CreateDirectory(path).IsOK(), path);

            var own = alice.DeleteTree("home/alice");
            var parent = alice.DeleteTree("home");

            Assert.IsFalse(own.IsOK());
            StringAssert.Contains(own.Status.Message, "ProtectedTree");
            Assert.IsFalse(parent.IsOK(), "Auch ein Ordner, der ein Benutzerverzeichnis enthaelt, bleibt.");
            StringAssert.Contains(parent.Status.Message, "ProtectedTree");
            Assert.IsTrue(Directory.Exists(Path.Combine(home, "notizen")));
            Assert.IsTrue(alice.DeleteTree("home/alice/notizen").IsOK(), "Darunter darf geloescht werden.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DeleteTree_ManagementRoot_Rejected()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            access.Assign(Path.Combine(root, "sub"), "1");
            var admin = new FileService(Path.Combine(root, "sub"), access: access, session: new UserSession("9", "root", true, root));
            Assert.IsTrue(admin.WriteText(Path.Combine(root, "datei.txt"), "x").IsOK());

            var deleted = admin.DeleteTree(root);

            Assert.IsFalse(deleted.IsOK());
            StringAssert.Contains(deleted.Status.Message, "Verwaltungswurzel");
            Assert.IsTrue(File.Exists(Path.Combine(root, "datei.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DeleteTree_RemovesRightsEntries()
    {
        var (root, access) = CreateManagedRoot();
        try
        {
            var alice = new FileService(root, access: access, session: new UserSession("1", "alice", false, root));
            Assert.IsTrue(alice.CreateDirectory("baum").IsOK());
            Assert.IsTrue(alice.CreateDirectory("baum/unter").IsOK());
            Assert.IsTrue(alice.WriteText("baum/unter/notiz.txt", "x").IsOK());

            var deleted = alice.DeleteTree("baum");

            Assert.AreEqual(3, deleted.Value, deleted.Status.Message);
            foreach (string path in new[] { "baum", "baum/unter", "baum/unter/notiz.txt" })
                Assert.IsFalse(access.Contains(Path.Combine(root, path)), path);
        }
        finally { Directory.Delete(root, true); }
    }
}
