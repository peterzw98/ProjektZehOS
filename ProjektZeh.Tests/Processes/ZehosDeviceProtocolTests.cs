using System;
using System.Buffers.Binary;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests.Processes;

/// <summary>N3-F: Wire-Format von /dev/zehos (Vertrag libzehos im N5-Plan).</summary>
[TestClass]
public sealed class ZehosDeviceProtocolTests
{
    private const long EINVAL = 22, EFAULT = 14, EMFILE = 24;

    private static byte[] Create(uint w, uint h, string title, bool nul = true)
    {
        var b = new byte[ZehosDeviceProtocol.CreateSize];
        BinaryPrimitives.WriteUInt32LittleEndian(b, w);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), h);
        byte[] t = Encoding.UTF8.GetBytes(title);
        t.CopyTo(b, 8);
        if (!nul)
            b.AsSpan(8 + t.Length).Fill((byte)'x');
        return b;
    }

    private static byte[] Frame(int fd, uint format, ulong offset, uint w, uint h, uint stride, uint pal)
    {
        var b = new byte[ZehosDeviceProtocol.FrameSize];
        BinaryPrimitives.WriteInt32LittleEndian(b, fd);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), format);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), offset);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), w);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(20), h);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24), stride);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(28), pal);
        return b;
    }

    private static long Check(byte[] frame, long memLength)
    {
        Assert.AreEqual(0, ZehosDeviceProtocol.ReadFrame(frame, out ZehosFrame f));
        return ZehosDeviceProtocol.CheckFrame(f, memLength);
    }

    [TestMethod]
    public void IoctlNumbersMatchLinuxIow()
    {
        // _IOW('Z', 1, 72 Byte) = 0x40485a01 usw., wie ein C-Compiler sie aus zehos.h berechnet.
        Assert.AreEqual(0x40485A01u, ZehosDeviceProtocol.IocCreate);
        Assert.AreEqual(0x40205A02u, ZehosDeviceProtocol.IocPresent);
        Assert.AreEqual(0x40045A03u, ZehosDeviceProtocol.IocPointerCapture);
        Assert.AreEqual(0x40205A04u, ZehosDeviceProtocol.IocPresentNoWait);
    }

    [TestMethod]
    public void CreateAcceptsBoundsAndUtf8Title()
    {
        Assert.AreEqual(0, ZehosDeviceProtocol.ParseCreate(Create(1920, 1200, "Größe"), out ZehosCreate c));
        Assert.AreEqual(new ZehosCreate(1920, 1200, "Größe"), c);
        Assert.AreEqual(0, ZehosDeviceProtocol.ParseCreate(Create(1, 1, ""), out c));
        Assert.AreEqual("", c.Title);
    }

    [TestMethod]
    public void CreateRejectsSizeOutOfRangeTitleWithoutNulShortArgument()
    {
        Assert.AreEqual(-EINVAL, ZehosDeviceProtocol.ParseCreate(Create(0, 10, "a"), out _));
        Assert.AreEqual(-EINVAL, ZehosDeviceProtocol.ParseCreate(Create(1921, 10, "a"), out _));
        Assert.AreEqual(-EINVAL, ZehosDeviceProtocol.ParseCreate(Create(10, 0, "a"), out _));
        Assert.AreEqual(-EINVAL, ZehosDeviceProtocol.ParseCreate(Create(10, 1201, "a"), out _));
        Assert.AreEqual(-EINVAL, ZehosDeviceProtocol.ParseCreate(Create(10, 10, "a", nul: false), out _));
        Assert.AreEqual(-EFAULT, ZehosDeviceProtocol.ParseCreate(new byte[71], out _));
    }

    [TestMethod]
    public void FrameRgb32DenseAndStrided()
    {
        Assert.AreEqual(0, Check(Frame(3, 1, 0, 4, 2, 4, 0), 32));
        Assert.AreEqual(-EFAULT, Check(Frame(3, 1, 0, 4, 2, 4, 0), 31));
        // Mit Stride: letzte Zeile nur bis width.
        Assert.AreEqual(0, Check(Frame(3, 1, 8, 2, 2, 4, 0), 8 + 16 + 8));
        Assert.AreEqual(-EFAULT, Check(Frame(3, 1, 8, 2, 2, 4, 0), 8 + 16 + 7));
        Assert.AreEqual(-EFAULT, Check(Frame(3, 1, ulong.MaxValue, 1, 1, 1, 0), 4096));
    }

    [TestMethod]
    public void FrameRejectsFormatSizeStride()
    {
        Assert.AreEqual(-EINVAL, Check(Frame(3, 0, 0, 4, 2, 4, 0), 4096));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 3, 0, 4, 2, 4, 0), 4096));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 1, 0, 0, 2, 4, 0), 4096));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 1, 0, 1921, 1, 4096, 0), 1 << 24));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 1, 0, 4, 1201, 4, 0), 1 << 24));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 1, 0, 4, 2, 3, 0), 4096));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 1, 0, 4, 2, 4097, 0), 1 << 24));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 1, 0, 4, 2, uint.MaxValue, 0), 1 << 24));
    }

    [TestMethod]
    public void FrameIndexed8NeedsAlignedPaletteInside()
    {
        // 4 × 2 Pixel zu 1 Byte, Palette dahinter bei 8.
        Assert.AreEqual(0, Check(Frame(3, 2, 0, 4, 2, 4, 8), 8 + 1024));
        Assert.AreEqual(-EFAULT, Check(Frame(3, 2, 0, 4, 2, 4, 8), 8 + 1023));
        Assert.AreEqual(-EINVAL, Check(Frame(3, 2, 0, 4, 2, 4, 6), 8 + 1024));
        Assert.AreEqual(-EFAULT, Check(Frame(3, 2, 0, 4, 2, 4, uint.MaxValue & ~3u), 8 + 1024));
    }

    [TestMethod]
    public void FrameShortArgumentIsFault()
    {
        Assert.AreEqual(-EFAULT, ZehosDeviceProtocol.ReadFrame(new byte[31], out _));
    }

    [TestMethod]
    public void EventsWholeRecordsOnly()
    {
        Assert.AreEqual(-EINVAL, ZehosDeviceProtocol.EventsFor(15));
        Assert.AreEqual(1, ZehosDeviceProtocol.EventsFor(16));
        Assert.AreEqual(2, ZehosDeviceProtocol.EventsFor(47));
        var b = new byte[16];
        ZehosDeviceProtocol.WriteEvent(b, 3, -1, 640, 480);
        CollectionAssert.AreEqual(new byte[] { 3, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x80, 2, 0, 0, 0xE0, 1, 0, 0 }, b);
    }

    [TestMethod]
    public void WindowQuotaFourPerProcess()
    {
        for (int i = 0; i < 4; i++)
            Assert.AreEqual(0, ZehosDeviceProtocol.CheckWindowQuota(i));
        Assert.AreEqual(-EMFILE, ZehosDeviceProtocol.CheckWindowQuota(4));
    }
}
