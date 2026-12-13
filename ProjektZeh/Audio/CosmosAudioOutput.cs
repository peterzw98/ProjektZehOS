using System;
using System.Threading;
using Cosmos.Kernel.HAL.Devices.Audio;
using Cosmos.Kernel.System.Audio;
using ProjektZeh.Scheduling;

// Die Audio-Schnittstelle ist in Cosmos 3.0.97 experimentell (Befund AUD-0, docs/COSMOS_SUPPORT.md „Audio“).
#pragma warning disable COSMOS0003

namespace ProjektZeh.Audio;

/// <summary>
/// Spielt den Mischer endlos über <see cref="AudioManager.Primary"/> (AUD-2). Cosmos liest den Strom aus einem eigenen Kernelthread
/// (<c>AudioPlayback</c>) und schläft bei vollem Gerätering; Read läuft also nie im Interruptkontext.
/// </summary>
internal sealed class CosmosAudioOutput : IAudioOutputDevice
{
    private AudioPlayback? playback;

    public string? DeviceName => AudioManager.Primary?.Name;

    // Stop wartet höchstens so lange auf das Ende des Wiedergabethreads; er schläft je vollem Ring wenige Millisekunden.
    private const int StopWaitMs = 500, StopPollMs = 10;

    public bool IsPlaying => playback?.IsPlaying == true;

    /// <summary>Aufrufer serialisieren (AudioService.stateSync). Eine beendete Wiedergabe wird durch eine neue ersetzt.</summary>
    public bool Start(AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        if (playback?.IsPlaying == true)
            return true;
        // Cosmos gibt das Gerät im Wiedergabethread frei, kurz bevor State wechselt; bis dahin lehnt TryStartPlayback ab.
        if (!AudioManager.TryStartPlayback(new MixerStream(mixer), null, out var started))
            return false;
        playback = started;
        return true;
    }

    public bool Stop()
    {
        var current = playback;
        if (current is null)
            return true;
        current.Stop();
        // AudioPlayback.Stop kehrt sofort zurück; das Gerät hält erst der Wiedergabethread an (AudioPlayer.Play, finally).
        for (int waited = 0; current.IsPlaying && waited < StopWaitMs; waited += StopPollMs)
            Thread.Sleep(StopPollMs);
        return !current.IsPlaying;
    }

    /// <summary>Endloser Strom über dem Mischer: nie erschöpft, liefert immer den ganzen Puffer (ohne Daten Stille).</summary>
    private sealed class MixerStream(AudioMixer mixer) : AudioStream
    {
        // Mischer.Read hält seine Sperre für den ganzen Puffer; in Stücken lesen, damit Schreiber (/dev/dsp) nicht lange warten
        // (Review AUD-1). 4096 Byte = 1024 Frames = gut 21 ms, so viel liest Cosmos ohnehin je Durchgang.
        private const int ChunkBytes = 4096;

        public override AudioFormat Format => AudioFormat.Stereo16;
        public override uint SampleRate => AudioMixer.OutputRate;
        public override bool Depleted => false;

        private bool prioritized;

        public override int Read(Span<byte> destination)
        {
            // Cosmos legt den Wiedergabethread selbst an (Klasse Normal). Er rechnet je Durchgang kurz und hat hoechstens 64 ms
            // Vorrat; neben rechnenden Programmen auf zwei CPUs kam er sonst zu spaet an die Reihe (#1156).
            if (!prioritized)
            {
                prioritized = true;
                ThreadStarter.ApplyClass(ThreadClass.Interactive);
            }
            for (int offset = 0; offset < destination.Length; offset += ChunkBytes)
                mixer.Read(destination.Slice(offset, Math.Min(ChunkBytes, destination.Length - offset)));
            return destination.Length;
        }
    }
}
