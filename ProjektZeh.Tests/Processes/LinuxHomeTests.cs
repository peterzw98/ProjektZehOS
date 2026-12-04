using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage.AppSave;
using E = ProjektZeh.Processes.Vfs.LinuxErrno;
using Fs = ProjektZeh.Processes.Vfs.LinuxFileSystem;

namespace ProjektZeh.Tests.Processes;

/// <summary>N7-home: dauerhaftes ~/.&lt;paket&gt; und ~/Downloads (LinuxHome, MountPointStore).</summary>
[TestClass]
public sealed class LinuxHomeTests
{
    private static readonly string[] HomeListing = [".ladybird", "Downloads", "x"];
    private static readonly string[] PeterOnly = ["peter"];
    private string disk = "";

    private sealed class Sink : ILinuxDescriptor
    {
        public long Write(ReadOnlySpan<byte> data) => data.Length;
    }

    [TestMethod]
    public void RefusedNoticeNamesReasonOnOneBoundedLine()
    {
        string notice = LinuxHome.RefusedNotice("Downloads: zu viele Eintraege (4097)");
        StringAssert.Contains(notice, "zu viele Eintraege (4097)");

        string longNotice = LinuxHome.RefusedNotice("a\nb\r\n" + new string('x', 500) + " Ende");
        Assert.IsFalse(longNotice.Contains('\n') || longNotice.Contains('\r'));
        Assert.AreEqual(LinuxHome.NoticeMaxLength, longNotice.Length);
        Assert.IsTrue(longNotice.StartsWith("Start ohne Benutzerordner: ...", StringComparison.Ordinal));
        Assert.IsTrue(longNotice.EndsWith(" Ende", StringComparison.Ordinal), "der Grund am Ende bleibt, der Anfang fällt weg");

        // Meldung des Dateidienstes: nur der Text, und bei langem Pfad bleibt der eigentliche Grund lesbar.
        string denied = LinuxHome.RefusedNotice("cause='ProcessRootDenied' message='/data/home/" + new string('n', 120)
            + "/Downloads ist als Prozesswurzel gesperrt: mehr als 4096 Einträge.'");
        Assert.IsFalse(denied.Contains("cause="), denied);
        Assert.IsTrue(denied.EndsWith("gesperrt: mehr als 4096 Einträge.", StringComparison.Ordinal), denied);
        Assert.AreEqual(LinuxHome.NoticeMaxLength, denied.Length);
        Assert.AreEqual("Start ohne Benutzerordner: kurz", LinuxHome.RefusedNotice("cause='X' message='kurz'"));
    }

    [TestInitialize]
    public void Create() => disk = Directory.CreateTempSubdirectory("zehos-home-").FullName;

    [TestCleanup]
    public void Delete()
    {
        if (Directory.Exists(disk)) Directory.Delete(disk, true);
    }

