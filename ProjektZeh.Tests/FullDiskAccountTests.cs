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
