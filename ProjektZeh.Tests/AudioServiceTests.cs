using System;
using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Audio;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class AudioServiceTests
{
    [TestMethod]
    public void Start_WithoutDevice_ReportsError()
    {
        var output = new FakeOutput(null, accepts: true);
        var service = new AudioService(new AudioMixer(), output);

        var started = service.Start();

        Assert.IsFalse(started.IsOK());
        Assert.IsFalse(service.IsAvailable);
        Assert.AreEqual("Kein Audiogerät", service.DeviceName);
        Assert.AreEqual(0, output.Starts);
    }

    [TestMethod]
    public void Start_WithDevice_IsAvailable()
    {
        var mixer = new AudioMixer();
        var output = new FakeOutput("hda", accepts: true);
        var service = new AudioService(mixer, output);

        Assert.IsTrue(service.Start().IsOK());

        Assert.IsTrue(service.IsAvailable);
        Assert.AreEqual("hda", service.DeviceName);
        Assert.AreSame(mixer, output.Started);
        // Ein zweiter Aufruf startet das Gerät nicht erneut.
        Assert.IsTrue(service.Start().IsOK());
        Assert.AreEqual(1, output.Starts);
    }

    [TestMethod]
    public void Start_DeviceRejects_ReportsError()
    {
        var service = new AudioService(new AudioMixer(), new FakeOutput("hda", accepts: false));

        var started = service.Start();

        Assert.IsFalse(started.IsOK());
        StringAssert.Contains(started.Message, "hda");
        Assert.IsFalse(service.IsAvailable);
        Assert.AreEqual("Kein Audiogerät", service.DeviceName);
    }

    [TestMethod]
    public void Start_DeviceThrows_ReportsError()
    {
        var service = new AudioService(new AudioMixer(), new FakeOutput("hda", accepts: true, throws: true));

        Assert.IsFalse(service.Start().IsOK());
        Assert.IsFalse(service.IsAvailable);
    }

    [TestMethod]
    public void PlayTestTone_WritesOneSecond()
    {
        var mixer = new AudioMixer();
        var service = new AudioService(mixer, new FakeOutput("hda", accepts: true));
        service.Start();

        Assert.IsTrue(service.PlayTestTone().IsOK());

        var samples = ReadSamples(mixer, 48000);
        int peak = 0, nonZero = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            peak = Math.Max(peak, Math.Abs((int)samples[i]));
            if (samples[i] != 0)
                nonZero++;
        }

        Assert.IsTrue(nonZero > 90000, $"nur {nonZero} Samples ungleich 0");
        Assert.IsTrue(Math.Abs(peak - 6400) <= 1, $"Spitze {peak}");
        // Links und rechts gleich (Mono auf Stereo); danach ist die Sekunde vorbei.
        for (int i = 0; i < samples.Length; i += 2)
            Assert.AreEqual(samples[i], samples[i + 1]);
        CollectionAssert.AreEqual(new short[8], ReadSamples(mixer, 4));
        Assert.AreEqual(1, mixer.CopyStreams(Span<AudioStreamInfo>.Empty));
    }

    [TestMethod]
    public void PlayTestTone_Twice_ReusesStream()
    {
        var mixer = new AudioMixer();
        var service = new AudioService(mixer, new FakeOutput("hda", accepts: true));
        service.Start();

        Assert.IsTrue(service.PlayTestTone().IsOK());
        Assert.IsTrue(service.PlayTestTone().IsOK());

        var infos = new AudioStreamInfo[2];
        Assert.AreEqual(1, mixer.CopyStreams(infos));
        Assert.AreEqual(0, infos[0].OwnerId);
        Assert.AreEqual("System", infos[0].OwnerName);
    }

    [TestMethod]
    public void PlayTestTone_WithoutDevice_Fails()
    {
        var mixer = new AudioMixer();
        var service = new AudioService(mixer, new FakeOutput(null, accepts: true));
        service.Start();

        Assert.IsFalse(service.PlayTestTone().IsOK());
        Assert.AreEqual(0, mixer.CopyStreams(Span<AudioStreamInfo>.Empty));
    }

    [TestMethod]
    public void Apply_SetsMixer()
    {
        var mixer = new AudioMixer();
        var service = new AudioService(mixer, new FakeOutput("hda", accepts: true));

        service.Apply(35, true);
        Assert.AreEqual(35, mixer.MasterVolume);
        Assert.IsTrue(mixer.Muted);

        service.Apply(150, false);
        Assert.AreEqual(100, mixer.MasterVolume);
        Assert.IsFalse(mixer.Muted);
    }

    private static short[] ReadSamples(AudioMixer mixer, int frames)
    {
        var buffer = new byte[frames * 4];
        mixer.Read(buffer);
        var samples = new short[frames * 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i * 2));
        return samples;
    }

    private sealed class FakeOutput(string? name, bool accepts, bool throws = false) : IAudioOutputDevice
    {
        public int Starts { get; private set; }
        public AudioMixer? Started { get; private set; }
        public string? DeviceName => name;

        public bool Start(AudioMixer mixer)
        {
            Starts++;
            if (throws)
                throw new InvalidOperationException("Testfehler");
            Started = mixer;
            return accepts;
        }
    }
}
