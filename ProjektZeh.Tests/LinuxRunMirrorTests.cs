using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class LinuxRunMirrorTests
{
    private static List<string> Lines(byte[] data)
    {
        var lines = new List<string>();
        LinuxRunMirror.Write(data, lines.Add);
        return lines;
    }

    private static byte[] Decode(IEnumerable<string> lines) =>
        lines.SelectMany(line => Convert.FromHexString(line.Substring(LinuxRunMirror.Prefix.Length))).ToArray();

    [TestMethod]
    public void LangeAusgabeKommtInStueckenZuHoechstens256Bytes()
    {
        byte[] data = Enumerable.Range(0, 1800).Select(i => (byte)i).ToArray();

        List<string> lines = Lines(data);

        Assert.AreEqual(8, lines.Count);
        Assert.IsTrue(lines.All(line => line.StartsWith(LinuxRunMirror.Prefix, StringComparison.Ordinal)));
        Assert.IsTrue(lines.All(line => line.Length - LinuxRunMirror.Prefix.Length <= 2 * LinuxRunMirror.MaxBytes));
        CollectionAssert.AreEqual(data, Decode(lines));
    }

    [TestMethod]
    public void GenauEinStueckBleibtEineZeile()
    {
        byte[] data = new byte[LinuxRunMirror.MaxBytes];
        data[0] = 0xAB;

        List<string> lines = Lines(data);

        Assert.AreEqual(1, lines.Count);
        Assert.IsTrue(lines[0].StartsWith("LINUXRUN OUT AB00", StringComparison.Ordinal));
        Assert.AreEqual(1, Lines(new byte[] { 0x0A }).Count);
        Assert.AreEqual(2, Lines(new byte[LinuxRunMirror.MaxBytes + 1]).Count);
    }

    [TestMethod]
    public void LeereAusgabeErgibtKeineZeile()
    {
        Assert.AreEqual(0, Lines([]).Count);
    }
}
