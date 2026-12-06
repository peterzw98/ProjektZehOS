using System;
using System.Buffers.Binary;
using System.Text;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>Inhalt von <c>ZEHOS_IOC_CREATE</c> nach der Prüfung.</summary>
internal readonly record struct ZehosCreate(int Width, int Height, string Title);

/// <summary>Inhalt von <c>ZEHOS_IOC_PRESENT</c> nach der Prüfung gegen die Größe des <c>memfd</c>.</summary>
internal readonly record struct ZehosFrame(int MemFd, int Format, ulong Offset, int Width, int Height, int StridePx, uint PaletteOffset);

/// <summary>
/// N3-F: Wire-Format von <c>/dev/zehos</c> nach dem Vertrag in <c>docs/superpowers/plans/2026-12-01-ladybird-n5-plan.md</c>
/// („Vertrag libzehos“). Reine Prüf- und Umrechnungsfunktionen ohne Cosmos-Typen, damit die Hosttests jede Grenze abdecken;
/// das Gerät selbst (Fenster, Warten, Signale) baut darauf auf. Alle Strukturen Little Endian ohne Füllbytes.
/// </summary>
internal static class ZehosDeviceProtocol
{
    public const int CreateSize = 72, FrameSize = 32, CaptureSize = 4, EventSize = 16, TitleBytes = 64;
    public const int MaxWidth = 1920, MaxHeight = 1200, MaxStridePx = 4096;
    public const int FormatRgb32 = 1, FormatIndexed8 = 2, PaletteBytes = 256 * 4;

    /// <summary>Ereignistyp „Bild gezeigt“ (<c>ZEHOS_EV_FRAME</c>); das Gerät verwirft ihn bei vollem Fach nie (<see cref="LinuxZehosDevice.Event"/>).</summary>
    public const int EventFrameShown = 11;

    /// <summary>Höchstens so viele Fenster je Prozess; darüber -EMFILE (Vertrag).</summary>
    public const int MaxWindowsPerProcess = 4;

    // _IOW('Z', nr, T) wie in Linux' asm-generic/ioctl.h: Richtung Schreiben (1) in Bit 30, Größe ab Bit 16, Typ ab Bit 8.
    public const uint IocCreate = (1u << 30) | ((uint)CreateSize << 16) | ('Z' << 8) | 1;
    public const uint IocPresent = (1u << 30) | ((uint)FrameSize << 16) | ('Z' << 8) | 2;
    public const uint IocPointerCapture = (1u << 30) | ((uint)CaptureSize << 16) | ('Z' << 8) | 3;

    /// <summary>
    /// SDL-K: wie <see cref="IocPresent"/> (gleiches Argument), wartet aber nie: -EAGAIN, solange PRESENT warten würde (Fenster verdeckt,
    /// inaktiv, noch nicht gezeigt oder ein anderes PRESENT läuft); das Bild wird dann nicht übernommen. Eine eigene Nummer statt
    /// <c>O_NONBLOCK</c>, weil libzehos das Gerät immer mit <c>O_NONBLOCK</c> öffnet und schon gebaute Programme ein wartendes PRESENT erwarten.
    /// Bereitschaft meldet poll mit POLLOUT.
    /// </summary>
    public const uint IocPresentNoWait = (1u << 30) | ((uint)FrameSize << 16) | ('Z' << 8) | 4;

    /// <summary>
    /// #831 Paket 6 (libzehos API 2): systemweite Zwischenablage (<c>struct zehos_clip</c>: u64 Zeiger, u32 Länge, u32 reserviert = 0) und
    /// Vollbild (u32 an/aus). CLIP_GET ist <c>_IOWR</c> (Richtung 3), weil es in den Puffer des Programms schreibt.
    /// </summary>
    public const int ClipSize = 16, FullscreenSize = 4, ClipMax = 65536;

    public const uint IocClipSet = (1u << 30) | ((uint)ClipSize << 16) | ('Z' << 8) | 5;
    public const uint IocClipGet = (3u << 30) | ((uint)ClipSize << 16) | ('Z' << 8) | 6;
    public const uint IocFullscreen = (1u << 30) | ((uint)FullscreenSize << 16) | ('Z' << 8) | 7;

    /// <summary>Ereignistyp Vollbild (<c>ZEHOS_EV_FULLSCREEN</c>): code 1 an, 0 aus; kommt bei jeder Änderung, auch wenn ZehOS es beendet.</summary>
    public const int EventFullscreen = 12;

    private const long EINVAL = 22, EFAULT = 14, EMFILE = 24, E2BIG = 7;

    /// <summary>Liest <c>struct zehos_clip</c>; -EFAULT bei zu kurzem Argument, -EINVAL bei reserved ≠ 0, für SET (<paramref name="set"/>) -E2BIG über <see cref="ClipMax"/>.</summary>
    public static long ReadClip(ReadOnlySpan<byte> arg, bool set, out ulong data, out uint length)
    {
        data = 0;
        length = 0;
        if (arg.Length < ClipSize)
            return -EFAULT;
        if (BinaryPrimitives.ReadUInt32LittleEndian(arg[12..]) != 0)
            return -EINVAL;
        data = BinaryPrimitives.ReadUInt64LittleEndian(arg);
        length = BinaryPrimitives.ReadUInt32LittleEndian(arg[8..]);
        // GET: ein größerer Puffer schadet nicht, der Kernel schreibt nie mehr als ClipMax.
        if (set && length > ClipMax)
            return -E2BIG;
        return 0;
    }

