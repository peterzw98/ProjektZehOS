using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Installer;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class InstallJobTests
{
    [TestMethod]
    public void CopiesInChunksAndWritesBootConfigurationLast()
    {
        var target = new Target();
        var job = new InstallJob(target, new byte[3], new byte[140000], "0.1.0");
        int previousPercent = 0;
        while (!job.IsCompleted)
        {
            Assert.IsTrue(job.Step().IsOK());
            Assert.IsTrue(job.Percent >= previousPercent);
            previousPercent = job.Percent;
        }
        Assert.AreEqual(100, job.Percent);
        Assert.AreEqual(3, target.KernelChunks);
        Assert.AreEqual(Encoding.UTF8.GetString(Update.BootSlotConfig.Text('a')), target.Config);
        StringAssert.StartsWith(target.Config!, "timeout: 3\ndefault_entry: 1\n");
        CollectionAssert.AreEqual(new[] { "/ZehOS (Platz A)", "/ZehOS (Platz B)" },
            Array.FindAll(target.Config!.Split('\n'), line => line.StartsWith('/')));
        CollectionAssert.AreEqual(new[] { "/EFI/BOOT/BOOTX64.EFI", "/boot/kernel-a.elf", "/boot/kernel-b.elf", "/boot/zehos-slots.txt" },
            target.Paths.Distinct().Take(4).ToArray());
        Assert.AreEqual("zehos-slots 1\nactive=a\na=0.1.0\nb=0.1.0\ntrial=none\ntries=0\nrejected=none\nend\n", target.State);
        Assert.AreEqual("/boot/limine/limine.conf", target.Paths[^1]);
    }

    [TestMethod]
    public void FailureStopsSubsequentWrites()
    {
        var target = new Target { FailFormat = true };
        var job = new InstallJob(target, [1], [2], "0.1.0");
        Assert.IsTrue(job.Step().IsOK());
        Assert.IsFalse(job.Step().IsOK());
        Assert.IsFalse(job.Step().IsOK());
        Assert.AreEqual(0, target.Paths.Count);
        Assert.AreEqual(1, target.FormatCalls);
    }

    private sealed class Target : IInstallTarget
    {
        public bool FailFormat { get; init; }
        public int KernelChunks { get; private set; }
        public string? Config { get; private set; }
        public string? State { get; private set; }
        public List<string> Paths { get; } = [];
        public ResultErr Abort() => ResultErr.CreateSuccess();
        public ResultErr Complete() => ResultErr.CreateSuccess();
        public ResultErr Partition() => ResultErr.CreateSuccess();
        public int FormatCalls { get; private set; }
        public ResultErr Format()
        {
            FormatCalls++;
            return FailFormat ? ResultErr.CreateFailure(ResultCode.Failure, "Format") : ResultErr.CreateSuccess();
        }
        public ResultErr WriteFileChunk(string path, byte[] data, int offset, int count, bool first, bool last)
        {
            Paths.Add(path);
            if (path == "/boot/kernel-a.elf") KernelChunks++;
            if (path == "/boot/zehos-slots.txt") State = Encoding.UTF8.GetString(data, offset, count);
            if (path == "/boot/limine/limine.conf") Config = Encoding.UTF8.GetString(data, offset, count);
            Assert.IsTrue(count <= 65536);
            return ResultErr.CreateSuccess();
        }
    }
}
