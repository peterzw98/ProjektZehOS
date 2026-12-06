using System;
using System.Buffers.Binary;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests.Processes;

/// <summary>#831 Paket 6 (libzehos API 2): Zwischenablage und Vollbild über /dev/zehos mit Ersatzfenster und Ersatzspeicher.</summary>
[TestClass]
[DoNotParallelize] // DesktopClipboard ist statisch und wird auch von den Terminaltests benutzt.
public sealed class LinuxZehosClipboardTests
{
    private const long EAGAIN = 11, EINVAL = 22, EPIPE = 32, EFAULT = 14, E2BIG = 7, ENOTTY = 25;
    private const ulong Base = 0x10000;

    private sealed class FakeWindow : IZehosWindow
    {
        public bool Focus = true;
        public bool? Fullscreen;
        public IZehosWindowSink Sink = null!;

        public bool CanPresent => true;

        public long Present(uint[] pixels, int width, int height, bool wait, ILinuxAbort? abort) => 0;

        public bool SetPointerCapture(bool on) => true;

        public bool HasFocus => Focus;

        public bool SetFullscreen(bool on)
        {
            if (on && !Focus)
                return false;
            Fullscreen = on;
            return true;
        }

        public void Dispose() { }
    }

    private sealed class FakeHost : IZehosWindowHost
    {
        public FakeWindow? Last;

        public IZehosWindow? Open(string title, int width, int height, IZehosWindowSink sink) => Last = new FakeWindow { Sink = sink };
    }

    private sealed class Mem : IUserMemory
    {
        public readonly byte[] Data = new byte[200_000];

        public bool TryRead(ulong addr, Span<byte> dst)
        {
            if (!UserRange.Contains(Base, Base + (ulong)Data.Length, addr, (ulong)dst.Length)) return false;
            Data.AsSpan((int)(addr - Base), dst.Length).CopyTo(dst);
            return true;
        }

        public bool TryWrite(ulong addr, ReadOnlySpan<byte> src)
        {
            if (!UserRange.Contains(Base, Base + (ulong)Data.Length, addr, (ulong)src.Length)) return false;
            src.CopyTo(Data.AsSpan((int)(addr - Base)));
            return true;
        }

        public bool CanWrite(ulong addr, ulong length) => UserRange.Contains(Base, Base + (ulong)Data.Length, addr, length);

        public bool TryReadCString(ulong addr, int max, out string s)
        {
            s = "";
            return false;
        }
    }

