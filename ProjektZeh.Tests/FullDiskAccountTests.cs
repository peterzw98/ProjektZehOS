using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Tests;

/// <summary>
/// #926: Scheitert das Speichern der Kontendatei sauber (Datei nachweislich unveraendert), scheitert nur der Befehl; bei unklarem Stand
/// sperrt die Verwaltung weiter. Alle Tests gehen durch das echte Speichern mit nachgestellten Fehlern an jedem Schritt des Ersetzens.
/// </summary>
[TestClass]
public sealed class FullDiskAccountTests
{
    private const string NoSpace = "No space left on device";
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private AccountService accounts = null!;
    private UserSession admin = null!;
    private UserSession bob = null!;
    private FileService files = null!;

    private static AccountService NewService(string root) => new(root, new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes)));

    [TestInitialize]
    public void Setup()
    {
        Directory.CreateDirectory(root);
        accounts = NewService(root);
        admin = accounts.CreateSession();
        bob = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "bob", false, "bob-password-1234")().IsOK());
        Assert.IsTrue(accounts.PrepareLogin(bob, "bob", "bob-password-1234")().IsOK());
        files = new FileService(admin.HomeDirectory!, access: accounts.Access, session: admin);
        Assert.IsTrue(files.WriteText("quelle", "x").IsOK());
        Assert.IsTrue(accounts.Grant(admin, Full("quelle"), "bob", FilePermission.Read).IsOK());
        File.WriteAllText(Full("fremd"), "ohne Eintrag");
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private string Full(string name) => Path.Combine(admin.HomeDirectory ?? Path.Combine(root, "home", "admin"), name);

    private sealed class FullStream(string path, bool silent) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1)
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            base.Write(buffer[..(buffer.Length / 2)]);
            if (!silent) throw new IOException(NoSpace);
        }
    }

    private static bool Is(string path, string extension) => path.EndsWith(extension, StringComparison.Ordinal);

    private void Break(string fault)
    {
        var metadata = accounts.MetadataFiles;
        switch (fault)
        {
            case "anlegen": metadata.OpenTemporary = _ => throw new IOException(NoSpace); break;
            case "schreiben": metadata.OpenTemporary = path => new FullStream(path, silent: false); break;
            case "still gekuerzt": metadata.OpenTemporary = path => new FullStream(path, silent: true); break;
            default:
                metadata.ReplaceMove = (from, to, overwrite) =>
                {
                    if (fault == "sichern" && Is(to, ".bak")) throw new IOException(NoSpace);
                    if (fault == "halb gesichert" && Is(to, ".bak")) { File.Copy(from, to); throw new IOException("Geraetefehler"); }
                    if (Is(from, ".tmp")) throw new IOException(NoSpace);
                    if (fault == "nicht zurueck" && Is(from, ".bak")) throw new IOException("Geraetefehler");
                    File.Move(from, to, overwrite);
                    // Ausweichen von File.Move auf Kopieren, still gekuerzt.
                    if (fault == "gekuerzt zurueck" && Is(from, ".bak")) File.WriteAllText(to, File.ReadAllText(to)[..^1]);
                };
                break;
        }
    }

    private void Repair()
    {
        accounts.MetadataFiles.OpenTemporary = null;
        accounts.MetadataFiles.ReplaceMove = File.Move;
    }

    private ResultErr Execute(string operation) => operation switch
    {
        "touch" => files.Touch("neu"),
        "write" => files.WriteText("neu", "x"),
        "mkdir" => files.CreateDirectory("neu"),
        "cp" => files.CopyFile("quelle", "neu"),
        "mv" => files.MoveFile("quelle", "neu"),
        "rm" => files.DeleteFile("quelle"),
        "grant" => accounts.Grant(admin, Full("quelle"), "bob", FilePermission.Read | FilePermission.Write),
        "adopt" => accounts.Adopt(admin, Full("fremd"), "bob"),
        "passwd" => accounts.PasswordWork(admin, "bob", "bob-password-neu")()(),
        "user add" => accounts.PrepareCreateUser(admin, "carol", false, "carol-password-123")(),
        "user del" => accounts.DeleteUser(admin, "bob"),
        _ => accounts.SetCommandAccess(admin, "ls", true),
    };

    private AccountService Reload()
    {
        var reloaded = NewService(root);
        var loaded = reloaded.Load();
        Assert.IsTrue(loaded.IsOK(), loaded.Message);
        return reloaded;
    }

    private void AssertMemoryIsStored()
    {
        var reloaded = Reload();
        Assert.AreEqual(accounts.Access.Serialize(), reloaded.Access.Serialize());
        CollectionAssert.AreEqual(accounts.ListUsers(admin), reloaded.ListUsers(new UserSession(admin.UserId!, "admin", true, root)));
        foreach (var command in accounts.AdministratorCommands) Assert.AreEqual(command.Value, reloaded.AdministratorCommands[command.Key]);
        Assert.AreEqual(accounts.AdministratorCommands.Count, reloaded.AdministratorCommands.Count);
    }

    private static readonly string[] CleanFaults = ["anlegen", "schreiben", "still gekuerzt", "sichern", "tauschen"];

    [DataTestMethod]
    [DataRow("touch")]
    [DataRow("write")]
    [DataRow("mkdir")]
    [DataRow("cp")]
    [DataRow("mv")]
    [DataRow("grant")]
    [DataRow("adopt")]
    [DataRow("passwd")]
    [DataRow("user add")]
    [DataRow("user del")]
    [DataRow("chperm")]
    public void FileProvablyUnchanged_OnlyTheCommandFails(string operation)
    {
        foreach (string fault in CleanFaults)
        {
            string stored = File.ReadAllText(Path.Combine(root, AccountService.MetadataFile));
            Break(fault);
            var result = Execute(operation);
            StringAssert.Contains(result.Message, FileAccessControl.UnsavedMessage, fault);
            StringAssert.Contains(result.Message, fault == "still gekuerzt" ? "Schreiben unvollstaendig" : NoSpace);
            Assert.IsTrue(accounts.IsReady, fault);
            Assert.AreEqual("admin", admin.UserName, fault);
            Assert.AreEqual("bob", bob.UserName, fault);
            Assert.AreEqual(stored, File.ReadAllText(Path.Combine(root, AccountService.MetadataFile)), fault);
            AssertMemoryIsStored();
            Assert.IsTrue(accounts.Access.Check(bob, bob.HomeDirectory!, FilePermission.Write).IsOK(), fault);
            Assert.AreEqual("x", files.ReadText("quelle").Value, fault);
            Assert.IsFalse(File.Exists(Full("neu")) || Directory.Exists(Full("neu")), fault);
            Assert.AreEqual(0, Directory.GetFiles(root, ".zehos-*.tmp").Length + Directory.GetFiles(root, ".zehos-*.bak").Length, fault);
            Repair();
        }

        Assert.IsTrue(accounts.PrepareLogin(accounts.CreateSession(), "bob", "bob-password-1234")().IsOK(), "das alte Kennwort gilt weiter");
        var repeated = Execute(operation);
        Assert.IsTrue(repeated.IsOK(), repeated.Message);
        Assert.AreEqual(operation == "user del", bob.UserId == null);
        AssertMemoryIsStored();
    }

    [TestMethod]
    public void FullDisk_DeletingFreesSpaceAndWorkGoesOn()
    {
        // Auch das Speichern nach rm scheitert (leere Datei, kein Platz gewonnen): Die Datei ist weg, niemand wird abgemeldet.
        Assert.IsTrue(files.Touch("leer").IsOK());
        Break("schreiben");
        Assert.IsFalse(files.Touch("neu").IsOK());
        var deleted = files.DeleteFile("leer");
        Assert.IsTrue(deleted.IsOK(), deleted.Message);
        Assert.IsFalse(File.Exists(Full("leer")));
        Assert.IsFalse(accounts.Access.Contains(Full("leer")));
        Assert.IsTrue(accounts.IsReady);
        Assert.IsTrue(Reload().Access.Contains(Full("leer")), "bis zum naechsten Speichern steht der Eintrag noch in der Datei");
        // Die Datei ist weiterhin die zuletzt gespeicherte, auch wenn der Speicher schon strenger ist.
        Assert.IsFalse(files.Touch("neu").IsOK());
        Assert.IsTrue(accounts.IsReady);
        Repair();
        Assert.IsTrue(files.Touch("neu").IsOK());
        AssertMemoryIsStored();
    }

    [TestMethod]
    public void MoveWithoutSpaceForTheSecondSave_KeepsAccountsOpen()
    {
        accounts.Saved = () => Break("schreiben");
        var moved = files.MoveFile("quelle", "neu");
        Assert.IsTrue(moved.IsOK(), moved.Message);
        Assert.IsTrue(accounts.IsReady);
        Assert.IsFalse(accounts.Access.Contains(Full("quelle")));
        Assert.AreEqual("x", files.ReadText("neu").Value);
        accounts.Saved = null;
        Repair();
        Assert.IsTrue(files.Touch("weiter").IsOK());
        AssertMemoryIsStored();
    }

    private FileService FilesOf(AccountService service, string name, string password, out UserSession session)
    {
        session = service.CreateSession();
        Assert.IsTrue(service.PrepareLogin(session, name, password)().IsOK());
        return new FileService(Path.GetDirectoryName(Full("quelle"))!, access: service.Access, session: session);
    }

    /// <summary>Der Eintrag von "quelle" (samt Freigabe fuer bob) oder "z" bleibt nur in der Datei zurueck.</summary>
    private void LeaveOrphan(string operation)
    {
        Assert.IsTrue(accounts.Grant(admin, admin.HomeDirectory!, "bob", FilePermission.Read).IsOK());
        if (operation == "rm") Break("schreiben");
        else accounts.Saved = () => Break("schreiben");
        if (operation == "cp") files.OpenTemporary = _ => throw new IOException(NoSpace);
        var result = operation switch { "rm" => files.DeleteFile("quelle"), "mv" => files.MoveFile("quelle", "z"), _ => files.CopyFile("quelle", "z") };
        Assert.AreEqual(operation != "cp", result.IsOK(), result.Message);
        accounts.Saved = null;
        files.OpenTemporary = null;
        string orphan = operation == "cp" ? "z" : "quelle";
        Assert.IsFalse(accounts.Access.Contains(Full(orphan)));
        Assert.IsTrue(Reload().Access.Contains(Full(orphan)));
    }

    [DataTestMethod]
    [DataRow("rm")]
    [DataRow("mv")]
    [DataRow("cp")]
    public void UnsavedRemoval_IsSavedBeforePowerActionAndUnmountOrRefuses(string operation)
    {
        LeaveOrphan(operation);
        Assert.IsFalse(accounts.Access.SavePendingRevocations(dataMounted: true, required: false).IsOK(), "Aushaengen");
        var refused = accounts.Access.SavePendingRevocationsForPower(dataMounted: true, force: false, out _);
        Assert.IsFalse(refused.IsOK(), "Energieaktion");
        StringAssert.Contains(refused.Message, "Rechte geloeschter oder umbenannter Dateien");
        Assert.IsTrue(accounts.Access.SavePendingRevocationsForPower(dataMounted: true, force: true, out string? lost).IsOK());
        Assert.IsNotNull(lost);
        Assert.IsTrue(accounts.IsReady);

        Repair();
        Assert.IsTrue(accounts.Access.SavePendingRevocationsForPower(dataMounted: true, force: false, out lost).IsOK());
        Assert.IsNull(lost);
        AssertMemoryIsStored();
        Break("schreiben");
        Assert.IsTrue(accounts.Access.SavePendingRevocations(dataMounted: true, required: true).IsOK(), "nichts mehr offen, kein Speichern");
    }

    [TestMethod]
    public void UnsavedRemoval_AnyLaterSaveOrLockSettlesIt()
    {
        LeaveOrphan("rm");
        Repair();
        Assert.IsTrue(accounts.Grant(admin, admin.HomeDirectory!, "bob", FilePermission.Read | FilePermission.Write).IsOK());
        Break("schreiben");
        Assert.IsTrue(accounts.Access.SavePendingRevocations(dataMounted: true, required: true).IsOK());
        Repair();
        Assert.IsTrue(files.Touch("leer").IsOK());
        Break("schreiben");
        Assert.IsTrue(files.DeleteFile("leer").IsOK());
        accounts.Lock();
        Assert.IsTrue(accounts.Access.SavePendingRevocations(dataMounted: true, required: true).IsOK(), "der Stand ist verworfen, kein Ausschalten blockiert");
    }

    [DataTestMethod]
    [DataRow("touch")]
    [DataRow("write")]
    [DataRow("mkdir")]
    [DataRow("cp")]
    [DataRow("mv")]
    public void PowerLossAfterRemoval_OldGrantDoesNotReachTheNewFile(string operation)
    {
        LeaveOrphan("rm");
        var restarted = Reload();
        var again = FilesOf(restarted, "admin", "admin-password-123", out _);
        var bobs = FilesOf(restarted, "bob", "bob-password-1234", out var bobAgain);
        Assert.IsTrue(again.WriteText("andere", "geheim").IsOK());
        Assert.IsTrue(restarted.Access.Contains(Full("quelle")), "noch verwaist");
        Assert.IsNull(again.ReadText("quelle", allowMissing: true).Value);

        // Ohne Platz scheitert nur das Anlegen; der Speicher bleibt gleich der Datei.
        restarted.MetadataFiles.OpenTemporary = path => new FullStream(path, silent: false);
        string before = restarted.Access.Serialize();
        Assert.IsFalse(Create().IsOK());
        Assert.AreEqual(before, restarted.Access.Serialize());
        restarted.MetadataFiles.OpenTemporary = null;

        var created = Create();
        Assert.IsTrue(created.IsOK(), created.Message);
        Assert.IsFalse(restarted.Access.Check(bobAgain, Full("quelle"), FilePermission.Read).IsOK());
        Assert.IsFalse(bobs.ReadText("quelle").IsOK());
        var third = Reload();
        FilesOf(third, "bob", "bob-password-1234", out var bobThird);
        Assert.IsFalse(third.Access.Check(bobThird, Full("quelle"), FilePermission.Read).IsOK(), "auch nach dem naechsten Neustart");
        Assert.IsTrue(third.Access.Check(bobThird, admin.HomeDirectory ?? Path.GetDirectoryName(Full("quelle"))!, FilePermission.Read).IsOK(), "die Freigabe des Ordners bleibt");

        ResultErr Create() => operation switch
        {
            "touch" => again.Touch("quelle"),
            "write" => again.WriteText("quelle", "geheim"),
            "mkdir" => again.CreateDirectory("quelle"),
            "cp" => again.CopyFile("andere", "quelle"),
            _ => again.MoveFile("andere", "quelle"),
        };
    }

    [TestMethod]
    public void PowerLossAfterFailedCopy_TargetNameIsFreeForEveryoneWithWriteAccess()
    {
        LeaveOrphan("cp");
        Repair();
        var restarted = Reload();
        var again = FilesOf(restarted, "admin", "admin-password-123", out var adminAgain);
        Assert.IsTrue(restarted.Grant(adminAgain, adminAgain.HomeDirectory!, "bob", FilePermission.Read | FilePermission.Write).IsOK());
        var bobs = FilesOf(restarted, "bob", "bob-password-1234", out var bobAgain);
        var copied = bobs.CopyFile("quelle", "z");
        Assert.IsTrue(copied.IsOK(), copied.Message);
        Assert.IsTrue(restarted.Access.IsOwner(Full("z"), bobAgain.UserId!));

        // Eintraege vorhandener Dateien bleiben: bob hat Schreibrecht am Ordner, aber nicht an der Datei des Administrators.
        Assert.IsFalse(bobs.WriteText("quelle", "fremd").IsOK());
        Assert.IsFalse(bobs.CopyFile("z", "quelle").IsOK());
        Assert.IsTrue(restarted.Access.IsOwner(Full("quelle"), adminAgain.UserId!));
        Assert.IsTrue(again.WriteText("quelle", "neu").IsOK());
        Assert.AreEqual("neu", bobs.ReadText("quelle").Value, "Ueberschreiben erhaelt die Freigabe");
    }

    [TestMethod]
    public void RunningCopy_KeepsItsTargetEntryAlthoughTheFileIsMissing()
    {
        Assert.IsTrue(accounts.Grant(admin, admin.HomeDirectory!, "bob", FilePermission.Read | FilePermission.Write).IsOK());
        var bobs = new FileService(admin.HomeDirectory!, access: accounts.Access, session: bob);
        int during = 0;
        var copying = new FileService(admin.HomeDirectory!, access: accounts.Access, session: admin)
        {
            AllocateBuffer = size =>
            {
                during++;
                Assert.IsFalse(File.Exists(Full("ziel")));
                Assert.IsFalse(bobs.Touch("ziel").IsOK());
                Assert.IsFalse(bobs.CopyFile("quelle", "ziel").IsOK());
                Assert.IsFalse(files.MoveFile("quelle", "ziel").IsOK());
                Assert.IsTrue(accounts.Access.IsOwner(Full("ziel"), admin.UserId!));
                return new byte[size];
            },
        };
        var copied = copying.CopyFile("quelle", "ziel");
        Assert.IsTrue(copied.IsOK(), copied.Message);
        Assert.AreEqual(1, during);
        Assert.AreEqual("x", files.ReadText("ziel").Value);
        // Danach ist das Ziel kein laufendes mehr, auch nicht nach einem gescheiterten cp.
        File.Delete(Full("ziel"));
        Assert.IsTrue(bobs.Touch("ziel").IsOK());
        Assert.IsTrue(files.DeleteFile("ziel").IsOK());
        files.OpenTemporary = _ => throw new IOException(NoSpace);
        Assert.IsFalse(files.CopyFile("quelle", "ziel").IsOK());
        Assert.AreEqual(0, accounts.Access.CopyTargets.Count);
    }

    [TestMethod]
    public void LostHome_StaysWithItsAccountAndADeletedOneIsFree()
    {
        string bobHome = bob.HomeDirectory!;
        Assert.IsTrue(accounts.Grant(admin, bobHome, "admin", FilePermission.Read).IsOK());
        Directory.Delete(bobHome);
        Assert.IsTrue(files.CreateDirectory(bobHome).IsOK());
        Assert.IsTrue(accounts.Access.IsOwner(bobHome, bob.UserId!));

        // user del, dann rmdir ohne Platz zum Speichern und Stromausfall: Der Name ist wieder frei.
        Assert.IsTrue(accounts.DeleteUser(admin, "bob").IsOK());
        Break("schreiben");
        Assert.IsTrue(files.DeleteDirectory(bobHome).IsOK());
        var restarted = Reload();
        FilesOf(restarted, "admin", "admin-password-123", out var adminAgain);
        restarted.MetadataFiles.OpenTemporary = path => new FullStream(path, silent: false);
        string before = restarted.Access.Serialize();
        Assert.IsFalse(restarted.PrepareCreateUser(adminAgain, "bob", false, "bob-password-neu")().IsOK());
        Assert.AreEqual(before, restarted.Access.Serialize());
        restarted.MetadataFiles.OpenTemporary = null;
        var created = restarted.PrepareCreateUser(adminAgain, "bob", false, "bob-password-neu")();
        Assert.IsTrue(created.IsOK(), created.Message);

        // home selbst ist fuer alle lesbar; neu angelegt muss es das bleiben.
        string homes = Path.GetDirectoryName(bobHome)!;
        Directory.Delete(homes, true);
        var system = new FileService(root, access: restarted.Access, session: adminAgain);
        Assert.IsTrue(system.CreateDirectory(homes).IsOK());
        Assert.IsTrue(system.CreateDirectory(bobHome).IsOK());
        FilesOf(restarted, "bob", "bob-password-neu", out var bobAgain);
        Assert.IsTrue(restarted.Access.Check(bobAgain, bobHome, FilePermission.Write).IsOK());
    }

    [TestMethod]
    public void NoSpaceForTheHomeOfANewAccount_RemovesTheAccountAgain()
    {
        string home = Path.Combine(root, "home", "carol");
        // Das Verzeichnis scheitert nach dem Speichern: Eine Datei belegt den Namen.
        accounts.Saved = () => { accounts.Saved = null; File.WriteAllText(home, ""); };
        Assert.IsFalse(accounts.PrepareCreateUser(admin, "carol", false, "carol-password-123")().IsOK());
        Assert.IsTrue(accounts.IsReady);
        Assert.AreEqual(2, accounts.ListUsers(admin).Length);
        AssertMemoryIsStored();
        File.Delete(home);
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "carol", false, "carol-password-123")().IsOK());

        accounts.Saved = () => { File.WriteAllText(Path.Combine(root, "home", "dave"), ""); Break("schreiben"); };
        Assert.IsFalse(accounts.PrepareCreateUser(admin, "dave", false, "dave-password-1234")().IsOK());
        Assert.IsFalse(accounts.IsReady, "das Konto steht in der Datei, laesst sich aber nicht entfernen");
        Reload();
    }

    [DataTestMethod]
    [DataRow("touch")]
    [DataRow("mv")]
    [DataRow("rm")]
    [DataRow("grant")]
    [DataRow("passwd")]
    [DataRow("user del")]
    [DataRow("chperm")]
    public void FileInDoubt_LocksEveryAccount(string operation)
    {
        // chperm schreibt seine Datei beim Einrichten schon einmal; alle Faelle gehen also ueber Sichern und Tauschen.
        foreach (string fault in new[] { "halb gesichert", "nicht zurueck", "gekuerzt zurueck" })
        {
            Break(fault);
            Assert.IsFalse(Execute(operation).IsOK(), fault);
            Assert.IsFalse(accounts.IsReady, fault);
            Assert.IsNull(admin.UserId, fault);
            Assert.IsNull(bob.UserId, fault);
            Assert.IsFalse(accounts.PrepareLogin(admin, "admin", "admin-password-123")().IsOK(), fault);
            if (fault == "halb gesichert") Reload();
            // Naechster Fehlerfall auf einem frischen Stand.
            Cleanup();
            Setup();
        }
    }

    [TestMethod]
    public void FileChangedByOthers_LocksAlthoughTheWriteFailedEarly()
    {
        File.AppendAllText(Path.Combine(root, AccountService.MetadataFile), "\n");
        Break("anlegen");
        Assert.IsFalse(files.Touch("neu").IsOK());
        Assert.IsFalse(accounts.IsReady);
    }
}
