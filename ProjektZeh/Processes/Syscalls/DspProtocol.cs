using System;
using System.Buffers.Binary;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// AUD-3: OSS-Teilmenge von <c>/dev/dsp</c> (Vertrag „/dev/dsp“ im Audio-Plan). Die Nummern sind gegen <c>sys/soundcard.h</c> aus musl
/// (verweist auf <c>linux/soundcard.h</c>) für x86-64 geprüft, ebenso <c>AFMT_S16_LE</c> und <c>sizeof(audio_buf_info)</c>.
/// </summary>
internal static class DspProtocol
{
    public const uint Reset = 0x00005000, Sync = 0x00005001, Speed = 0xC0045002, SetFmt = 0xC0045005, Channels = 0xC0045006,
        SetFragment = 0xC004500A, GetFmts = 0x8004500B, GetOSpace = 0x8010500C, GetODelay = 0x80045017;

    public const int FormatS16Le = 0x10, FragmentSize = 4096, BufInfoSize = 16;

    /// <summary>Fragmente, die <c>GETOSPACE</c> meldet: Ring des Mischers geteilt durch <see cref="FragmentSize"/>.</summary>
    public const int FragmentsTotal = 32;

    public const int MinRate = 8000, MaxRate = 48000;

    public static bool KnownRequest(ulong request) =>
        request is Reset or Sync or Speed or SetFmt or Channels or SetFragment or GetFmts or GetOSpace or GetODelay;

    public static int ClampRate(int rate) => Math.Clamp(rate, MinRate, MaxRate);

    public static int ClampChannels(int channels) => channels == 1 ? 1 : 2;

    /// <summary>Schreibt <c>audio_buf_info {fragments, fragstotal, fragsize, bytes}</c> als vier Little-Endian-<c>int</c>.</summary>
    public static void WriteBufInfo(Span<byte> dest, int writableBytes)
    {
        BinaryPrimitives.WriteInt32LittleEndian(dest, writableBytes / FragmentSize);
        BinaryPrimitives.WriteInt32LittleEndian(dest[4..], FragmentsTotal);
        BinaryPrimitives.WriteInt32LittleEndian(dest[8..], FragmentSize);
        BinaryPrimitives.WriteInt32LittleEndian(dest[12..], writableBytes);
    }

    /// <summary>Größe des Arguments aus der Nummer (<c>_IOC_SIZE</c>); 0 für <c>RESET</c> und <c>SYNC</c>.</summary>
    public static int ArgSize(uint request) => (int)((request >> 16) & 0x3FFF);
}