    private static byte[] Clip(ulong data, uint length, uint reserved = 0)
    {
        var b = new byte[ZehosDeviceProtocol.ClipSize];
        BinaryPrimitives.WriteUInt64LittleEndian(b, data);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), length);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), reserved);
        return b;
    }

    private static (LinuxZehosDevice Device, FakeWindow Window) Window(FakeHost host)
    {
        var hub = new ZehosDeviceHub(host);
        Assert.AreEqual(0L, hub.Open(7, true, out LinuxZehosDevice? d));
        var create = new byte[ZehosDeviceProtocol.CreateSize];
        BinaryPrimitives.WriteUInt32LittleEndian(create, 10);
        BinaryPrimitives.WriteUInt32LittleEndian(create.AsSpan(4), 10);
        create[8] = (byte)'t';
        Assert.AreEqual(0L, Ioctl(d!, ZehosDeviceProtocol.IocCreate, create, null));
        return (d!, host.Last!);
    }

    private static long Ioctl(LinuxZehosDevice d, uint req, byte[] arg, IUserMemory? mem) => d.Ioctl(req, arg, _ => null, null, mem);

    private static long Set(LinuxZehosDevice d, Mem mem, byte[] text)
    {
        text.CopyTo(mem.Data, 0);
        return Ioctl(d, ZehosDeviceProtocol.IocClipSet, Clip(Base, (uint)text.Length), mem);
    }

    [TestInitialize]
    public void Reset() => DesktopClipboard.Clear();

    [TestMethod]
    public void NumbersAndSizesFollowLinuxIoctlEncoding()
    {
        Assert.AreEqual(0x40105a05u, ZehosDeviceProtocol.IocClipSet);
        Assert.AreEqual(0xc0105a06u, ZehosDeviceProtocol.IocClipGet);
        Assert.AreEqual(0x40045a07u, ZehosDeviceProtocol.IocFullscreen);
        // API 1 bleibt unverändert.
        Assert.AreEqual(0x40485a01u, ZehosDeviceProtocol.IocCreate);
        Assert.AreEqual(0x40205a02u, ZehosDeviceProtocol.IocPresent);
        Assert.AreEqual(0x40045a03u, ZehosDeviceProtocol.IocPointerCapture);
        Assert.AreEqual(0x40205a04u, ZehosDeviceProtocol.IocPresentNoWait);
        Assert.IsTrue(LinuxZehosDevice.KnownRequest(ZehosDeviceProtocol.IocClipSet));
        Assert.IsTrue(LinuxZehosDevice.KnownRequest(ZehosDeviceProtocol.IocClipGet));
        Assert.IsTrue(LinuxZehosDevice.KnownRequest(ZehosDeviceProtocol.IocFullscreen));
        Assert.IsFalse(LinuxZehosDevice.KnownRequest((1u << 30) | (4u << 16) | ('Z' << 8) | 8));
    }

    [TestMethod]
    public void SetThenGetRoundTripsUtf8AndReportsFullLength()
    {
        var (d, _) = Window(new FakeHost());
        var mem = new Mem();
        byte[] text = Encoding.UTF8.GetBytes("Grüße aus Ladybird");
        Assert.AreEqual(0L, Set(d, mem, text));
        Assert.AreEqual("Grüße aus Ladybird", DesktopClipboard.Text);

        Array.Clear(mem.Data);
        // Nur Länge abfragen (Puffer 0), dann zu kleiner Puffer: volle Länge, höchstens length Bytes geschrieben.
        Assert.AreEqual((long)text.Length, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(0, 0), mem));
        Assert.AreEqual((long)text.Length, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(Base, 4), mem));
        CollectionAssert.AreEqual(text[..4], mem.Data[..4]);
        Assert.AreEqual(0, mem.Data[4]);
        Assert.AreEqual((long)text.Length, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(Base, 1000), mem));
        CollectionAssert.AreEqual(text, mem.Data[..text.Length]);
    }

    [TestMethod]
    public void LimitsAndBadArgumentsAreRejected()
    {
        var (d, _) = Window(new FakeHost());
        var mem = new Mem();
        DesktopClipboard.Text = "alt";
        Assert.AreEqual(-E2BIG, Ioctl(d, ZehosDeviceProtocol.IocClipSet, Clip(Base, ZehosDeviceProtocol.ClipMax + 1), mem));
        Assert.AreEqual(-EINVAL, Ioctl(d, ZehosDeviceProtocol.IocClipSet, Clip(Base, 1, reserved: 1), mem));
        Assert.AreEqual(-EINVAL, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(Base, 1, reserved: 1), mem));
        Assert.AreEqual(-EFAULT, Ioctl(d, ZehosDeviceProtocol.IocClipSet, Clip(8, 3), mem));
        Assert.AreEqual(-EFAULT, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(8, 3), mem));
        Assert.AreEqual(-EFAULT, Ioctl(d, ZehosDeviceProtocol.IocClipSet, new byte[8], mem));
        Assert.AreEqual("alt", DesktopClipboard.Text, "abgelehnte Aufrufe ändern die Ablage nicht");

        // Genau 64 KiB gehen, leerer Text leert die Ablage.
        var full = new byte[ZehosDeviceProtocol.ClipMax];
        full.AsSpan().Fill((byte)'a');
        Assert.AreEqual(0L, Set(d, mem, full));
        Assert.AreEqual((long)ZehosDeviceProtocol.ClipMax, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(0, 0), mem));
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocClipSet, Clip(0, 0), mem));
        Assert.AreEqual("", DesktopClipboard.Text);
    }

    [TestMethod]
    public void InvalidUtf8IsReplacedAndStaysWithinLimit()
    {
        var (d, _) = Window(new FakeHost());
        var mem = new Mem();
        // 64 KiB ungültiger Bytes würden als U+FFFD dreimal so lang; die Ablage kürzt auf ZEHOS_CLIP_MAX an einer Zeichengrenze.
        var bad = new byte[ZehosDeviceProtocol.ClipMax];
        bad.AsSpan().Fill(0xff);
        Assert.AreEqual(0L, Set(d, mem, bad));
        long n = Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(0, 0), mem);
        Assert.IsTrue(n > 0 && n <= ZehosDeviceProtocol.ClipMax, $"Länge {n}");
        Assert.AreEqual(0, n % 3, "nur ganze Ersatzzeichen");
    }

    [TestMethod]
    public void OnlyTheFocusedWindowReadsOrWritesTheClipboard()
    {
        var (d, w) = Window(new FakeHost());
        var mem = new Mem();
        DesktopClipboard.Text = "geheim";
        w.Focus = false;
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(Base, 100), mem));
        Assert.AreEqual(0, mem.Data[0], "im Hintergrund wird nichts geschrieben");
        Assert.AreEqual(-EAGAIN, Set(d, mem, Encoding.UTF8.GetBytes("fremd")));
        Assert.AreEqual("geheim", DesktopClipboard.Text);
    }

    [TestMethod]
    public void WithoutCreateOrAfterCloseTheCallsFail()
    {
        var hub = new ZehosDeviceHub(new FakeHost());
        Assert.AreEqual(0L, hub.Open(7, true, out LinuxZehosDevice? bare));
        var mem = new Mem();
        Assert.AreEqual(-EINVAL, Ioctl(bare!, ZehosDeviceProtocol.IocClipGet, Clip(Base, 1), mem));
        Assert.AreEqual(-EINVAL, Ioctl(bare!, ZehosDeviceProtocol.IocFullscreen, new byte[4], mem));

        var (d, w) = Window(new FakeHost());
        w.Sink.Closed();
        Assert.AreEqual(-EPIPE, Ioctl(d, ZehosDeviceProtocol.IocClipGet, Clip(Base, 1), mem));
        Assert.AreEqual(-EPIPE, Ioctl(d, ZehosDeviceProtocol.IocFullscreen, new byte[4], mem));
    }

    [TestMethod]
    public void FullscreenOnNeedsFocusOffAlwaysSucceeds()
    {
        var (d, w) = Window(new FakeHost());
        byte[] on = { 1, 0, 0, 0 }, off = new byte[4];
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocFullscreen, on, null));
        Assert.AreEqual(true, w.Fullscreen);
        w.Focus = false;
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocFullscreen, on, null));
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocFullscreen, off, null));
        Assert.AreEqual(false, w.Fullscreen);
        Assert.AreEqual(-EFAULT, Ioctl(d, ZehosDeviceProtocol.IocFullscreen, new byte[2], null));
    }

    [TestMethod]
    public void UnknownNumbersStayNotty()
    {
        var (d, _) = Window(new FakeHost());
        Assert.AreEqual(-ENOTTY, Ioctl(d, (1u << 30) | (4u << 16) | ('Z' << 8) | 8, new byte[4], null));
    }
}
