using System;
using System.Buffers.Binary;

namespace ProjektZeh.Audio;

/// <summary>
/// Mischt alle offenen Ströme auf 48 kHz Stereo s16 (Vertrag „Mischer“ im Audio-Plan).
/// Schreiber sind Syscall-Threads auf mehreren CPUs, Leser ist der Wiedergabe-Thread; deshalb laufen alle Zugriffe
/// unter <see cref="Sync"/>. Nicht aus Interruptkontext aufrufen: <see cref="Open"/> allokiert, und die Sperre ist ein normaler <c>lock</c>.
/// </summary>
internal sealed class AudioMixer
{
    public const int OutputRate = 48000, OutputChannels = 2, StreamRingBytes = 131072, MaxStreams = 32, MaxStreamsPerOwner = 16;

    // Einzige Sperre des Mischers, auch für die Ströme. Darin keine weitere Sperre nehmen.
    internal readonly object Sync = new();
    private readonly AudioMixerStream?[] streams = new AudioMixerStream?[MaxStreams];
    private int masterVolume = 80;
    private bool muted;

    public int MasterVolume
    {
        get { lock (Sync) return masterVolume; }
        set { lock (Sync) masterVolume = Math.Clamp(value, 0, 100); }
    }

    public bool Muted
    {
        get { lock (Sync) return muted; }
        set { lock (Sync) muted = value; }
    }

    public AudioMixerStream? Open(int ownerId, string ownerName)
    {
        ArgumentNullException.ThrowIfNull(ownerName);
        lock (Sync)
        {
            int free = -1, owned = 0;
            for (int i = 0; i < streams.Length; i++)
            {
                var stream = streams[i];
                if (stream is null)
                {
                    if (free < 0)
                        free = i;
                }
                else if (stream.OwnerId == ownerId)
                {
                    owned++;
                }
            }

            if (free < 0 || owned >= MaxStreamsPerOwner)
                return null;

            // Der Ring wird hier angelegt, damit Read und Write ohne Allokation auskommen.
            var opened = new AudioMixerStream(this, ownerId, ownerName);
            streams[free] = opened;
            return opened;
        }
    }

    public void Close(AudioMixerStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        lock (Sync)
        {
            for (int i = 0; i < streams.Length; i++)
            {
                if (ReferenceEquals(streams[i], stream))
                {
                    streams[i] = null;
                    stream.MarkClosed();
                    return;
                }
            }
        }
    }

    /// <summary>Füllt <paramref name="destination"/> immer ganz; ohne Daten mit Stille. Ein Rest unter 4 Byte wird mit Nullen gefüllt.</summary>
    public void Read(Span<byte> destination)
    {
        int frames = destination.Length / 4;
        destination[(frames * 4)..].Clear();
        lock (Sync)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                int left = 0, right = 0;
                for (int i = 0; i < streams.Length; i++)
                {
                    var stream = streams[i];
                    if (stream is not null && stream.TryNextFrame(out int l, out int r))
                    {
                        left += l * stream.VolumeUnlocked / 100;
                        right += r * stream.VolumeUnlocked / 100;
                    }
                }

                // Stumm verwirft erst hier, damit die Ringe trotzdem leerlaufen.
                if (muted)
                {
                    left = 0;
                    right = 0;
                }
                else
                {
                    left = left * masterVolume / 100;
                    right = right * masterVolume / 100;
                }

                var target = destination.Slice(frame * 4, 4);
                BinaryPrimitives.WriteInt16LittleEndian(target, ClampSample(left));
                BinaryPrimitives.WriteInt16LittleEndian(target[2..], ClampSample(right));
            }
        }
    }

    /// <summary>Setzt die Lautstärke (0..100) aller offenen Ströme dieses Besitzers; später geöffnete behalten ihren eigenen Wert.</summary>
    public void SetOwnerVolume(int ownerId, int volume)
    {
        lock (Sync)
        {
            foreach (var stream in streams)
                if (stream is not null && stream.OwnerId == ownerId)
                    stream.SetVolumeUnlocked(Math.Clamp(volume, 0, 100));
        }
    }

    /// <summary>Kopiert höchstens <c>destination.Length</c> Einträge; liefert die Zahl aller offenen Ströme.</summary>
    public int CopyStreams(Span<AudioStreamInfo> destination)
    {
        lock (Sync)
        {
            int count = 0;
            for (int i = 0; i < streams.Length; i++)
            {
                var stream = streams[i];
                if (stream is null)
                    continue;
                if (count < destination.Length)
                    destination[count] = new AudioStreamInfo(stream.OwnerId, stream.OwnerName, stream.VolumeUnlocked);
                count++;
            }

            return count;
        }
    }

    private static short ClampSample(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);
}

/// <summary>Ein Strom eines Programms: Ring mit s16-LE-Frames im eigenen Format, gelesen vom <see cref="AudioMixer"/>.</summary>
internal sealed class AudioMixerStream
{
    private const int MinRate = 8000;

