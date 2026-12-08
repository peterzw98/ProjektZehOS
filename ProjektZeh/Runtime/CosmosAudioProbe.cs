#if ZEHOS_AUDIO_PROBE
using System;
using System.Threading;
using Cosmos.Kernel.HAL.Devices.Audio;
using Cosmos.Kernel.System.Audio;
using Cosmos.Kernel.System.Diagnostics;

// Die Audio-Schnittstelle ist in Cosmos 3.0.97 experimentell.
#pragma warning disable COSMOS0003

namespace ProjektZeh.Runtime;

/// <summary>AUD-0: Testton im Gast. Meldet ueber das serielle Protokoll (Praefix AUDIOPROBE), ob der Cosmos-Treiber spielt.</summary>
internal static class CosmosAudioProbe
{
    public static void Run()
    {
        try
        {
            Write($"IsEnabled={AudioManager.IsEnabled} Count={AudioManager.Count}");
            var device = AudioManager.Primary;
            if (device is null)
            {
                Write("NODEVICE");
                return;
            }
            Write($"Device name={device.Name} driver={device.DriverName} format={device.Format.BitDepth}/{device.Format.Channels}ch signed={device.Format.Signed} rate={device.SampleRate}");
            // ToneAudioStream ist im Fork internal; gleiche Rechteckwelle hier nachgebaut.
            Write("TONE " + (AudioManager.Play(new SquareStream(440, 1000, 1000)) ? "ok" : "failed"));
            Thread.Sleep(500);
            // 2 s 880 Hz, dann Stille; Depleted bleibt false, bis die Wiedergabe beendet wird.
            if (!AudioManager.TryStartPlayback(new SquareStream(880, 2000, -1), null, out var playback))
            {
                Write("ENDLESS start-failed");
                return;
            }
            Thread.Sleep(3000);
            Write($"ENDLESS running={device.IsRunning} playing={playback.IsPlaying}");
            playback.Stop();
            Write("DONE");
        }
        catch (Exception exception)
        {
            Write($"FAIL {exception.GetType().Name} {exception.Message}");
        }
    }

    private static void Write(string message) => Log.WriteString($"AUDIOPROBE {message}\n");

    /// <summary>Rechteckwelle 48 kHz Stereo s16; nach <c>toneMs</c> Stille. <c>endMs</c> &lt; 0: nie erschoepft.</summary>
    private sealed class SquareStream : AudioStream
    {
        private readonly int _frequency;
        private readonly long _toneFrames;
        private readonly long _endFrames;
        private long _position;

        public SquareStream(int frequency, int toneMs, int endMs)
        {
            _frequency = frequency;
            _toneFrames = toneMs * 48L;
            _endFrames = endMs < 0 ? long.MaxValue : endMs * 48L;
        }

        public override AudioFormat Format => AudioFormat.Stereo16;
        public override uint SampleRate => 48000;
        public override bool Depleted => _position >= _endFrames;

        public override int Read(Span<byte> destination)
        {
            int frames = destination.Length / 4;
            for (int i = 0; i < frames; i++)
            {
                long p = _position + i;
                short s = p >= _toneFrames ? (short)0 : (p % 48000 * 2 * _frequency / 48000 % 2 == 0 ? (short)8000 : (short)-8000);
                BitConverter.TryWriteBytes(destination.Slice(i * 4, 2), s);
                BitConverter.TryWriteBytes(destination.Slice(i * 4 + 2, 2), s);
            }
            _position += frames;
            return frames * 4;
        }
    }
}
#endif
