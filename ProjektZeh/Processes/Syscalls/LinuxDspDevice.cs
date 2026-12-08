using System;
using System.Buffers.Binary;
using System.Threading;
using ProjektZeh.Audio;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// AUD-3: ein offenes <c>/dev/dsp</c>, je open ein Strom des Mischers (Vertrag „/dev/dsp“ im Audio-Plan). Gehört der Deskriptortabelle wie
/// eventfd (<see cref="ILinuxAnonFile"/>): dup und fork teilen den Strom, erst das letzte close gibt ihn frei.
/// <para>
/// Sperre: <see cref="_gate"/> ist eine Blattsperre und dient nur dem Warten (write, SYNC, poll). Der Mischer nimmt darin seine eigene
/// Sperre (<see cref="AudioMixer.Sync"/>), nie umgekehrt. Der Mischer weckt niemanden, wenn sein Ring leerer wird; Wartende prüfen deshalb
/// alle <see cref="WaitSliceMs"/> (der Ring fasst bei 48 kHz Stereo rund 680 ms, das reicht weit).
/// </para>
/// </summary>
internal sealed class LinuxDspDevice : ILinuxPollable, ILinuxStatusFlags, ILinuxAnonFile
{
    public const int WaitSliceMs = 10;

    private const long EAGAIN = 11, EBADF = 9, EBUSY = 16, EINTR = 4, EINVAL = 22, ENOTTY = 25;

    private readonly object _gate = new();
    private readonly AudioMixer _mixer;
    private readonly AudioMixerStream _stream;
    private int _closed;

    internal LinuxDspDevice(AudioMixer mixer, AudioMixerStream stream, bool nonBlocking, LinuxStat metadata)
    {
        _mixer = mixer;
        _stream = stream;
        NonBlocking = nonBlocking;
        Metadata = metadata;
    }

    internal LinuxStat Metadata { get; }

    public bool NonBlocking { get; set; }

    /// <summary>O_WRONLY (nur Ausgabe), dazu O_NONBLOCK.</summary>
    public int StatusFlags => 1 | (NonBlocking ? LinuxPipeEnd.ONonblock : 0);

    /// <summary>
    /// ioctl mit dem Argument schon im Kernel (<paramref name="arg"/>, Länge aus der Nummer); der Aufrufer kopiert es bei <c>_IOR</c> zurück.
    /// Unbekannte Nummern -ENOTTY.
    /// </summary>
    public long Ioctl(uint request, Span<byte> arg, ILinuxAbort? abort)
    {
        if (!DspProtocol.KnownRequest(request))
        {
            return -ENOTTY;
        }

        if (arg.Length < DspProtocol.ArgSize(request))
        {
            return -EINVAL;
        }

        switch (request)
        {
            case DspProtocol.Reset:
                _stream.Drop();
                return 0;
            case DspProtocol.Sync:
                return WaitDrained(abort);
            case DspProtocol.Speed:
            {
                long r = SetFormat(_stream.Channels, DspProtocol.ClampRate(BinaryPrimitives.ReadInt32LittleEndian(arg)));
                BinaryPrimitives.WriteInt32LittleEndian(arg, _stream.Rate);
                return r;
            }

            case DspProtocol.Channels:
            {
                long r = SetFormat(DspProtocol.ClampChannels(BinaryPrimitives.ReadInt32LittleEndian(arg)), _stream.Rate);
                BinaryPrimitives.WriteInt32LittleEndian(arg, _stream.Channels);
                return r;
            }

            case DspProtocol.SetFmt:
            case DspProtocol.GetFmts:
                BinaryPrimitives.WriteInt32LittleEndian(arg, DspProtocol.FormatS16Le);
                return 0;
            case DspProtocol.SetFragment:
                return 0; // angenommen, ohne Wirkung: der Ring des Mischers hat eine feste Größe
            case DspProtocol.GetOSpace:
                DspProtocol.WriteBufInfo(arg, _stream.WritableBytes);
                return 0;
            default: // GetODelay
                BinaryPrimitives.WriteInt32LittleEndian(arg, _stream.PendingBytes);
                return 0;
        }
    }

    // Vertrag: bei nicht leerem Ring erst verwerfen, dann setzen. Ein gleichzeitiges write kann dazwischen Frames legen; dann erneut.
    private long SetFormat(int channels, int rate)
    {
        for (int i = 0; i < 8; i++)
        {
            if (_stream.TrySetFormat(channels, rate))
            {
                return 0;
            }

            _stream.Drop();
        }

        return -EBUSY;
    }

    private long WaitDrained(ILinuxAbort? abort)
    {
        lock (_gate)
        {
            while (_stream.PendingBytes != 0 && _closed == 0)
            {
                if (LinuxInterrupt.Check(abort))
                {
                    return -EINTR;
                }

                Monitor.Wait(_gate, WaitSliceMs);
            }

            return 0;
        }
    }

    public long Write(ReadOnlySpan<byte> data) => WriteAs(data, null);

    /// <summary>
    /// Nur ganze Frames. Blockierend wartet es, bis alle ganzen Frames im Ring liegen (abbrechbar); mit O_NONBLOCK die geschriebene Zahl oder
    /// -EAGAIN. Ein Rest unter einem Frame wird nicht genommen (kürzere Rückgabe); weniger als ein Frame insgesamt ist -EINVAL, damit ein
    /// Programm nicht endlos 0 bekommt.
    /// </summary>
    public long WriteAs(ReadOnlySpan<byte> data, ILinuxAbort? abort)
    {
        if (data.IsEmpty)
        {
            return 0;
        }

        int frame = _stream.Channels * 2;
        int whole = data.Length - (data.Length % frame);
        if (whole == 0)
        {
            return -EINVAL;
        }

        int done = 0;
        lock (_gate)
        {
            while (true)
            {
                if (_closed != 0)
                {
                    return done > 0 ? done : -EBADF;
                }

                done += _stream.Write(data[done..whole]);
                if (done >= whole)
                {
                    return done;
                }

                if (NonBlocking)
                {
                    return done > 0 ? done : -EAGAIN;
                }

                if (LinuxInterrupt.Check(abort))
                {
                    return done > 0 ? done : -EINTR;
                }

                Monitor.Wait(_gate, WaitSliceMs);
            }
        }
    }

    /// <summary>Nur Ausgabe: -EINVAL (Vertrag).</summary>
    public long ReadAs(Span<byte> dst, ILinuxAbort? abort) => -EINVAL;

    public short PollEvents(short events)
    {
        // POLLOUT ab einem freien Frame; nach dem Schließen meldet WritableBytes 0.
        return (events & LinuxPipe.PollOut) != 0 && _stream.WritableBytes >= _stream.Channels * 2 ? LinuxPipe.PollOut : (short)0;
    }

    public bool WaitPoll(short events, long timeoutMs, ILinuxAbort? abort)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_gate)
        {
            while (PollEvents(events) == 0)
            {
                long left = timeoutMs < 0 ? WaitSliceMs : timeoutMs - LinuxPipe.ElapsedMs(start);
                if (left <= 0 || LinuxInterrupt.Check(abort))
                {
                    return false;
                }

                Monitor.Wait(_gate, (int)Math.Min(left, WaitSliceMs));
            }

            return true;
        }
    }

    /// <summary>Letztes close: Strom freigeben (genau einmal), Wartende wecken.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _mixer.Close(_stream);
        lock (_gate)
        {
            Monitor.PulseAll(_gate);
        }
    }
}