    /// <summary>Wurzel wie im Kernel: Speicher darunter mit /home/peter und /tmp, darauf beide Ordner aus dem Home auf der "Platte".</summary>
    private (ILinuxFileStore Store, Fs Fs) Root(long downloadsQuota = LinuxHome.DownloadsQuotaBytes)
    {
        if (OperatingSystem.IsWindows())
        {
            // DirectoryFileStore.Open verlangt einen Pfad mit '/' wie im Kernel; der Windows-Temp-Ordner ist keiner.
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        var below = new MemoryFileStore();
        Assert.AreEqual(0, below.CreateDirectory("home", 0x1ED));
        Assert.AreEqual(0, below.CreateDirectory("home/peter", 0x1ED));
        Assert.AreEqual(0, below.CreateDirectory("tmp", 0x1FF));
        ILinuxFileStore store = below;
        foreach (LinuxHomeFolder folder in LinuxHome.Folders("ladybird"))
        {
            long quota = folder.Name == LinuxHome.DownloadsFolder ? downloadsQuota : folder.QuotaBytes;
            var opened = DirectoryFileStore.Open(Path.Combine(disk, folder.Name), new HostLinuxDiskLinks(), StringComparison.Ordinal, quotaBytes: quota);
            Assert.IsTrue(opened.IsOK(), opened.Status.Message);
            store = new MountPointStore(store, "home/peter/" + folder.Name, opened.Value!);
        }

        return (store, new Fs(store, new Sink()));
    }

    private static void WriteFile(Fs fs, string path, string text)
    {
        Assert.AreEqual(0L, fs.Open(path, Fs.OCreat | Fs.OWrOnly | Fs.OTrunc, 0x1A4, out ILinuxFile? file), path);
        byte[] data = Encoding.UTF8.GetBytes(text);
        Assert.AreEqual((long)data.Length, file!.Write(data));
        file.Close();
    }

    private static string ReadFile(Fs fs, string path)
    {
        Assert.AreEqual(0L, fs.Open(path, Fs.ORdOnly, 0, out ILinuxFile? file), path);
        var all = new List<byte>();
        var buf = new byte[64];
        long n;
        while ((n = file!.Read(buf)) > 0)
        {
            all.AddRange(buf.AsSpan(0, (int)n).ToArray());
        }

        file.Close();
        return Encoding.UTF8.GetString(all.ToArray());
    }

    [TestMethod]
    public void FoldersAreProfileOfThePackageAndDownloads()
    {
        LinuxHomeFolder[] folders = LinuxHome.Folders("ladybird");
        Assert.AreEqual(2, folders.Length);
        Assert.AreEqual(".ladybird", folders[0].Name, "B5 erwartet ~/.ladybird");
        Assert.AreEqual("Downloads", folders[1].Name);
        Assert.AreEqual(64L << 20, folders[1].QuotaBytes, "Downloads: 64 MiB (Entscheid lead1)");
        Assert.AreEqual(".anderes", LinuxHome.Folders("anderes")[0].Name, "ein anderes Paket sieht nie das Ladybird-Profil");
    }

    [TestMethod]
    public void NamesFollowAccountRules()
    {
        Assert.IsTrue(LinuxHome.IsValidName("peter"));
        Assert.IsTrue(LinuxHome.IsValidName("A_b-9"));
        Assert.IsTrue(LinuxHome.IsValidName(new string('x', 32)));
        Assert.IsFalse(LinuxHome.IsValidName(new string('x', 33)));
        Assert.IsFalse(LinuxHome.IsValidName(""));
        Assert.IsFalse(LinuxHome.IsValidName(null));
        Assert.IsFalse(LinuxHome.IsValidName(".."));
        Assert.IsFalse(LinuxHome.IsValidName("a/b"));
        Assert.IsFalse(LinuxHome.IsValidName("a b"));
    }

    [TestMethod]
    public void HomeReplacesDefaultAndAddsXdgInMemory()
    {
        Assert.IsTrue(LinuxHome.WithHome(LinuxRunEnvironment.Defaults, "peter", out string[] env));
        CollectionAssert.Contains(env, "HOME=/home/peter");
        CollectionAssert.DoesNotContain(env, "HOME=/");
        CollectionAssert.Contains(env, "XDG_DATA_HOME=/.local/share");
        CollectionAssert.Contains(env, "XDG_CONFIG_HOME=/.config");
        CollectionAssert.Contains(env, "XDG_CACHE_HOME=" + LinuxRunEnvironment.CacheDir);
        Assert.AreEqual(Array.IndexOf(LinuxRunEnvironment.Defaults, "HOME=/"), Array.IndexOf(env, "HOME=/home/peter"), "an derselben Stelle");
        Assert.AreEqual("HOME=/", LinuxRunEnvironment.Defaults[3], "Standard unverändert");
    }

    [TestMethod]
    public void OwnHomeOrXdgValueStays()
    {
        Assert.IsTrue(LinuxRunEnvironment.Split(["HOME=/x", "/usr/bin/a"], out string[] own, out _, out _));
        Assert.IsFalse(LinuxHome.WithHome(own, "peter", out string[] unchanged));
        Assert.AreSame(own, unchanged);

        Assert.IsTrue(LinuxRunEnvironment.Split(["XDG_CONFIG_HOME=/cfg", "/usr/bin/a"], out string[] xdg, out _, out _));
        Assert.IsTrue(LinuxHome.WithHome(xdg, "peter", out string[] env));
        CollectionAssert.Contains(env, "XDG_CONFIG_HOME=/cfg");
        CollectionAssert.DoesNotContain(env, "XDG_CONFIG_HOME=/.config");
        Assert.IsFalse(LinuxHome.WithHome(LinuxRunEnvironment.Defaults, "a/b", out _), "ungültiger Name: kein Home");
    }

    [TestMethod]
    public void BookmarksPatternPersistsOnDisk()
    {
        (_, Fs fs) = Root();
        // Ablauf aus B5: Sperre per mkdir, Temp schreiben, rename über das Original, Sperre weg.
        Assert.AreEqual(0L, fs.Mkdir("/home/peter/.ladybird/lesezeichen.lock", 0x1ED));
        Assert.AreEqual(-E.EEXIST, fs.Mkdir("/home/peter/.ladybird/lesezeichen.lock", 0x1ED), "zweite Sperre scheitert");
        WriteFile(fs, "/home/peter/.ladybird/lesezeichen.tsv", "alt\n");
        WriteFile(fs, "/home/peter/.ladybird/lesezeichen.tsv.tmp", "neu\n");
        Assert.AreEqual(0L, fs.Rename("/home/peter/.ladybird/lesezeichen.tsv.tmp", "/home/peter/.ladybird/lesezeichen.tsv"));
        Assert.AreEqual(0L, fs.Rmdir("/home/peter/.ladybird/lesezeichen.lock"));
        Assert.AreEqual("neu\n", ReadFile(fs, "/home/peter/.ladybird/lesezeichen.tsv"));
        Assert.AreEqual("neu\n", File.ReadAllText(Path.Combine(disk, ".ladybird", "lesezeichen.tsv")), "liegt auf der Platte");
        Assert.IsFalse(File.Exists(Path.Combine(disk, ".ladybird", "lesezeichen.tsv.tmp")));

        // Nächster Lauf: neue Wurzel, dieselben Ordner.
        (_, Fs again) = Root();
        Assert.AreEqual("neu\n", ReadFile(again, "/home/peter/.ladybird/lesezeichen.tsv"));
    }

    [TestMethod]
    public void RestOfHomeStaysInMemory()
    {
        (_, Fs fs) = Root();
        WriteFile(fs, "/home/peter/notiz", "fluechtig");
        WriteFile(fs, "/home/peter/Downloads/datei.bin", "da");
        Assert.AreEqual("da", File.ReadAllText(Path.Combine(disk, "Downloads", "datei.bin")));
        Assert.IsFalse(File.Exists(Path.Combine(disk, "notiz")), "nur die zwei Ordner gehen auf die Platte");
        (_, Fs again) = Root();
        Assert.AreEqual(-E.ENOENT, again.Open("/home/peter/notiz", Fs.ORdOnly, 0, out _));
    }

    [TestMethod]
    public void ParentListsBothMountsAndMountsAreBusy()
    {
        (ILinuxFileStore store, Fs fs) = Root();
        WriteFile(fs, "/home/peter/x", "1");
        Assert.AreEqual(0L, store.List("home/peter", out string[] names));
        CollectionAssert.AreEqual(HomeListing, names);
        Assert.AreEqual(0L, store.List("home", out string[] home));
        CollectionAssert.AreEqual(PeterOnly, home, "nur der Elternordner listet die Einhängung");

        Assert.AreEqual(-E.EXDEV, fs.Rename("/home/peter/x", "/home/peter/Downloads/x"));
        WriteFile(fs, "/home/peter/Downloads/d", "2");
        Assert.AreEqual(-E.EXDEV, fs.Rename("/home/peter/Downloads/d", "/home/peter/.ladybird/d"), "zwei Einhängungen sind zwei Geräte");
        Assert.AreEqual(-E.EBUSY, fs.Rename("/home/peter/Downloads", "/tmp/D"));
        Assert.AreEqual(-E.EBUSY, fs.Rename("/home/peter", "/tmp/p"), "Elternordner der Einhängung");
        Assert.AreEqual(-E.EBUSY, fs.Rename("/home", "/tmp/h"));
        Assert.AreEqual(-E.EBUSY, fs.Rmdir("/home/peter/.ladybird"));
        Assert.AreNotEqual(0L, fs.Rmdir("/home/peter"));
        Assert.AreEqual(0L, store.Lookup("home/peter/Downloadsx", out LinuxStoreNode other), "Namensanfang ist keine Einhängung");
        Assert.AreEqual(LinuxNodeKind.Missing, other.Kind);
        Assert.AreEqual(0L, fs.Rename("/home/peter/Downloads/d", "/home/peter/Downloads/e"), "innen umbenennen geht");
    }

    [TestMethod]
    public void DownloadsQuotaLimitsGrowthPerStart()
    {
        (_, Fs fs) = Root(downloadsQuota: (1 << 20) + DirectoryFileStore.EntryCostBytes);
        Assert.AreEqual(0L, fs.Open("/home/peter/Downloads/gross", Fs.OCreat | Fs.OWrOnly, 0x1A4, out ILinuxFile? file));
        Assert.AreEqual(1L << 20, file!.Write(new byte[(1 << 20) + 1]), "bis zum Kontingent gekürzt");
        Assert.AreEqual(-E.ENOSPC, file.Write(new byte[1]));
        file.Close();
        WriteFile(fs, "/home/peter/.ladybird/p", "eigenes Kontingent");
    }

    [TestMethod]
    public void MountPathMustBeCanonical()
    {
        var below = new MemoryFileStore();
        Assert.ThrowsException<ArgumentException>(() => new MountPointStore(below, "/home/a", below));
        Assert.ThrowsException<ArgumentException>(() => new MountPointStore(below, "home//a", below));
        Assert.ThrowsException<ArgumentException>(() => new MountPointStore(below, "home/../a", below));
        Assert.ThrowsException<ArgumentException>(() => new MountPointStore(below, "", below));
    }

    private static UserSession Session(string id, string name) => new(id, name, false, "/data/home/" + name);

    /// <summary>
    /// Astra-Review #862, Befund 1: Home und /save richten sich nach der Sitzung des Aufrufers (Terminal als zweites Konto), nicht nach
    /// einem festen Desktopkonto. Die Platzhalter des Kernels bilden das ab; Gegenstück im Kernel ist PrepareLinuxHome/SaveRootPathFor.
    /// </summary>
    [TestMethod]
    public void HomeAndSavePathsFollowTheCallersSession()
    {
        var desktop = Session("u1", "anna");
        var terminal = Session("u2", "ben");
        var oldPrepare = LinuxHome.Prepare;
        var oldRoot = AppSaveEnvironment.RootPathFor;
        try
        {
            LinuxHome.Prepare = (session, _) => ResultObjectFactory.CreateSuccess(
                new LinuxHomeAccount(session.UserName!, session.HomeDirectory!, StringComparison.Ordinal, session, session.UserId!));
            AppSaveEnvironment.RootPathFor = (session, id) => "/data/.zehos-apps/" + id + "/" + session.UserId;

            var a = LinuxHome.Prepare(desktop, [])!.Value!;
            var b = LinuxHome.Prepare(terminal, [])!.Value!;
            Assert.AreEqual("/data/home/anna", a.Directory);
            Assert.AreEqual("/data/home/ben", b.Directory);
            Assert.AreSame(terminal, b.Session, "das Konto merkt sich die Sitzung des Aufrufers");
            Assert.AreNotEqual(AppSaveEnvironment.RootPathFor(desktop, "ladybird"), AppSaveEnvironment.RootPathFor(terminal, "ladybird"));
        }
        finally
        {
            LinuxHome.Prepare = oldPrepare;
            AppSaveEnvironment.RootPathFor = oldRoot;
        }
    }

    [TestMethod]
    public void AdoptionOnlyForTheSessionThatStartedTheRun()
    {
        var terminal = Session("u2", "ben");
        var account = new LinuxHomeAccount("ben", "/data/home/ben", StringComparison.Ordinal, terminal, "u2");
        Assert.IsTrue(LinuxHome.StillLoggedIn(account));

        terminal.Logout();
        Assert.IsFalse(LinuxHome.StillLoggedIn(account), "abgemeldet");

        terminal.Login("u3", "carla", false, "/data/home/carla");
        Assert.IsFalse(LinuxHome.StillLoggedIn(account), "anderes Konto in derselben Sitzung");

        terminal.Login("u2", "ben", false, "/data/home/ben/");
        Assert.IsTrue(LinuxHome.StillLoggedIn(account), "wieder dasselbe Konto: der Lauf darf zugeordnet werden");
    }

    [TestMethod]
    public void FatHomeUnterWurzelMitGrossKleinschreibungGibtJederSchreibweiseDieselbeIdentitaet()
    {
        // Review #862 Befund 9: Der Mount übernahm die Namensregel der Wurzel (Ordinal); dieselbe Datei im FAT-Home bekam je Schreibweise
        // eigene Inodenummern und Knoten (Sperren, MAP_SHARED-Seiten).
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Die Wurzel ist ein Pfad mit '/' wie im Kernel.");
        }

        var below = new MemoryFileStore();
        Assert.AreEqual(0, below.CreateDirectory("home", 0x1ED));
        Assert.AreEqual(0, below.CreateDirectory("home/peter", 0x1ED));
        Directory.CreateDirectory(Path.Combine(disk, "fat"));
        var fat = DirectoryFileStore.Open(Path.Combine(disk, "fat"), new HostLinuxDiskLinks(), StringComparison.OrdinalIgnoreCase);
        Assert.IsTrue(fat.IsOK(), fat.Status.Message);
        var store = new MountPointStore(below, "home/peter/.ladybird", fat.Value!);
        var fs = new Fs(store, new Sink());

        Assert.AreEqual(fs.InodeOf("home/peter/.ladybird/prefs/a.json"), fs.InodeOf("home/peter/.ladybird/PREFS/A.Json"));
        Assert.AreEqual(store.NameKey("home/peter/.ladybird"), store.NameKey("home/peter/.ladybird/x")[..^2], "teilbar am '/'");
        LinuxFileNode lower = fs.AttachNode("home/peter/.ladybird/a.json");
        LinuxFileNode upper = fs.AttachNode("home/peter/.ladybird/A.JSON");
        Assert.AreSame(lower, upper, "ein Knoten je Datei, gleich welche Schreibweise");

        // Gegenproben: Der Weg zum Mount und die Wurzel unterscheiden weiter Groß-/Kleinschreibung.
        Assert.AreNotEqual(fs.InodeOf("home/peter/x"), fs.InodeOf("home/peter/X"));
        Assert.AreNotEqual(fs.InodeOf("home/peter/.ladybird/a"), fs.InodeOf("home/peter/.LADYBIRD/a"), "außerhalb des Mounts");
        Assert.AreNotSame(fs.AttachNode("home/x"), fs.AttachNode("home/X"));
    }
}
