using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>
/// Review #862 (Nachreview d0251df64), Befund 2: Auf einem vorgemerkten Pfad (Revoke) zählt der Eintragseigentümer nur, wenn ihm auch der
/// Ordner gehört. Ein von einem Administrator zugelassener Ordner kann Einträge anderer Konten enthalten; deren Eigentümer darf den Ersatz
/// nicht lesen, bevor die Verarbeitung den Eintrag entfernt. Eigener Aufbau ohne DirectoryFileStore (plattformunabhängig, auch unter Windows):
/// <c>Revoke</c> wird direkt so aufgerufen, wie es die Verdrahtung nach Löschen und Anlegen tut.
/// </summary>
[TestClass]
public sealed class RevocationFormerOwnerTests
{
    private sealed class Setup : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public readonly string Downloads, File1, SubDir, SubFile;
        public readonly FileAccessControl Access;
        public readonly FileService Alice, Bob, Admin;

        public Setup()
        {
            string home = Path.Combine(Root, "home", "alice");
            Downloads = Path.Combine(home, "Downloads");
            File1 = Path.Combine(Downloads, "x.txt");
            SubDir = Path.Combine(Downloads, "ordner");
            SubFile = Path.Combine(SubDir, "y.txt");
            Directory.CreateDirectory(SubDir);
            Access = new FileAccessControl(Root, StringComparison.OrdinalIgnoreCase, null, null);
            Access.Initialize();
            Access.Persist = () => ResultErr.CreateSuccess();
            Access.Assign(Root, "0");
            Access.Grant(Root, "*", FilePermission.Read);
            foreach (string dir in new[] { Path.Combine(Root, "home"), home, Downloads, SubDir })
            {
                Access.Assign(dir, dir == SubDir ? "2" : "1");
                Access.Grant(dir, "2", FilePermission.Read);
            }
            File.WriteAllText(File1, "alt");
            File.WriteAllText(SubFile, "alt");
            // x.txt und y.txt gehören Bob, liegen aber in Alices Ordner (Zuordnung durch einen Administrator).
            foreach (string path in new[] { File1, SubFile })
            {
                Access.Assign(path, "2");
                Access.Grant(path, "1", FilePermission.Read);
            }
            Alice = new FileService(Root, access: Access, session: new UserSession("1", "alice", false, home));
            Bob = new FileService(Root, access: Access, session: new UserSession("2", "bob", false, Root));
            Admin = new FileService(Root, access: Access, session: new UserSession("0", "admin", true, Root));
        }

        public static bool Reads(FileService who, string path) => who.ReadBytes(path, 100).IsOK();

        // Wie die Verdrahtung nach Löschen und neu Anlegen: neuer Inhalt, Name vorgemerkt.
        public void Replace(string path)
        {
            File.Delete(path);
            File.WriteAllText(path, "neu");
            Access.Revoke(Downloads, path);
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    [TestMethod]
    public void ReviewFormerOwnerMustNotReadAdministratorsReplacement()
    {
        using var s = new Setup();
        Assert.IsTrue(Setup.Reads(s.Bob, s.File1), "Vorbedingung: Bob liest seine Datei");
        Assert.IsTrue(s.Admin.AuthorizeProcessRoot(s.Downloads, out _).IsOK());
        s.Replace(s.File1);

        Assert.IsFalse(Setup.Reads(s.Bob, s.File1), "Bob darf den Ersatz sofort nicht mehr lesen, vor jeder Verarbeitung");
        Assert.IsTrue(Setup.Reads(s.Admin, s.File1), "der Administrator liest weiterhin");
        Assert.IsTrue(s.Access.ProcessPendingRevocations(out _).IsOK());
        Assert.IsFalse(s.Access.Contains(s.File1), "die Verarbeitung entfernt den fremden Eintrag");
        Assert.IsFalse(Setup.Reads(s.Bob, s.File1), "Bob bleibt danach gesperrt");
    }

    [TestMethod]
    public void RootOwnerKeepsReadingOwnReplacedFileWhilePending()
    {
        using var s = new Setup();
        s.Access.Assign(s.File1, "1");
        s.Access.Grant(s.File1, "2", FilePermission.Read);
        s.Replace(s.File1);

        Assert.IsTrue(Setup.Reads(s.Alice, s.File1), "Alice besitzt Ordner und Eintrag");
        Assert.IsFalse(Setup.Reads(s.Bob, s.File1), "Bobs Freigabe zählt nicht mehr");
    }

    [TestMethod]
    public void FileOwnedByOtherBelowPendingDirectoryIsDeniedToOwner()
    {
        using var s = new Setup();
        Assert.IsTrue(Setup.Reads(s.Bob, s.SubFile), "Vorbedingung");
        s.Replace(s.SubDir + Path.DirectorySeparatorChar + "y.txt"); // nur die Datei ist vorgemerkt
        Assert.IsFalse(Setup.Reads(s.Bob, s.SubFile));

        // Ordner selbst vorgemerkt: Dateien darunter folgen der Wurzelregel, nicht ihrem eigenen Eigentümer.
        s.Access.Revoke(s.Downloads, s.SubDir);
        Assert.IsFalse(Setup.Reads(s.Bob, s.SubFile));
        Assert.IsTrue(Setup.Reads(s.Admin, s.SubFile));
    }

    [TestMethod]
    public void MissingRootEntryDeniesEveryoneWhilePending()
    {
        using var s = new Setup();
        s.Access.Assign(s.File1, "1");
        s.Replace(s.File1);
        Assert.IsTrue(Setup.Reads(s.Alice, s.File1));
        s.Access.ForgetCreated(s.Downloads);

        Assert.IsFalse(Setup.Reads(s.Alice, s.File1), "ohne Ordnereintrag zählt auch der Eintragseigentümer nicht");
        Assert.IsFalse(Setup.Reads(s.Bob, s.File1));
        Assert.IsFalse(Setup.Reads(s.Admin, s.File1), "ohne Eintrag des Ordners prüft Check auch für Administratoren nichts frei (wie ohne Vormerkung)");
    }
}
