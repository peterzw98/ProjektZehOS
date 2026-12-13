using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Update;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class UpdateIoTests
{
    [TestMethod]
    public void BinaryReplace_PreservesPreviousKernelAndRotatesBackup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "boot"));
        try
        {
            var files = new FileService(root);
            string path = Path.Combine(root, "boot/ProjektZeh.elf");
            File.WriteAllBytes(path, [1]);
            File.WriteAllBytes(path + ".bak", [0]);
            var target = new FileUpdateTarget(root);
            Assert.IsTrue(target.ReplaceKernel([2], true).IsOK());
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(path + ".bak"));
            CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(path));
            Assert.AreEqual("0.2.0\n", File.ReadAllText(Path.Combine(root, "boot/zehos-version.txt")));
            Assert.AreEqual(3, Directory.GetFiles(Path.Combine(root, "boot")).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void BinaryReplace_RenameFailureRestoresKernelAndExistingBackup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "kernel");
            File.WriteAllBytes(path, [1]);
            File.WriteAllBytes(path + ".bak", [0]);
            var files = new FileService(root, (source, destination, overwrite) =>
            {
                if (source.EndsWith(".tmp", StringComparison.Ordinal)) throw new IOException("Testfehler");
                File.Move(source, destination, overwrite);
            });
            Assert.IsFalse(files.WriteBytes(path, [2], true).IsOK());
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(new byte[] { 0 }, File.ReadAllBytes(path + ".bak"));
            Assert.AreEqual(2, Directory.GetFiles(root).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void HttpResponse_RejectsTruncationAndUnboundedOrEncodedBodies()
    {
        using var valid = Response("HTTP/1.0 200 OK\r\nContent-Length: 3\r\n\r\nabc");
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("abc"), HttpUpdateResponse.Read(valid, 3));
        foreach (string text in new[]
        {
            "HTTP/1.0 404 Missing\r\nContent-Length: 0\r\n\r\n",
            "HTTP/1.0 200 OK\r\n\r\n",
            "HTTP/1.0 200 OK\r\nContent-Length: 4\r\n\r\nabc",
            "HTTP/1.0 200 OK\r\nContent-Length: 5\r\n\r\nabcde",
            "HTTP/1.0 200 OK\r\nContent-Length: 1\r\nContent-Length: 1\r\n\r\na",
            "HTTP/1.0 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n",
            "HTTP/1.0 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: 1\r\n\r\na",
            "HTTP/1.0 200 OK\r\nX: " + new string('a', 8192) + "\r\nContent-Length: 0\r\n\r\n",
            "HTTP/1.0 200 OK\r\nX: \0\r\nContent-Length: 0\r\n\r\n"
        })
        {
            using var stream = Response(text);
            try
            {
                HttpUpdateResponse.Read(stream, 4);
                Assert.Fail("Ungueltige HTTP-Antwort wurde akzeptiert.");
            }
            catch (IOException) { }
        }
        // 404 eigens (PKG-B: fehlender catalog2 ist "keine nativen Pakete"), andere Ablehnungen nicht.
        using var missing = Response("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n");
        Assert.ThrowsException<FileNotFoundException>(() => HttpUpdateResponse.Read(missing, 4));
        using var denied = Response("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n");
        Assert.AreEqual(typeof(IOException), Assert.ThrowsException<IOException>(() => HttpUpdateResponse.Read(denied, 4)).GetType());
    }

    // K1b: isolierter Arbeitsordner fuer die Startplatztests; der Aufrufer loescht ihn.
    private static string SlotRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "boot", "limine"));
        return root;
    }

    private static string StateText(string root) => File.ReadAllText(Path.Combine(root, "boot", "zehos-slots.txt"));
    private static string ConfigText(string root) => File.ReadAllText(Path.Combine(root, "boot", "limine", "limine.conf"));
    private static byte[] Slot(string root, char slot) => File.ReadAllBytes(Path.Combine(root, "boot", "kernel-" + slot + ".elf"));

    [TestMethod]
    public void SlotUpdate_WritesInactiveSlotAndMakesItTheDefault()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('a', "0.1.0", "0.0.9", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('a'));
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.AreEqual("0.1.0", target.ReadVersion().Value);
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-version.txt")), "Mit Startplaetzen gibt es keinen Marker mehr.");
            var replaced = target.ReplaceKernel([2], true);
            Assert.IsTrue(replaced.IsOK(), replaced.Message);
            CollectionAssert.AreEqual(new byte[] { 1 }, Slot(root, 'a'), "Der laufende Platz bleibt unberuehrt.");
            CollectionAssert.AreEqual(new byte[] { 2 }, Slot(root, 'b'));
            Assert.AreEqual("zehos-slots 1\nactive=b\na=0.1.0\nb=0.2.0\ntrial=none\ntries=0\nrejected=none\nend\n", StateText(root));
            Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('b')), ConfigText(root));
            Assert.AreEqual("0.2.0", target.ReadVersion().Value);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_AfterManualFallbackReplacesTheBrokenSlot()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [9]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('b', "0.1.0", "0.2.0", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('b'));
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.AreEqual("0.2.0", target.ReadVersion().Value, "Der Updatedienst erkennt daran den Rueckfallstart.");
            Assert.IsTrue(target.WriteVersion("0.2.1").IsOK());
            Assert.IsTrue(target.ReplaceKernel([3], false).IsOK());
            CollectionAssert.AreEqual(new byte[] { 1 }, Slot(root, 'a'));
            CollectionAssert.AreEqual(new byte[] { 3 }, Slot(root, 'b'));
            Assert.AreEqual("zehos-slots 1\nactive=b\na=0.1.0\nb=0.2.1\ntrial=none\ntries=0\nrejected=none\nend\n", StateText(root));
            Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('b')), ConfigText(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_MigratesTheOldLayout()
    {
        foreach (bool fromMain in new[] { true, false })
        {
            string root = SlotRoot();
            try
            {
                string boot = Path.Combine(root, "boot");
                File.WriteAllBytes(Path.Combine(boot, "ProjektZeh.elf"), [1]);
                File.WriteAllBytes(Path.Combine(boot, "ProjektZeh.elf.bak"), [7]);
                File.WriteAllText(Path.Combine(boot, "zehos-version.txt"), "0.1.0\n");
                File.WriteAllText(Path.Combine(boot, "limine", "limine.conf"), "alt\n");
                var target = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");
                Assert.AreEqual("0.1.0\n", target.ReadVersion().Value);
                Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
                Assert.AreEqual("0.1.0\n", File.ReadAllText(Path.Combine(boot, "zehos-version.txt")));
                var replaced = target.ReplaceKernel([2], fromMain);
                Assert.IsTrue(replaced.IsOK(), replaced.Message);
                CollectionAssert.AreEqual(new byte[] { fromMain ? (byte)1 : (byte)7 }, Slot(root, 'a'));
                CollectionAssert.AreEqual(new byte[] { 2 }, Slot(root, 'b'));
                Assert.AreEqual("zehos-slots 1\nactive=b\na=0.1.0\nb=0.2.0\ntrial=none\ntries=0\nrejected=none\nend\n", StateText(root));
                Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('b')), ConfigText(root));
                Assert.IsFalse(File.Exists(Path.Combine(boot, "ProjektZeh.elf")));
                Assert.IsFalse(File.Exists(Path.Combine(boot, "ProjektZeh.elf.bak")));
                Assert.IsFalse(File.Exists(Path.Combine(boot, "zehos-version.txt")));
            }
            finally { Directory.Delete(root, true); }
        }
    }

    [TestMethod]
    public void SlotUpdate_RefusesWithoutUsableState()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            var missing = target.ReplaceKernel([2], true);
            Assert.IsFalse(missing.IsOK());
            StringAssert.Contains(missing.Message, "Zustandsdatei der Startplaetze fehlt");

            File.WriteAllText(Path.Combine(root, "boot", "zehos-slots.txt"), "kaputt\n");
            Assert.IsFalse(target.ReadVersion().IsOK());
            var invalid = target.ReplaceKernel([2], true);
            Assert.IsFalse(invalid.IsOK());
            StringAssert.Contains(invalid.Message, "Zustandsdatei der Startplaetze ist ungueltig");
            CollectionAssert.AreEqual(new byte[] { 0 }, Slot(root, 'b'));

            var noVersion = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            StringAssert.Contains(noVersion.ReplaceKernel([2], true).Message, "Version fuer den Startplatz fehlt");

            File.Delete(Path.Combine(root, "boot", "zehos-slots.txt"));
            var live = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");
            Assert.IsTrue(live.WriteVersion("0.2.0").IsOK());
            Assert.IsTrue(live.ReplaceKernel([5], true).IsOK());
            CollectionAssert.AreEqual(new byte[] { 5 }, File.ReadAllBytes(Path.Combine(root, "boot", "ProjektZeh.elf")));
            Assert.AreEqual("0.2.0\n", File.ReadAllText(Path.Combine(root, "boot", "zehos-version.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-slots.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_RetryAfterInterruptedLegacyMigrationUsesMarkerAndRunningBackup()
    {
        string root = SlotRoot();
        try
        {
            string boot = Path.Combine(root, "boot");
            File.WriteAllBytes(Path.Combine(boot, "ProjektZeh.elf"), [9]);
            File.WriteAllBytes(Path.Combine(boot, "ProjektZeh.elf.bak"), [1]);
            File.WriteAllText(Path.Combine(boot, "zehos-version.txt"), "0.2.0\n");
            File.WriteAllBytes(Path.Combine(boot, "zehos-slots.txt"), new BootSlots('a', "0.1.0", "0.3.0", null, 0, null).Format());
            File.WriteAllText(Path.Combine(boot, "limine", "limine.conf"), "old layout\n");
            var target = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");

            Assert.AreEqual("0.2.0\n", target.ReadVersion().Value, "Der alte Marker bleibt massgeblich, solange kein Slot gemeldet wird.");
            Assert.IsTrue(target.WriteVersion("0.3.0").IsOK());
            var retried = target.ReplaceKernel([3], rotateBackup: false);

            Assert.IsTrue(retried.IsOK(), retried.Message);
            CollectionAssert.AreEqual(new byte[] { 1 }, Slot(root, 'a'), "Der laufende Kernel aus .bak kommt nach A.");
            CollectionAssert.AreEqual(new byte[] { 3 }, Slot(root, 'b'));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_DoesNotUseIsoFallbackWhenStateOrPathGuardBlocksSource()
    {
        string root = SlotRoot();
        try
        {
            var state = new BootSlots('a', "0.1.0", "0.0.9", null, 0, null);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), state.Format());
            var installed = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");
            Assert.IsTrue(installed.WriteVersion("0.2.0").IsOK());
            var missingSource = installed.ReplaceKernel([5], true);
            Assert.IsFalse(missingSource.IsOK());
            Assert.AreEqual(ResultCode.NotFound, missingSource.Code);
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "ProjektZeh.elf")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-version.txt")));

            File.Delete(Path.Combine(root, "boot", "zehos-slots.txt"));
            File.WriteAllBytes(Path.Combine(root, "boot", "ProjektZeh.elf.bak"), [7]);
            var wrongLegacySource = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0");
            Assert.IsTrue(wrongLegacySource.WriteVersion("0.2.0").IsOK());
            var missingRunningKernel = wrongLegacySource.ReplaceKernel([8], rotateBackup: true);
            Assert.IsFalse(missingRunningKernel.IsOK());
            Assert.AreEqual(ResultCode.NotFound, missingRunningKernel.Code);
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "ProjektZeh.elf")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-version.txt")));

            File.Delete(Path.Combine(root, "boot", "ProjektZeh.elf.bak"));
            var guarded = new FileUpdateTarget(root, slots: true, runningSlot: null, runningVersion: "0.1.0",
                pathGuard: (path, _) => path.EndsWith("ProjektZeh.elf", StringComparison.Ordinal)
                    ? ResultErr.CreateFailure(ResultCode.Failure, "guard blocked") : ResultErr.CreateSuccess());
            Assert.IsTrue(guarded.WriteVersion("0.2.0").IsOK());
            var rejected = guarded.ReplaceKernel([6], true);
            Assert.IsFalse(rejected.IsOK());
            Assert.AreEqual(ResultCode.Failure, rejected.Code);
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "zehos-version.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(root, "boot", "ProjektZeh.elf")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_WorksWithTheUnchangedTargetLifecycle()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('a', "0.1.0", "0.0.9", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('a'));
            var target = new FileUpdateTarget(root, slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            Assert.IsTrue(target.ReplaceKernel(Encoding.ASCII.GetBytes(new string('x', 42)), rotateBackup: true).IsOK());
            Assert.IsTrue(target.Persist().IsOK());
            Assert.AreEqual(42, Slot(root, 'b').Length);
            Assert.AreEqual("0.2.0", target.ReadVersion().Value);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_StopsBeforeNextWriteWhenPersistFails()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [0]);
            var state = new BootSlots('a', "0.1.0", "0.0.9", null, 0, null);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), state.Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('a'));
            var target = new FileUpdateTarget(root, persist: () => ResultErr.CreateFailure(ResultCode.Failure, "sync failed"),
                slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());

            var replaced = target.ReplaceKernel([2], rotateBackup: true);

            Assert.IsFalse(replaced.IsOK());
            Assert.AreEqual("sync failed", replaced.Message);
            CollectionAssert.AreEqual(new byte[] { 0 }, Slot(root, 'b'), "Der Zielkernel darf vor erfolgreichem Sync nicht geschrieben werden.");
            Assert.AreEqual(Encoding.UTF8.GetString(BootSlotConfig.Text('a')), ConfigText(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SlotUpdate_RestoresRunningDefaultWhenStateMatchesButLimineDoesNot()
    {
        string root = SlotRoot();
        try
        {
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-a.elf"), [1]);
            File.WriteAllBytes(Path.Combine(root, "boot", "kernel-b.elf"), [9]);
            File.WriteAllBytes(Path.Combine(root, "boot", "zehos-slots.txt"), new BootSlots('a', "0.1.0", "0.2.0", null, 0, null).Format());
            File.WriteAllBytes(Path.Combine(root, "boot", "limine", "limine.conf"), BootSlotConfig.Text('b'));
            string runningConfig = Encoding.UTF8.GetString(BootSlotConfig.Text('a'));
            string configPath = Path.Combine(root, "boot", "limine", "limine.conf");
            var target = new FileUpdateTarget(root,
                persist: () => File.ReadAllText(configPath) == runningConfig
                    ? ResultErr.CreateFailure(ResultCode.Failure, "sync after restoring running default failed")
                    : ResultErr.CreateSuccess(),
                slots: true, runningSlot: 'a', runningVersion: "0.1.0");
            Assert.IsTrue(target.WriteVersion("0.2.1").IsOK());

            var replaced = target.ReplaceKernel([2], rotateBackup: true);

            Assert.IsFalse(replaced.IsOK());
            Assert.AreEqual("sync after restoring running default failed", replaced.Message);
            Assert.AreEqual(runningConfig, ConfigText(root));
            CollectionAssert.AreEqual(new byte[] { 9 }, Slot(root, 'b'), "Der Zielkernel bleibt bis zum erfolgreichen Sync unveraendert.");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void Endpoint_RejectsRequestsAndInvalidPorts()
    {
        Assert.IsTrue(UpdateEndpoint.TryParse("mirror.example:8080", out var endpoint));
        Assert.AreEqual("mirror.example:8080", endpoint!.ToString());
        foreach (string invalid in new[] { "http://mirror", "mirror/path", "mirror:0", "mirror:65536", "mirror\r\nHost:x", "-mirror", "mirror:", "a..b" })
            Assert.IsFalse(UpdateEndpoint.TryParse(invalid, out _));
    }

    private static MemoryStream Response(string text) => new(Encoding.ASCII.GetBytes(text));
}
