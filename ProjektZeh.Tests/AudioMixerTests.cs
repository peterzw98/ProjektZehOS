using System;
using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Audio;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class AudioMixerTests
{
    [TestMethod]
    public void Read_WithoutStreams_FillsSilence()
    {
        var mixer = new AudioMixer();
        var buffer = new byte[16];
        buffer.AsSpan().Fill(0xFF);

        mixer.Read(buffer);

        CollectionAssert.AreEqual(new byte[16], buffer);
    }

    [TestMethod]
    public void Read_PassesStereo48k()
    {
        var mixer = new AudioMixer { MasterVolume = 100 };
        var stream = mixer.Open(1, "test")!;
        Assert.AreEqual(8, stream.Write(Bytes(1000, -1000, 2000, -2000)));

        CollectionAssert.AreEqual(new short[] { 1000, -1000, 2000, -2000, 0, 0, 0, 0 }, ReadFrames(mixer, 4));
    }

    [TestMethod]
    public void Read_AppliesMasterVolume()
    {
        var mixer = new AudioMixer { MasterVolume = 50 };
        mixer.Open(1, "test")!.Write(Bytes(1000, -1000, 2000, -2000));

        CollectionAssert.AreEqual(new short[] { 500, -500, 1000, -1000 }, ReadFrames(mixer, 2));
    }

    [TestMethod]
    public void Read_AppliesStreamVolume()
    {
        var mixer = new AudioMixer { MasterVolume = 100 };
        var stream = mixer.Open(1, "test")!;
        stream.Volume = 25;
        stream.Write(Bytes(1000, 1000));

        CollectionAssert.AreEqual(new short[] { 250, 250 }, ReadFrames(mixer, 1));
    }

    [TestMethod]
    public void Read_Muted_IsSilentAndDrains()
    {
        var mixer = new AudioMixer { MasterVolume = 100, Muted = true };
        var stream = mixer.Open(1, "test")!;
        stream.Write(Bytes(1000, 1000));
        var buffer = new byte[4];
        buffer.AsSpan().Fill(0xFF);

        mixer.Read(buffer);

        CollectionAssert.AreEqual(new byte[4], buffer);
        Assert.AreEqual(0, stream.PendingBytes);
    }

    [TestMethod]
    public void Read_ClampsSum()
    {
        var mixer = new AudioMixer { MasterVolume = 100 };
        mixer.Open(1, "a")!.Write(Bytes(20000, -20000));
        mixer.Open(2, "b")!.Write(Bytes(20000, -20000));

        CollectionAssert.AreEqual(new short[] { 32767, -32768 }, ReadFrames(mixer, 1));
    }

    [TestMethod]
    public void Read_MonoToStereo()
    {
        var mixer = new AudioMixer { MasterVolume = 100 };
        var stream = mixer.Open(1, "test")!;
        Assert.IsTrue(stream.TrySetFormat(1, 48000));
        Assert.AreEqual(4, stream.Write(Bytes(100, 200)));

        CollectionAssert.AreEqual(new short[] { 100, 100, 200, 200 }, ReadFrames(mixer, 2));
    }

    [TestMethod]
    public void Read_Resamples24kLinear()
    {
        var mixer = new AudioMixer { MasterVolume = 100 };
        var stream = mixer.Open(1, "test")!;
        Assert.IsTrue(stream.TrySetFormat(1, 24000));
        stream.Write(Bytes(0, 1000, 2000));

        CollectionAssert.AreEqual(new short[] { 0, 0, 500, 500, 1000, 1000, 1500, 1500 }, ReadFrames(mixer, 4));
    }

    [TestMethod]
    public void Read_Resamples_AcrossWrites()
    {
        // Zusatz: Interpolation läuft über Read- und Write-Grenzen hinweg weiter.
        var mixer = new AudioMixer { MasterVolume = 100 };
        var stream = mixer.Open(1, "test")!;
        stream.TrySetFormat(1, 24000);
        stream.Write(Bytes(0, 1000));
        CollectionAssert.AreEqual(new short[] { 0, 0, 500, 500 }, ReadFrames(mixer, 2));
        stream.Write(Bytes(2000));

        CollectionAssert.AreEqual(new short[] { 1000, 1000, 1500, 1500 }, ReadFrames(mixer, 2));
    }

    [TestMethod]
    public void Write_FullRing_ReturnsZero()
    {
        var mixer = new AudioMixer();
        var stream = mixer.Open(1, "test")!;

        Assert.AreEqual(AudioMixer.StreamRingBytes, stream.Write(new byte[AudioMixer.StreamRingBytes]));
        Assert.AreEqual(0, stream.WritableBytes);
        Assert.AreEqual(0, stream.Write(new byte[4]));
    }

    [TestMethod]
    public void Write_RingWrapsAround()
    {
        // Zusatz: nach Lesen wird der freie Platz am Ringanfang wieder genutzt.
        var mixer = new AudioMixer { MasterVolume = 100 };
        var stream = mixer.Open(1, "test")!;
        stream.Write(new byte[AudioMixer.StreamRingBytes - 4]);
        mixer.Read(new byte[AudioMixer.StreamRingBytes - 4]);
        Assert.AreEqual(8, stream.Write(Bytes(1, 2, 3, 4)));

        // Die neuen Frames liegen über das Ringende hinweg (4 Byte hinten, 4 Byte vorn).
        CollectionAssert.AreEqual(new short[] { 1, 2, 3, 4 }, ReadFrames(mixer, 2));
    }

    [TestMethod]
    public void Write_TakesWholeFramesOnly()
    {
        var mixer = new AudioMixer();
        var stream = mixer.Open(1, "test")!;

        Assert.AreEqual(4, stream.Write(new byte[6]));
        Assert.AreEqual(4, stream.PendingBytes);
    }

    [TestMethod]
    [DataRow(3, 48000)]
    [DataRow(2, 7999)]
    [DataRow(2, 48001)]
    public void TrySetFormat_RejectsOutOfRange(int channels, int rate)
    {
        var stream = new AudioMixer().Open(1, "test")!;

        Assert.IsFalse(stream.TrySetFormat(channels, rate));
        Assert.AreEqual(2, stream.Channels);
        Assert.AreEqual(48000, stream.Rate);
    }

    [TestMethod]
    public void TrySetFormat_RejectsWhilePending()
    {
        var stream = new AudioMixer().Open(1, "test")!;
        stream.Write(Bytes(1, 1));

        Assert.IsFalse(stream.TrySetFormat(1, 22050));
        Assert.AreEqual(2, stream.Channels);
        stream.Drop();
        Assert.AreEqual(0, stream.PendingBytes);
        Assert.IsTrue(stream.TrySetFormat(1, 22050));
        Assert.AreEqual(1, stream.Channels);
        Assert.AreEqual(22050, stream.Rate);
    }

    [TestMethod]
    public void Open_EnforcesLimits()
    {
        var mixer = new AudioMixer();
        for (int i = 0; i < AudioMixer.MaxStreamsPerOwner; i++)
            Assert.IsNotNull(mixer.Open(1, "a"));
        Assert.IsNull(mixer.Open(1, "a"));

        for (int i = 0; i < AudioMixer.MaxStreams - AudioMixer.MaxStreamsPerOwner; i++)
            Assert.IsNotNull(mixer.Open(2, "b"));
        Assert.IsNull(mixer.Open(3, "c"));
    }

    [TestMethod]
    public void Close_FreesSlot()
    {
        var mixer = new AudioMixer();
        var first = mixer.Open(1, "a");
        for (int i = 1; i < AudioMixer.MaxStreamsPerOwner; i++)
            Assert.IsNotNull(mixer.Open(1, "a"));
        Assert.IsNull(mixer.Open(1, "a"));

        mixer.Close(first!);

        Assert.IsNotNull(mixer.Open(1, "a"));
        Assert.AreEqual(0, first!.Write(Bytes(1, 1)));
    }

    [TestMethod]
    public void MasterVolume_Clamps()
    {
        var mixer = new AudioMixer();
        Assert.AreEqual(80, mixer.MasterVolume);

        mixer.MasterVolume = 150;
        Assert.AreEqual(100, mixer.MasterVolume);
        mixer.MasterVolume = -5;
        Assert.AreEqual(0, mixer.MasterVolume);
    }

    [TestMethod]
    public void StreamVolume_Clamps()
    {
        var stream = new AudioMixer().Open(1, "a")!;
        Assert.AreEqual(100, stream.Volume);

        stream.Volume = 101;
        Assert.AreEqual(100, stream.Volume);
        stream.Volume = -1;
        Assert.AreEqual(0, stream.Volume);
    }

    [TestMethod]
    public void CopyStreams_ReportsOwners()
    {
        var mixer = new AudioMixer();
        mixer.Open(7, "classicube");
        mixer.Open(9, "doom");
        var infos = new AudioStreamInfo[4];

        Assert.AreEqual(2, mixer.CopyStreams(infos));
        CollectionAssert.AreEqual(
            new[] { new AudioStreamInfo(7, "classicube", 100), new AudioStreamInfo(9, "doom", 100) },
            infos[..2]);
    }

    private static byte[] Bytes(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
        return bytes;
    }

    private static short[] ReadFrames(AudioMixer mixer, int frames)
    {
        var bytes = new byte[frames * 4];
        mixer.Read(bytes);
        var samples = new short[frames * 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
        return samples;
    }
}
