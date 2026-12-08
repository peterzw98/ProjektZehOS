using System;
using Cosmos.Kernel.HAL.Devices.Audio;
using Cosmos.Kernel.System.Audio;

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

    public bool Start(AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        if (playback is not null)
            return playback.IsPlaying;
        if (!AudioManager.TryStartPlayback(new MixerStream(mixer), null, out var started))
            return false;
        playback = started;
        return true;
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

        public override int Read(Span<byte> destination)
        {
            for (int offset = 0; offset < destination.Length; offset += ChunkBytes)
                mixer.Read(destination.Slice(offset, Math.Min(ChunkBytes, destination.Length - offset)));
            return destination.Length;
        }
    }
}
