using System;
using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests;

/// <summary>AUD-3: Nummern und Hilfen der OSS-Teilmenge von <c>/dev/dsp</c>.</summary>
[TestClass]
public sealed class DspProtocolTests
{
    [TestMethod]
    public void KnownRequest_OnlyTheNineContractNumbers()
    {
        uint[] known = [0x00005000, 0x00005001, 0xC0045002, 0xC0045005, 0xC0045006, 0xC004500A, 0x8004500B, 0x8010500C, 0x80045017];
        foreach (uint request in known)
        {
            Assert.IsTrue(DspProtocol.KnownRequest(request), request.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.IsFalse(DspProtocol.KnownRequest(0x80045018));
        Assert.IsFalse(DspProtocol.KnownRequest(ZehosDeviceProtocol.IocCreate));
    }

    [TestMethod]
    public void ClampRate_Bounds()
    {
        Assert.AreEqual(8000, DspProtocol.ClampRate(4000));
        Assert.AreEqual(44100, DspProtocol.ClampRate(44100));
        Assert.AreEqual(48000, DspProtocol.ClampRate(96000));
    }

    [TestMethod]
    public void ClampChannels_MonoStaysElseStereo()
    {
        Assert.AreEqual(1, DspProtocol.ClampChannels(1));
        Assert.AreEqual(2, DspProtocol.ClampChannels(2));
        Assert.AreEqual(2, DspProtocol.ClampChannels(6));
        Assert.AreEqual(2, DspProtocol.ClampChannels(0));
    }

    [TestMethod]
    public void WriteBufInfo_FourLittleEndianInts()
    {
        var b = new byte[DspProtocol.BufInfoSize];
        DspProtocol.WriteBufInfo(b, 10000);
        Assert.AreEqual(2, BinaryPrimitives.ReadInt32LittleEndian(b));
        Assert.AreEqual(32, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4)));
        Assert.AreEqual(4096, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8)));
        Assert.AreEqual(10000, BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12)));
    }

    [TestMethod]
    public void ArgSize_FromNumber()
    {
        Assert.AreEqual(0, DspProtocol.ArgSize(DspProtocol.Reset));
        Assert.AreEqual(4, DspProtocol.ArgSize(DspProtocol.Speed));
        Assert.AreEqual(16, DspProtocol.ArgSize(DspProtocol.GetOSpace));
    }
}