    /// <summary>Prüft das Argument von <c>ZEHOS_IOC_CREATE</c>; 0 oder -EINVAL. Der Titel endet am ersten NUL und muss eines enthalten.</summary>
    public static long ParseCreate(ReadOnlySpan<byte> arg, out ZehosCreate create)
    {
        create = default;
        if (arg.Length < CreateSize)
            return -EFAULT;
        uint w = BinaryPrimitives.ReadUInt32LittleEndian(arg);
        uint h = BinaryPrimitives.ReadUInt32LittleEndian(arg[4..]);
        if (w < 1 || w > MaxWidth || h < 1 || h > MaxHeight)
            return -EINVAL;
        ReadOnlySpan<byte> title = arg.Slice(8, TitleBytes);
        int nul = title.IndexOf((byte)0);
        if (nul < 0)
            return -EINVAL;
        // Ungültiges UTF-8 wird ersetzt statt abgelehnt: Der Titel ist Anzeige, kein Name im Dateisystem.
        create = new ZehosCreate((int)w, (int)h, Encoding.UTF8.GetString(title[..nul]));
        return 0;
    }

    /// <summary>
    /// Prüft das Argument von <c>ZEHOS_IOC_PRESENT</c> gegen die Länge des <c>memfd</c> (<paramref name="memLength"/>, nach dem Auflösen
    /// von <see cref="ZehosFrame.MemFd"/>; deshalb zweistufig: <see cref="ReadFrame"/> liefert den fd, diese Methode die Grenzen).
    /// 0, -EINVAL (Format, Maße, Stride) oder -EFAULT (Bereich außerhalb des <c>memfd</c>).
    /// </summary>
    public static long CheckFrame(in ZehosFrame frame, long memLength)
    {
        if (frame.Format != FormatRgb32 && frame.Format != FormatIndexed8)
            return -EINVAL;
        if (frame.Width < 1 || frame.Width > MaxWidth || frame.Height < 1 || frame.Height > MaxHeight)
            return -EINVAL;
        if (frame.StridePx < frame.Width || frame.StridePx > MaxStridePx)
            return -EINVAL;
        if (memLength < 0)
            return -EINVAL;
        int bpp = frame.Format == FormatRgb32 ? 4 : 1;
        // Letzte Zeile nur bis width: libzehos legt das Bild dicht ab, ein Stride-Rest hinter der letzten Zeile ist nicht nötig.
        ulong bytes = (ulong)(frame.Height - 1) * (ulong)frame.StridePx * (ulong)bpp + (ulong)frame.Width * (ulong)bpp;
        if (frame.Offset > (ulong)memLength || bytes > (ulong)memLength - frame.Offset)
            return -EFAULT;
        if (frame.Format == FormatIndexed8)
        {
            if ((frame.PaletteOffset & 3) != 0)
                return -EINVAL;
            if ((ulong)frame.PaletteOffset + PaletteBytes > (ulong)memLength)
                return -EFAULT;
        }
        return 0;
    }

    /// <summary>Liest <c>struct zehos_frame</c> ohne Prüfung der Werte; -EFAULT bei zu kurzem Argument.</summary>
    public static long ReadFrame(ReadOnlySpan<byte> arg, out ZehosFrame frame)
    {
        frame = default;
        if (arg.Length < FrameSize)
            return -EFAULT;
        int Clamp(uint v) => v > int.MaxValue ? int.MaxValue : (int)v;
        frame = new ZehosFrame(
            BinaryPrimitives.ReadInt32LittleEndian(arg),
            Clamp(BinaryPrimitives.ReadUInt32LittleEndian(arg[4..])),
            BinaryPrimitives.ReadUInt64LittleEndian(arg[8..]),
            Clamp(BinaryPrimitives.ReadUInt32LittleEndian(arg[16..])),
            Clamp(BinaryPrimitives.ReadUInt32LittleEndian(arg[20..])),
            Clamp(BinaryPrimitives.ReadUInt32LittleEndian(arg[24..])),
            BinaryPrimitives.ReadUInt32LittleEndian(arg[28..]));
        return 0;
    }

    /// <summary>Schreibt ein Ereignis als <c>zehos_event</c> (4 × i32) an den Anfang von <paramref name="dest"/>.</summary>
    public static void WriteEvent(Span<byte> dest, int type, int code, int x, int y)
    {
        BinaryPrimitives.WriteInt32LittleEndian(dest, type);
        BinaryPrimitives.WriteInt32LittleEndian(dest[4..], code);
        BinaryPrimitives.WriteInt32LittleEndian(dest[8..], x);
        BinaryPrimitives.WriteInt32LittleEndian(dest[12..], y);
    }

    /// <summary>Wie viele ganze Ereignisse ein read der Länge <paramref name="count"/> aufnimmt; -EINVAL unter 16 Byte wie Linux' evdev.</summary>
    public static long EventsFor(long count) => count < EventSize ? -EINVAL : count / EventSize;

    /// <summary>Darf ein Prozess mit <paramref name="open"/> offenen Fenstern ein weiteres öffnen? 0 oder -EMFILE.</summary>
    public static long CheckWindowQuota(int open) => open >= MaxWindowsPerProcess ? -EMFILE : 0;
}
