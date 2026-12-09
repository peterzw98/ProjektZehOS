using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Runtime;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class BootOptionsTests
{
    [TestMethod]
    public void Parse_Null_IsEmpty() => Assert.AreEqual(new BootOptions(null, false), BootOptions.Parse(null));

    [TestMethod]
    public void Parse_Cpus() => Assert.AreEqual(1, BootOptions.Parse("zehos.cpus=1").Cpus);

    [TestMethod]
    public void Parse_CpusAndSmt() => Assert.AreEqual(new BootOptions(4, true), BootOptions.Parse("quiet zehos.cpus=4 zehos.smt=off"));

    [TestMethod]
    [DataRow("zehos.cpus=0")]
    [DataRow("zehos.cpus=abc")]
    [DataRow("zehos.cpus=")]
    [DataRow("zehos.cpus=-1")]
    [DataRow("xzehos.cpus=2")]
    public void Parse_InvalidCpus_IsNull(string line) => Assert.IsNull(BootOptions.Parse(line).Cpus);

    [TestMethod]
    public void Parse_SmtOn_IsNotOff() => Assert.IsFalse(BootOptions.Parse("zehos.smt=on").SmtOff);

    [TestMethod]
    public void Parse_SmtWholeWordOnly() => Assert.IsFalse(BootOptions.Parse("xzehos.smt=off").SmtOff);

    [TestMethod]
    public void Parse_LinuxSmp_DefaultOn() => Assert.IsTrue(BootOptions.Parse("zehos.cpus=4").LinuxSmp);

    [TestMethod]
    public void Parse_LinuxSmp_EmptyLineOn() => Assert.IsTrue(BootOptions.Parse(null).LinuxSmp);

    [TestMethod]
    public void LinuxSmp_DefaultStructOn() => Assert.IsTrue(default(BootOptions).LinuxSmp);

    [TestMethod]
    [DataRow("zehos.linuxsmp=1", true)]
    [DataRow("zehos.linuxsmp=0", false)]
    [DataRow("zehos.linuxsmp=yes", true)]
    [DataRow("zehos.linuxsmp=0 zehos.linuxsmp=yes", false)]
    [DataRow("zehos.linuxsmp=1 zehos.linuxsmp=0", false)]
    [DataRow("zehos.linuxsmp=0 zehos.linuxsmp=1", true)]
    [DataRow("xzehos.linuxsmp=0", true)]
    public void Parse_LinuxSmp(string line, bool expected) => Assert.AreEqual(expected, BootOptions.Parse(line).LinuxSmp);

    [TestMethod]
    [DataRow("zehos.tlbtimeout=0", 0)]
    [DataRow("zehos.tlbtimeout=20000", 20000)]
    public void Parse_TlbTimeout(string line, int expected) => Assert.AreEqual(expected, BootOptions.Parse(line).TlbTimeoutMs);

    [TestMethod]
    [DataRow("zehos.tlbtimeout=-1")]
    [DataRow("zehos.tlbtimeout=")]
    [DataRow("zehos.tlbtimeout=5s")]
    public void Parse_InvalidTlbTimeout_IsNull(string line) => Assert.IsNull(BootOptions.Parse(line).TlbTimeoutMs);

    [TestMethod]
    public void Parse_ReadsSlotAndIgnoresInvalidValues()
    {
        Assert.IsNull(BootOptions.Parse(null).Slot);
        Assert.IsNull(BootOptions.Parse("zehos.cpus=2").Slot);
        Assert.AreEqual('a', BootOptions.Parse("zehos.slot=a").Slot);
        Assert.AreEqual('b', BootOptions.Parse("zehos.cpus=2 zehos.slot=b zehos.smt=off").Slot);
        Assert.AreEqual('b', BootOptions.Parse("zehos.slot=a zehos.slot=b").Slot, "Die letzte gueltige Angabe gilt.");
        Assert.AreEqual('a', BootOptions.Parse("zehos.slot=a zehos.slot=c").Slot, "Ungueltiges aendert nichts.");
        Assert.IsNull(BootOptions.Parse("zehos.slot=A").Slot);
        Assert.IsNull(BootOptions.Parse("zehos.slot=").Slot);
        Assert.IsNull(BootOptions.Parse("xzehos.slot=a").Slot);
        Assert.AreEqual(2, BootOptions.Parse("zehos.cpus=2 zehos.slot=b").Cpus, "Andere Schalter bleiben.");
    }
}
