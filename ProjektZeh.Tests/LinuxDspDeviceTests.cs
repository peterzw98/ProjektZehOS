using System;
using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Audio;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests;

/// <summary>AUD-3: <see cref="LinuxDspDevice"/> direkt auf einem Mischer (ohne Verteiler).</summary>
[TestClass]
public sealed class LinuxDspDeviceTests
{
    private const long EAGAIN = 11, EINTR = 4, EINVAL = 22, ENOTTY = 25;

    private sealed class Abort : ILinuxAbort
    {
        public bool IsAborted { get; set; }
    }

    private readonly AudioMixer _mixer = new();
    private AudioMixerStream _stream = null!;

    private LinuxDspDevice Open(bool nonBlocking = true)
    {
        _stream = _mixer.Open(7, "probe")!;
        return new LinuxDspDevice(_mixer, _stream, nonBlocking, default);
    }

    private static byte[] Int(int value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, value);
        return b;
    }

    private static int ReadInt(byte[] b) => BinaryPrimitives.ReadInt32LittleEndian(b);

    private static void FillRing(LinuxDspDevice d, int leaveFree = 0) =>
        Assert.AreEqual((long)(AudioMixer.StreamRingBytes - leaveFree), d.WriteAs(new byte[AudioMixer.StreamRingBytes - leaveFree], null));

    [TestMethod]
    public void Speed_WritesBackClampedRate()
    {
        LinuxDspDevice d = Open();
        byte[] arg = Int(96000);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Speed, arg, null));
        Assert.AreEqual(48000, ReadInt(arg));
        Assert.AreEqual(48000, _stream.Rate);

        arg = Int(22050);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Speed, arg, null));
        Assert.AreEqual(22050, ReadInt(arg));
        Assert.AreEqual(22050, _stream.Rate);
    }

    [TestMethod]
    public void SetFmt_AlwaysS16()
    {
        LinuxDspDevice d = Open();
        byte[] arg = Int(8);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.SetFmt, arg, null));
        Assert.AreEqual(0x10, ReadInt(arg));
        arg = Int(0);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.GetFmts, arg, null));
        Assert.AreEqual(0x10, ReadInt(arg));
    }

    [TestMethod]
    public void Channels_Mono()
    {
        LinuxDspDevice d = Open();
        byte[] arg = Int(1);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Channels, arg, null));
        Assert.AreEqual(1, ReadInt(arg));
        Assert.AreEqual(1, _stream.Channels);
        arg = Int(6);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Channels, arg, null));
        Assert.AreEqual(2, ReadInt(arg));
        Assert.AreEqual(2, _stream.Channels);
    }

    [TestMethod]
    public void Write_NonBlocking_FullRing_ReturnsEagain()
    {
        LinuxDspDevice d = Open();
        FillRing(d);
        Assert.AreEqual(-EAGAIN, d.WriteAs(new byte[4], null));
    }

    [TestMethod]
    public void Write_NonBlocking_PartialWrite_ReturnsCount()
    {
        LinuxDspDevice d = Open();
        FillRing(d, leaveFree: 4);
        Assert.AreEqual(4L, d.WriteAs(new byte[8], null));
    }

    [TestMethod]
    public void Write_TakesWholeFramesOnly()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(4L, d.WriteAs(new byte[6], null));
        Assert.AreEqual(-EINVAL, d.WriteAs(new byte[3], null), "weniger als ein Frame");
        Assert.AreEqual(0L, d.WriteAs([], null));
    }

    [TestMethod]
    public void Write_Blocking_AbortReturnsEintr()
    {
        LinuxDspDevice d = Open(nonBlocking: false);
        FillRing(d);
        Assert.AreEqual(-EINTR, d.WriteAs(new byte[4], new Abort { IsAborted = true }));
    }

    [TestMethod]
    public void Write_Blocking_WaitsUntilMixerDrains()
    {
        LinuxDspDevice d = Open(nonBlocking: false);
        FillRing(d);
        var reader = new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(30);
            _mixer.Read(new byte[4096]);
        });
        reader.Start();
        Assert.AreEqual(4096L, d.WriteAs(new byte[4096], null));
        reader.Join();
    }

    [TestMethod]
    public void Poll_ReportsPollOutWhenRoom()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(LinuxPipe.PollOut, d.PollEvents(LinuxPipe.PollOut | LinuxPipe.PollIn));
        FillRing(d);
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollOut));
        Assert.IsFalse(d.WaitPoll(LinuxPipe.PollOut, 0, null));
        _mixer.Read(new byte[4]);
        Assert.AreEqual(LinuxPipe.PollOut, d.PollEvents(LinuxPipe.PollOut));
    }

    [TestMethod]
    public void Reset_DropsPending()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(8L, d.WriteAs(new byte[8], null));
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Reset, [], null));
        Assert.AreEqual(0, _stream.PendingBytes);
    }

    [TestMethod]
    public void GetODelay_ReportsPending()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(8L, d.WriteAs(new byte[8], null));
        byte[] arg = Int(-1);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.GetODelay, arg, null));
        Assert.AreEqual(8, ReadInt(arg));
    }

    [TestMethod]
    public void GetOSpace_ReportsWritable()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(8L, d.WriteAs(new byte[8], null));
        var arg = new byte[DspProtocol.BufInfoSize];
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.GetOSpace, arg, null));
        Assert.AreEqual(AudioMixer.StreamRingBytes - 8, BinaryPrimitives.ReadInt32LittleEndian(arg.AsSpan(12)));
        Assert.AreEqual(4096, BinaryPrimitives.ReadInt32LittleEndian(arg.AsSpan(8)));
    }

    [TestMethod]
    public void Sync_WaitsForDrainAndIsAbortable()
    {
        LinuxDspDevice d = Open(nonBlocking: false);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Sync, [], null), "leerer Ring");
        Assert.AreEqual(8L, d.WriteAs(new byte[8], null));
        Assert.AreEqual(-EINTR, d.Ioctl(DspProtocol.Sync, [], new Abort { IsAborted = true }));
        _mixer.Read(new byte[64]);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Sync, [], null));
    }

    [TestMethod]
    public void SetFragment_Accepted()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.SetFragment, Int(0x7FFF000C), null));
    }

    [TestMethod]
    public void UnknownIoctl_ReturnsEnotty()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(-ENOTTY, d.Ioctl(0x80045018, new byte[4], null));
    }

    [TestMethod]
    public void Read_ReturnsEinval()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(-EINVAL, d.ReadAs(new byte[4], null));
    }

    [TestMethod]
    public void Close_Twice_ClosesStreamOnce()
    {
        LinuxDspDevice d = Open();
        AudioMixerStream other = _mixer.Open(7, "zweiter")!;
        d.Close();
        d.Close();
        Assert.AreEqual(1, _mixer.CopyStreams(new AudioStreamInfo[AudioMixer.MaxStreams]));
        _mixer.Close(other);
        Assert.AreEqual(0, _mixer.CopyStreams(new AudioStreamInfo[AudioMixer.MaxStreams]));
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollOut), "geschlossen: kein POLLOUT");
    }

    [TestMethod]
    public void Speed_WithPendingData_DropsFirst()
    {
        LinuxDspDevice d = Open();
        Assert.AreEqual(8L, d.WriteAs(new byte[8], null));
        byte[] arg = Int(22050);
        Assert.AreEqual(0L, d.Ioctl(DspProtocol.Speed, arg, null));
        Assert.AreEqual(22050, _stream.Rate);
        Assert.AreEqual(0, _stream.PendingBytes);
    }
}
