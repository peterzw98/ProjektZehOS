using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Migration;

namespace ProjektZeh.Tests;

/// <summary>#926: Lange Dateioperationen geben die Speicher-Sperre zwischen ihren Abschnitten frei und bleiben dabei vollstaendig oder folgenlos.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ChunkedFileOperationTests
{
    private const int Block = StorageLock.CopyChunkBytes;
    private string root = null!;
    private FileAccessControl access = null!;

    [TestInitialize]
    public void Initialize()
    {
        root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        access = new FileAccessControl(root);
        access.Initialize();
        access.Assign(root, "alice");
        access.Persist = ResultErr.CreateSuccess;
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    private string Full(string name) => Path.Combine(root, name);

    private byte[] CreateSource(int length)
    {
        byte[] data = RandomNumberGenerator.GetBytes(length);
        File.WriteAllBytes(Full("quelle"), data);
        access.Assign(Full("quelle"), "alice");
        return data;
    }

    /// <param name="onBlock">Laeuft unter der Sperre vor dem Schreiben jedes Blocks (ab 1); false verwirft den Block still.</param>
    private FileService Service(Func<int, bool>? onBlock = null, Func<IDisposable?>? tryBeginWrite = null) =>
        new(root, access: access, session: new UserSession("alice", "alice", false, root), tryBeginWrite: tryBeginWrite)
        {
            OpenTemporary = onBlock == null ? null : path => new BlockStream(path, onBlock),
        };

    private void AssertNothingLeft(string message = "")
    {
        CollectionAssert.AreEqual(new[] { Full("quelle") }, Directory.GetFileSystemEntries(root), message);
        Assert.IsFalse(access.Contains(Full("kopie")), message);
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(Block - 1)]
    [DataRow(Block)]
    [DataRow(Block + 1)]
    [DataRow(3 * Block)]
    public void CopyFile_IsIdenticalAcrossBlocks(int length)
    {
        byte[] data = CreateSource(length);
        Assert.IsTrue(Service().CopyFile("quelle", "kopie").IsOK());
        CollectionAssert.AreEqual(data, File.ReadAllBytes(Full("kopie")));
        Assert.IsTrue(access.IsOwner(Full("kopie"), "alice"));
        Assert.AreEqual(2, Directory.GetFileSystemEntries(root).Length);
    }

    [TestMethod]
    public void CopyFile_LetsAnotherThreadInBetweenBlocks()
    {
        const int Blocks = 64;
        CreateSource(Blocks * Block);
        int written = 0, seen = -1;
        Thread other = new(() => StorageLock.Run(() => seen = written));
        var files = Service(block =>
        {
            written = block;
            if (block != 1) return true;
            other.Start();
            Assert.IsTrue(SpinWait.SpinUntil(() => StorageLock.HasWaiters, 5000), "Der andere Thread muss auf die Sperre warten.");
            return true;
        });
        Assert.IsTrue(files.CopyFile("quelle", "kopie").IsOK());
        Assert.IsTrue(other.Join(5000));
        Assert.IsTrue(seen is >= 1 and < Blocks, $"Sperre erst nach Block {seen} von {Blocks} frei.");
    }

    [TestMethod]
    public void CopyFile_CancelInSecondBlock_LeavesNothing()
    {
        CreateSource(4 * Block);
        using var cancel = new CancellationTokenSource();
        int last = 0;
        var files = Service(block => { last = block; if (block == 2) cancel.Cancel(); return true; });
        files.operationToken = cancel.Token;
        Assert.ThrowsException<OperationCanceledException>(() => files.CopyFile("quelle", "kopie"));
        Assert.AreEqual(2, last, "Nach dem laufenden Block ist Schluss.");
        AssertNothingLeft();
        files.operationToken = CancellationToken.None;
        Assert.IsTrue(files.CopyFile("quelle", "kopie").IsOK(), "Danach ist derselbe Dienst wieder benutzbar.");
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CopyFile_FullDiskInSecondBlock_LeavesNothing(bool silent)
    {
        CreateSource(3 * Block);
        var files = Service(block => block != 2 || (silent ? false : throw new IOException("No space left on device")));
        var result = files.CopyFile("quelle", "kopie");
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, silent ? "Datentraeger voll?" : "No space left on device");
        AssertNothingLeft();
    }

    [DataTestMethod]
    [DataRow(4 * Block)]
    [DataRow(2 * Block)]
    public void CopyFile_SourceChangesLength_Fails(int newLength)
    {
        CreateSource(3 * Block);
        var files = Service(block =>
        {
            if (block == 2)
            {
                // FileShare.ReadWrite umgeht die Hostsperre; Cosmos kennt keine.
                using var change = new FileStream(Full("quelle"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                change.SetLength(newLength);
            }
            return true;
        });
        var result = files.CopyFile("quelle", "kopie");
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, "Quelle wurde waehrend des Kopierens geaendert");
        AssertNothingLeft();
    }

    [TestMethod]
    public void CopyFile_TargetAppearsMeanwhile_IsKeptWithItsRights()
    {
        CreateSource(2 * Block);
        var other = Service();
        var files = Service(block =>
        {
            if (block == 2) Assert.IsTrue(other.WriteText("kopie", "fremd").IsOK());
            return true;
        });
        Assert.IsFalse(files.CopyFile("quelle", "kopie").IsOK());
        Assert.AreEqual("fremd", other.ReadText("kopie").Value, "Inhalt und Rechteeintrag der neuen Datei bleiben.");
        Assert.AreEqual(2, Directory.GetFileSystemEntries(root).Length, "Die Temp-Datei muss entfernt sein.");
    }

    [TestMethod]
    public void CopyFile_RightsWithdrawnMeanwhile_Fails()
    {
        CreateSource(2 * Block);
        var files = Service(block => { if (block == 2) access.Lock(); return true; });
        Assert.IsFalse(files.CopyFile("quelle", "kopie").IsOK());
        AssertNothingLeft();
    }

    [TestMethod]
    public void CopyFile_HoldsTheWriteLeaseUntilTheEnd()
    {
        CreateSource(3 * Block);
        var gate = new MigrationWriteGate();
        var blocked = new List<bool>();
        var files = Service(_ => { blocked.Add(gate.TryBlock()); return true; }, gate.TryBeginWrite);
        Assert.IsTrue(files.CopyFile("quelle", "kopie").IsOK());
        Assert.IsTrue(blocked.Count >= 3 && !blocked.Contains(true), "Aushaengen muss waehrend des Kopierens scheitern.");
        Assert.IsTrue(gate.TryBlock(), "Danach ist das Laufwerk frei.");
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CopyFile_WithoutGeneralWriteLease_StillBlocksUnmount(bool rootProfile)
    {
        CreateSource(2 * Block);
        bool unmountable = false, rootLockable = false;
        string busy = "";
        var files = new FileService(root, access: access, session: new UserSession("alice", "alice", false, root))
        {
            TryBeginCopy = () => AppStorageGate.TryBeginCopy(rootProfile),
            OpenTemporary = path => new BlockStream(path, _ =>
            {
                unmountable |= AppStorageGate.TryBlock();
                if (rootProfile) rootLockable |= AppStorageGate.TryLockRoot();
                busy = AppStorageGate.BusyDescription;
                return true;
            }),
        };
        try
        {
            Assert.IsTrue(files.CopyFile("quelle", "kopie").IsOK());
            Assert.IsFalse(unmountable || rootLockable);
            Assert.AreEqual("Kopieren", busy);
            Assert.IsTrue(AppStorageGate.TryBlock(), "Danach ist das Laufwerk frei.");
            // Ausgehaengte Zusatzplatte: Auf dem Root geht cp weiter, im Datenprofil nicht.
            Assert.AreEqual(rootProfile, files.CopyFile("quelle", "zweite").IsOK());
        }
        finally
        {
            AppStorageGate.Release();
            AppStorageGate.ReleaseRoot();
        }
    }

    /// <summary>Der ganze Weg aus Auftrag, Dateidienst und Kontomomentaufnahme, angehalten im zweiten Block.</summary>
    [DataTestMethod]
    [DataRow("cancel")]
    [DataRow("stopall")]
    [DataRow("logout")]
    [DataRow("switch")]
    public void CopyJob_InterruptedInSecondBlock(string how)
    {
        byte[] data = CreateSource(4 * Block);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var session = new UserSession("alice", "alice", false, root);
        int last = 0;
        var files = new FileService(root, access: access, session: session)
        {
            OpenTemporary = path => new BlockStream(path, block =>
            {
                last = block;
                if (block != 2) return true;
                entered.Set();
                release.Wait(CancellationToken.None);
                return true;
            }),
        };
        var tasks = new BackgroundTaskService();
        var job = new FileJob(files, tasks);
        ResultErr? error = null;
        Assert.IsTrue(job.Start("cp", () => files.CopyFile("quelle", "kopie"), _ => Assert.Fail("Abbruch erwartet"), failure => error = failure).IsOK());
        Assert.IsTrue(entered.Wait(5000));
        Assert.AreEqual((Block, 4L * Block), files.CopyProgress);
        if (how == "cancel") job.Cancel();
        else if (how == "stopall") Assert.IsFalse(tasks.StopAll(0), "Die Energieaktion wartet auf den laufenden Block.");
        else
        {
            session.Logout();
            if (how == "switch")
            {
                // Ohne Poll kein Abbruch: Der Auftrag laeuft als das alte Konto zu Ende.
                session.Login("bob", "bob", false, root);
                release.Set();
                Assert.IsTrue(SpinWait.SpinUntil(() => tasks.Snapshot()[0].State == BackgroundTaskState.Completed, 5000));
                Assert.IsFalse(job.Poll(), "Das Ergebnis gehoert dem alten Konto und verfaellt.");
                Assert.IsTrue(access.IsOwner(Full("kopie"), "alice"));
                CollectionAssert.AreEqual(data, File.ReadAllBytes(Full("kopie")));
                return;
            }
            Assert.IsFalse(job.Poll());
        }
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { job.Poll(); return !job.IsBusy; }, 5000));
        Assert.AreEqual(2, last, "Nach dem laufenden Block ist Schluss.");
        if (how == "logout") Assert.IsNull(error);
        else Assert.AreSame(FileJob.Cancelled, error);
        AssertNothingLeft(how);
        Assert.AreEqual((0L, 0L), files.CopyProgress);
        Assert.IsTrue(tasks.StopAll(0));
    }

    // Der Pfadwaechter laeuft je Eintrag unter der Sperre und dient hier als Zeitpunkt "waehrend des Auflistens".
    private FileService Listing(Action<string> onEntry) => new(root, pathGuard: (path, _) =>
    {
        onEntry(Path.GetFileName(path));
        return ResultErr.CreateSuccess();
    });

    [TestMethod]
    public void Listings_SkipEntriesThatDisappearMeanwhile()
    {
        void Create() { foreach (string name in new[] { "a", "b", "c" }) File.WriteAllText(Full(name), "12"); Directory.CreateDirectory(Full("d")); }
        bool armed = true;
        // Verschwindet, sobald der erste Eintrag geprueft wird, also nach dem Holen der Namen.
        var files = Listing(name =>
        {
            if (!armed || name is not ("a" or "b" or "c" or "d")) return;
            armed = false;
            File.Delete(Full("b"));
            Directory.Delete(Full("d"));
        });
        Create();
        var listed = files.ListDirectory(".");
        Assert.IsTrue(listed.IsOK(), listed.Status.Message);
        CollectionAssert.AreEqual(new[] { Full("a"), Full("c") }, listed.Value!.Select(entry => entry.Path).ToArray());

        armed = true;
        Create();
        var found = files.FindEntries(".");
        Assert.IsTrue(found.IsOK(), found.Status.Message);
        CollectionAssert.AreEquivalent(new[] { Full("a"), Full("c") }, found.Value!.Select(entry => entry.Path).ToArray());

        Create();
        int checks = 0;
        var usage = Listing(name => { if (name == "b" && ++checks == 2) File.Delete(Full("b")); }).GetDirectorySize(".");
        Assert.IsTrue(usage.IsOK(), usage.Status.Message);
        Assert.AreEqual(4, usage.Value);
    }

    [TestMethod]
    public void Listings_FailWhenTheDirectoryItselfDisappears()
    {
        string folder = Full("ordner");
        bool armed = true;
        var files = Listing(name => { if (armed && name == "x") { armed = false; Directory.Delete(folder, true); } });
        foreach (Func<bool> list in new Func<bool>[]
        {
            () => files.ListEntries("ordner").IsOK(), () => files.ListDirectory("ordner").IsOK(),
            () => files.FindEntries("ordner").IsOK(), () => files.GetDirectorySize("ordner").IsOK(),
        })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "x"), "1");
            armed = true;
            Assert.IsFalse(list(), "Ein ausgehaengtes Laufwerk darf nicht wie ein leerer Ordner aussehen.");
        }
    }

    [TestMethod]
    public void Listings_ReleaseTheLockBetweenEntriesAndStopOnCancel()
    {
        for (int index = 0; index < 200; index++) File.WriteAllText(Full("n" + index), "");
        using var cancel = new CancellationTokenSource();
        int visited = 0, seen = -1;
        Thread other = new(() => StorageLock.Run(() => { seen = visited; cancel.Cancel(); }));
        var files = Listing(name =>
        {
            if (!name.StartsWith('n') || ++visited != 1) return;
            other.Start();
            Assert.IsTrue(SpinWait.SpinUntil(() => StorageLock.HasWaiters, 5000));
        });
        files.operationToken = cancel.Token;
        bool cancelled = false;
        try { files.ListDirectory("."); }
        catch (OperationCanceledException) { cancelled = true; }
        Assert.IsTrue(other.Join(5000));
        Assert.IsTrue(cancelled, "Der Abbruch muss zwischen zwei Eintraegen wirken.");
        Assert.IsTrue(seen is >= 1 and < 200, $"Sperre erst nach Eintrag {seen} frei.");
    }

    [TestMethod]
    public void CancelledOperations_DoNotStart()
    {
        CreateSource(1);
        var files = Service();
        files.operationToken = new CancellationToken(true);
        foreach (Action operation in new Action[]
        {
            () => files.ReadText("quelle"), () => files.WriteText("neu", "x"), () => files.Touch("neu"), () => files.CreateDirectory("neu"),
            () => files.DeleteFile("quelle"), () => files.MoveFile("quelle", "neu"), () => files.CopyFile("quelle", "neu"),
            () => files.ListEntries("."), () => files.FindEntries("."), () => files.GetDirectorySize("."), () => files.GetFileSize("quelle"),
        })
            Assert.ThrowsException<OperationCanceledException>(operation);
        AssertNothingLeft();
        Assert.IsFalse(access.Contains(Full("neu")));
    }

    [TestMethod]
    public void YieldToWaiters_DoesNothingUnderTheLock()
    {
        Thread other = new(() => StorageLock.Run(() => { }));
        StorageLock.Run(() =>
        {
            other.Start();
            Assert.IsTrue(SpinWait.SpinUntil(() => StorageLock.HasWaiters, 5000));
            StorageLock.YieldToWaiters();
            Assert.IsTrue(StorageLock.IsHeldByCurrentThread);
        });
        Assert.IsTrue(other.Join(5000));
        Assert.IsFalse(StorageLock.HasWaiters);
    }

    [TestMethod]
    public void TouchAndGrantFromTwoThreads_KeepTheRightsFileConsistent()
    {
        const int Rounds = 300;
        static PasswordHasher Hasher() => new(bytes => RandomNumberGenerator.Fill(bytes));
        var accounts = new AccountService(root, Hasher());
        var admin = accounts.CreateSession();
        Assert.IsTrue(accounts.PrepareRecovery(admin, "admin", "admin-password-123")().IsOK());
        Assert.IsTrue(accounts.PrepareCreateUser(admin, "alice", false, "alice-password-123")().IsOK());
        var files = new FileService(admin.HomeDirectory!, access: accounts.Access, session: admin);
        string shared = Path.Combine(admin.HomeDirectory!, "geteilt");
        Assert.IsTrue(files.Touch(shared).IsOK());

        Exception? failure = null;
        Thread Worker(Func<int, ResultErr> work) => new(() =>
        {
            try
            {
                for (int round = 0; round < Rounds; round++)
                    if (work(round) is var result && !result.IsOK()) throw new InvalidOperationException($"Runde {round}: {result.Message}");
            }
            catch (Exception exception) { failure ??= exception; }
        });
        Thread touch = Worker(round => files.Touch("t" + round));
        Thread grant = Worker(round => accounts.Grant(admin, shared, "alice", round % 2 == 0 ? FilePermission.Read : FilePermission.None));
        touch.Start(); grant.Start();
        touch.Join(); grant.Join();

        Assert.IsNull(failure, failure?.ToString());
        Assert.IsTrue(accounts.IsReady);
        var reloaded = new AccountService(root, Hasher());
        Assert.IsTrue(reloaded.Load().IsOK());
        Assert.AreEqual(accounts.Access.Serialize(), reloaded.Access.Serialize(), "Speicher und Platte muessen uebereinstimmen.");
        for (int round = 0; round < Rounds; round++)
            Assert.IsTrue(reloaded.Access.Contains(Path.Combine(admin.HomeDirectory!, "t" + round)));
    }

    private sealed class BlockStream(string path, Func<int, bool> onBlock) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1)
    {
        private int blocks;

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > 0 && onBlock(++blocks)) base.Write(buffer, offset, count);
        }
    }
}
