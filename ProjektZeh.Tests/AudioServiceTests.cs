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

    [TestMethod]
    public void PlaybackEnded_IsUnavailable_KeepPlayingRestartsAndReportsOnce()
    {
        var output = new FakeOutput("hda", accepts: true);
        var service = new AudioService(new AudioMixer(), output);
        service.Start();
        Assert.IsNull(service.KeepPlaying());

        // Cosmos gibt auf, wenn das Geraet eine Sekunde nichts abnimmt (Review AUD-2 P2).
        output.EndPlayback();
        Assert.IsFalse(service.IsAvailable);
        Assert.AreEqual("Kein Audiogerät", service.DeviceName);
        Assert.IsFalse(service.PlayTestTone().IsOK());

        string? message = service.KeepPlaying();
        StringAssert.Contains(message, "neu gestartet");
        Assert.AreEqual(2, output.Starts);
        Assert.IsTrue(service.IsAvailable);
        Assert.IsTrue(service.PlayTestTone().IsOK());
        Assert.IsNull(service.KeepPlaying());
        Assert.AreEqual(2, output.Starts);
    }

    [TestMethod]
    public void PlaybackEnded_RestartFails_ReportsOnceAndRetries()
    {
        var output = new FakeOutput("hda", accepts: true);
        var service = new AudioService(new AudioMixer(), output);
        service.Start();
        output.EndPlayback();
        output.Accepts = false;

        StringAssert.Contains(service.KeepPlaying(), "gescheitert");
        Assert.IsNull(service.KeepPlaying());
        Assert.IsNull(service.KeepPlaying());
        Assert.AreEqual(4, output.Starts);
        Assert.IsFalse(service.IsAvailable);

        // Gelingt der Versuch spaeter, still weiter; ein neues Ende wird wieder gemeldet.
        output.Accepts = true;
        Assert.IsNull(service.KeepPlaying());
        Assert.IsTrue(service.IsAvailable);
        output.EndPlayback();
        StringAssert.Contains(service.KeepPlaying(), "neu gestartet");
    }

    [TestMethod]
    public void KeepPlaying_WithoutStart_DoesNothing()
    {
        var output = new FakeOutput(null, accepts: true);
        var service = new AudioService(new AudioMixer(), output);
        service.Start();

        Assert.IsNull(service.KeepPlaying());
        service.Suspend();
        service.Resume();
        Assert.AreEqual(0, output.Starts);
        Assert.AreEqual(0, output.Stops);
    }

    [TestMethod]
    public void Suspend_StopsOutput_ResumeStartsAgain()
    {
        var output = new FakeOutput("hda", accepts: true);
        var service = new AudioService(new AudioMixer(), output);
        service.Start();

        service.Suspend();
        Assert.AreEqual(1, output.Stops);
        Assert.IsFalse(service.IsAvailable);
        // Waehrend der Energieaktion startet der Waechter nichts.
        Assert.IsNull(service.KeepPlaying());
        Assert.AreEqual(1, output.Starts);

        service.Resume();
        Assert.AreEqual(2, output.Starts);
        Assert.IsTrue(service.IsAvailable);
        // Ein zweites Resume ohne Suspend startet nichts.
        service.Resume();
        Assert.AreEqual(2, output.Starts);
    }

    [TestMethod]
    public void Resume_StartFails_KeepPlayingRetries()
    {
        var output = new FakeOutput("hda", accepts: true);
        var service = new AudioService(new AudioMixer(), output);
        service.Start();
        service.Suspend();
        output.Accepts = false;

        service.Resume();
        Assert.IsFalse(service.IsAvailable);
        output.Accepts = true;
        StringAssert.Contains(service.KeepPlaying(), "neu gestartet");
        Assert.IsTrue(service.IsAvailable);
    }

    private sealed class FakeOutput(string? name, bool accepts, bool throws = false) : IAudioOutputDevice
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public AudioMixer? Started { get; private set; }
        public bool Accepts { get; set; } = accepts;
        public string? DeviceName => name;
        public bool IsPlaying { get; private set; }

        public bool Start(AudioMixer mixer)
        {
            Starts++;
            if (throws)
                throw new InvalidOperationException("Testfehler");
            Started = mixer;
            IsPlaying = Accepts;
            return Accepts;
        }

        public bool Stop()
        {
            Stops++;
            IsPlaying = false;
            return true;
        }

        public void EndPlayback() => IsPlaying = false;
    }
}