    private readonly AudioMixer mixer;
    private readonly byte[] ring = new byte[AudioMixer.StreamRingBytes];
    private int readPos;
    private int count;
    private int volume = 100;
    private int channels = AudioMixer.OutputChannels;
    private int rate = AudioMixer.OutputRate;
    private bool closed;

    // Interpolation: Position 16.16 zwischen dem zuletzt entnommenen Frame (prev) und dem nächsten im Ring.
    private int step = 1 << 16;
    private int fraction;
    private bool primed;
    private int prevLeft, prevRight;

    internal AudioMixerStream(AudioMixer mixer, int ownerId, string ownerName)
    {
        this.mixer = mixer;
        OwnerId = ownerId;
        OwnerName = ownerName;
    }

    public int OwnerId { get; }
    public string OwnerName { get; }

    public int Volume
    {
        get { lock (mixer.Sync) return volume; }
        set { lock (mixer.Sync) volume = Math.Clamp(value, 0, 100); }
    }

    public int Channels { get { lock (mixer.Sync) return channels; } }
    public int Rate { get { lock (mixer.Sync) return rate; } }

    public int WritableBytes
    {
        get
        {
            lock (mixer.Sync)
                return closed ? 0 : WholeFrames(ring.Length - count);
        }
    }

    public int PendingBytes { get { lock (mixer.Sync) return count; } }

    // Nur unter mixer.Sync lesen (vom Mischer selbst).
    internal int VolumeUnlocked => volume;
    internal void SetVolumeUnlocked(int value) => volume = value;

    public bool TrySetFormat(int newChannels, int newRate)
    {
        if (newChannels is < 1 or > 2 || newRate < MinRate || newRate > AudioMixer.OutputRate)
            return false;
        lock (mixer.Sync)
        {
            if (count != 0)
                return false;
            channels = newChannels;
            rate = newRate;
            // Leerer Ring: Lesezeiger auf 0, damit Frames der neuen Größe nie über das Ringende geteilt liegen.
            readPos = 0;
            step = (int)(((long)newRate << 16) / AudioMixer.OutputRate);
            ResetInterpolation();
            return true;
        }
    }

    /// <summary>Nimmt so viele ganze Frames, wie in den Ring passen; 0 bei vollem Ring oder geschlossenem Strom. Wartet nie.</summary>
    public int Write(ReadOnlySpan<byte> frames)
    {
        lock (mixer.Sync)
        {
            if (closed)
                return 0;
            int length = WholeFrames(Math.Min(frames.Length, ring.Length - count));
            int writePos = (readPos + count) % ring.Length;
            int first = Math.Min(length, ring.Length - writePos);
            frames[..first].CopyTo(ring.AsSpan(writePos));
            frames[first..length].CopyTo(ring);
            count += length;
            return length;
        }
    }

    public void Drop()
    {
        lock (mixer.Sync)
        {
            readPos = 0;
            count = 0;
            ResetInterpolation();
        }
    }

    internal void MarkClosed()
    {
        closed = true;
        readPos = 0;
        count = 0;
    }

    /// <summary>Nächstes Ausgabe-Frame in 48 kHz Stereo; false, solange die Daten nicht reichen. Nur unter mixer.Sync.</summary>
    internal bool TryNextFrame(out int left, out int right)
    {
        left = right = 0;
        if (!primed)
        {
            if (count == 0)
                return false;
            Pop(out prevLeft, out prevRight);
            primed = true;
            fraction = 0;
        }

        // Ganze Schritte vorrücken; fehlt der nächste Frame, bleibt die Position stehen, bis Daten kommen.
        while (fraction >= 1 << 16)
        {
            if (count == 0)
                return false;
            Pop(out prevLeft, out prevRight);
            fraction -= 1 << 16;
        }

        if (fraction == 0)
        {
            left = prevLeft;
            right = prevRight;
        }
        else
        {
            if (count == 0)
                return false;
            Peek(out int nextLeft, out int nextRight);
            left = prevLeft + (int)(((long)(nextLeft - prevLeft) * fraction) >> 16);
            right = prevRight + (int)(((long)(nextRight - prevRight) * fraction) >> 16);
        }

        fraction += step;
        return true;
    }

    private void ResetInterpolation()
    {
        primed = false;
        fraction = 0;
        prevLeft = prevRight = 0;
    }

    private int WholeFrames(int bytes) => bytes - bytes % (channels * 2);

    private void Pop(out int left, out int right)
    {
        Peek(out left, out right);
        int frameBytes = channels * 2;
        readPos = (readPos + frameBytes) % ring.Length;
        count -= frameBytes;
    }

    // Frames liegen nie über das Ringende geteilt: Ringgröße und Schreiblängen sind Vielfache der Framegröße.
    private void Peek(out int left, out int right)
    {
        left = BinaryPrimitives.ReadInt16LittleEndian(ring.AsSpan(readPos, 2));
        right = channels == 2 ? BinaryPrimitives.ReadInt16LittleEndian(ring.AsSpan(readPos + 2, 2)) : left;
    }
}

internal readonly record struct AudioStreamInfo(int OwnerId, string OwnerName, int Volume);
