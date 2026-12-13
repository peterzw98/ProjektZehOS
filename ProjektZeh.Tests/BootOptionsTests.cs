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
    [DataRow(null, false)]
    [DataRow("", false)]
    [DataRow("zehos.cpus=2", false)]
    [DataRow("zehos.cpu0=aus", true)]
    [DataRow("zehos.cpu0=programme", false)]
    [DataRow("zehos.cpu0=Aus", false)]
    [DataRow("zehos.cpu0=alles", false)]
    [DataRow("zehos.cpu0=aus zehos.cpu0=x", true)]
    [DataRow("zehos.cpu0=aus zehos.cpu0=programme", false)]
    [DataRow("zehos.cpu0=programme zehos.cpu0=aus", true)]
    public void Parse_Cpu0Reserved(string? line, bool expected) => Assert.AreEqual(expected, BootOptions.Parse(line).Cpu0Reserved);

    [TestMethod]
    public void Default_ProgramsOnCpu0() => Assert.IsFalse(default(BootOptions).Cpu0Reserved);

    [TestMethod]
    // Eine Worker-CPU, die nicht CPU 0 ist (smp2, zehos.cpus=2, smt=off auf zwei Kernen): Programme rechnen auf CPU 0 mit.
    [DataRow("", 1, false, true)]
    [DataRow("zehos.cpu0=aus", 1, false, false)]
    // Eine CPU oder zehos.cpus=1: CPU 0 ist schon die Worker-CPU.
    [DataRow("", 1, true, false)]
    // Drei und mehr CPUs: CPU 0 bleibt den Interrupts und Diensten (E7-A), gemessen ist nur smp2.
    [DataRow("", 3, false, false)]
    [DataRow("", 7, false, false)]
    public void ProgramsOnCpu0(string line, int workerCount, bool workersContainCpu0, bool expected) =>
        Assert.AreEqual(expected, BootOptions.Parse(line).ProgramsOnCpu0(workerCount, workersContainCpu0));

    [TestMethod]
    // linuxsmp=1: mit ProgramsOnCpu0 Worker-CPU und CPU 0, sonst die geerbten Worker-CPUs.
    [DataRow(1, true, true, (int)LinuxRunCpus.ProgramCpus)]
    [DataRow(1, true, false, (int)LinuxRunCpus.Inherited)]
    [DataRow(3, true, false, (int)LinuxRunCpus.Inherited)]
    // linuxsmp=0: nie CPU 0 dazu (allein an CPU 0 hielte der Scheduler den Lauf für Dienstthreads), bei mehreren nur die erste.
    [DataRow(1, false, true, (int)LinuxRunCpus.Inherited)]
    [DataRow(3, false, false, (int)LinuxRunCpus.FirstInherited)]
    [DataRow(3, false, true, (int)LinuxRunCpus.FirstInherited)]
    public void PlaceLinuxRun(int inheritedCount, bool linuxSmp, bool programsOnCpu0, int expected) =>
        Assert.AreEqual((LinuxRunCpus)expected, BootOptions.PlaceLinuxRun(inheritedCount, linuxSmp, programsOnCpu0));
}
