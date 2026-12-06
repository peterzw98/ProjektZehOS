using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests.Processes;

/// <summary>N3-F: Gerät /dev/zehos (Fenster, Ereignisse, Schließen, Fenstergrenze) mit Ersatzfenster.</summary>
[TestClass]
public sealed class LinuxZehosDeviceTests
{
    private const long EAGAIN = 11, EINVAL = 22, EBUSY = 16, ENODEV = 19, EPIPE = 32, EMFILE = 24, EBADF = 9, EFAULT = 14, ENOTTY = 25;

    private static readonly byte[] CaptureOn = { 1, 0, 0, 0 };

    private sealed class FakeWindow : IZehosWindow
    {
        public string Title = "";
        public int Width, Height, Presents, Disposed;
        public uint[] Last = Array.Empty<uint>();
        public bool Focus = true;
        public bool? Capture;
        public IZehosWindowSink Sink = null!;

        public volatile bool Block, Entered, CloseOnRelease;
        public volatile bool Ready = true;
        public int ShowAttempts;

        public bool CanPresent => Ready;

        public long Present(uint[] pixels, int width, int height, bool wait, ILinuxAbort? abort)
        {
            ShowAttempts++;
            if (!wait && !Ready)
                return -11;
            Entered = true;
            while (Block)
                Thread.Sleep(5);
            if (CloseOnRelease)
                Sink.Closed(); // der Benutzer schließt, während der Halter noch im Fenster steht
            Presents++;
            Last = pixels.AsSpan(0, width * height).ToArray();
            return 0;
        }

        public bool SetPointerCapture(bool on)
        {
            if (on && !Focus)
                return false;
            Capture = on;
            return true;
        }

        public bool? Fullscreen;

        public bool HasFocus => Focus;

        public bool SetFullscreen(bool on)
        {
            if (on && !Focus)
                return false;
            Fullscreen = on;
            return true;
        }

        public void Dispose() => Disposed++;
    }

    private sealed class FakeHost : IZehosWindowHost
    {
        public readonly List<FakeWindow> Windows = new();

        public IZehosWindow? Open(string title, int width, int height, IZehosWindowSink sink)
        {
            var w = new FakeWindow { Title = title, Width = width, Height = height, Sink = sink };
            Windows.Add(w);
            return w;
        }
    }

    private sealed class Mem(byte[] data) : IZehosPixelSource
    {
        public long Length => data.Length;

        public long ReadAt(long at, Span<byte> dst)
        {
            if (at >= data.Length)
                return 0;
            int n = (int)Math.Min(dst.Length, data.Length - at);
            data.AsSpan((int)at, n).CopyTo(dst);
            return n;
        }
    }

    private static byte[] Create(uint w, uint h, string title)
    {
        var b = new byte[ZehosDeviceProtocol.CreateSize];
        BinaryPrimitives.WriteUInt32LittleEndian(b, w);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), h);
        Encoding.UTF8.GetBytes(title).CopyTo(b, 8);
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

    private static LinuxZehosDevice Open(ZehosDeviceHub hub, int pid = 7, bool nonBlocking = true)
    {
        Assert.AreEqual(0L, hub.Open(pid, nonBlocking, out LinuxZehosDevice? d));
        return d!;
    }

    private static long Ioctl(LinuxZehosDevice d, uint req, byte[] arg, IZehosPixelSource? mem = null) =>
        d.Ioctl(req, arg, fd => fd == 5 ? mem : null, null);

    [TestMethod]
    public void CreateOpensWindowOnceAndRejectsSecond()
    {
        var host = new FakeHost();
        var hub = new ZehosDeviceHub(host);
        LinuxZehosDevice d = Open(hub);
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(320, 200, "Rechner")));
        Assert.AreEqual(1, host.Windows.Count);
        Assert.AreEqual("Rechner", host.Windows[0].Title);
        Assert.AreEqual(320, host.Windows[0].Width);
        Assert.AreEqual(-EBUSY, Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(320, 200, "x")));
        Assert.AreEqual(-EINVAL, Ioctl(Open(hub), ZehosDeviceProtocol.IocCreate, Create(0, 200, "x")));
    }

    [TestMethod]
    public void WithoutDesktopOpenFailsWithEnodev()
    {
        var hub = new ZehosDeviceHub(null);
        Assert.AreEqual(-ENODEV, hub.Open(1, false, out LinuxZehosDevice? d));
        Assert.IsNull(d);
    }

    [TestMethod]
    public void PresentRgbHonoursStrideOffsetAndMasksAlpha()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Assert.AreEqual(-EINVAL, Ioctl(d, ZehosDeviceProtocol.IocPresent, Frame(5, 1, 0, 2, 2, 2, 0), new Mem(new byte[16])), "ohne CREATE");
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t"));
        // Offset 8, Stride 3 Pixel: Zeile 0 bei 8, Zeile 1 bei 20.
        var data = new byte[8 + 3 * 4 + 2 * 4];
        uint[] px = { 0xFF112233, 0x00445566, 0xDEADBEEF, 0x00778899, 0x00AABBCC };
        int[] at = { 8, 12, 16, 20, 24 };
        for (int i = 0; i < px.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at[i]), px[i]);
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocPresent, Frame(5, 1, 8, 2, 2, 3, 0), new Mem(data)));
        CollectionAssert.AreEqual(new uint[] { 0x112233, 0x445566, 0x778899, 0xAABBCC }, host.Windows[0].Last);
        Assert.AreEqual(-EBUSY, Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t")), "CREATE nach dem ersten Bild");
    }

    [TestMethod]
    public void PresentIndexedUsesPalette()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(3, 1, "t"));
        var data = new byte[4 + 1024];
        data[0] = 0; data[1] = 2; data[2] = 255;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4 + 0 * 4), 0xFF000001);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4 + 2 * 4), 0x00000002);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4 + 255 * 4), 0x00FFFFFF);
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocPresent, Frame(5, 2, 0, 3, 1, 3, 4), new Mem(data)));
        CollectionAssert.AreEqual(new uint[] { 1, 2, 0xFFFFFF }, host.Windows[0].Last);
    }

    [TestMethod]
    public void PresentRejectsShortMemfdAndUnknownFd()
    {
        LinuxZehosDevice d = Open(new ZehosDeviceHub(new FakeHost()));
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        Assert.AreEqual(-EFAULT, Ioctl(d, ZehosDeviceProtocol.IocPresent, Frame(5, 1, 0, 4, 4, 4, 0), new Mem(new byte[63])));
        Assert.AreEqual(-EBADF, Ioctl(d, ZehosDeviceProtocol.IocPresent, Frame(6, 1, 0, 4, 4, 4, 0), new Mem(new byte[64])));
        Assert.AreEqual(-ENOTTY, Ioctl(d, 0x5401, Array.Empty<byte>()));
        Assert.IsFalse(LinuxZehosDevice.KnownRequest(0x5401));
        Assert.IsTrue(LinuxZehosDevice.KnownRequest(ZehosDeviceProtocol.IocPresent));
    }

    [TestMethod]
    public void ReadDeliversWholeEventsThenEagain()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollIn));
        var buf = new byte[40];
        Assert.AreEqual(-EAGAIN, d.ReadAs(buf, null));
        host.Windows[0].Sink.Event(1, 65, 0, 0);
        host.Windows[0].Sink.Event(3, 0, 10, 20);
        host.Windows[0].Sink.Event(4, 1, 0, 0);
        Assert.AreEqual(LinuxPipe.PollIn, d.PollEvents(LinuxPipe.PollIn));
        Assert.AreEqual(-EINVAL, d.ReadAs(new byte[15], null));
        Assert.AreEqual(32L, d.ReadAs(buf, null), "nur ganze Ereignisse");
        Assert.AreEqual(1, BinaryPrimitives.ReadInt32LittleEndian(buf));
        Assert.AreEqual(65, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(4)));
        Assert.AreEqual(3, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(16)));
        Assert.AreEqual(20, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(28)));
        Assert.AreEqual(16L, d.ReadAs(buf, null));
        Assert.AreEqual(-EAGAIN, d.ReadAs(buf, null));
    }

    [TestMethod]
    public void OverflowNeverDropsFrameConfirmationAheadOfPointerEvents()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        IZehosWindowSink sink = host.Windows[0].Sink;
        int frame = ZehosDeviceProtocol.EventFrameShown;
        sink.Event(frame, 1, 100, 50);
        for (int i = 0; i < LinuxZehosDevice.MaxQueuedEvents - 1; i++)
        {
            sink.Event(4, 1, i, 0);
        }

        // Fach voll: die Bestätigung bleibt vorn, statt ihrer fällt der älteste Klick weg.
        sink.Event(4, 1, 9999, 0);
        var buf = new byte[ZehosDeviceProtocol.EventSize * (LinuxZehosDevice.MaxQueuedEvents + 1)];
        Assert.AreEqual((long)ZehosDeviceProtocol.EventSize * LinuxZehosDevice.MaxQueuedEvents, d.ReadAs(buf, null));
        Assert.AreEqual(frame, BinaryPrimitives.ReadInt32LittleEndian(buf));
        Assert.AreEqual(100, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(8)));
        Assert.AreEqual(1, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(16 + 8)), "Klick 0 fällt weg, Reihenfolge der übrigen bleibt");
        Assert.AreEqual(9999, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(16 * (LinuxZehosDevice.MaxQueuedEvents - 1) + 8)));

        // Zwei Bestätigungen direkt hintereinander: die ältere darf weg, die neuere gilt.
        sink.Event(frame, 2, 10, 10);
        sink.Event(frame, 3, 20, 20);
        for (int i = 0; i < LinuxZehosDevice.MaxQueuedEvents - 2; i++)
        {
            sink.Event(4, 1, i, 0);
        }

        sink.Event(4, 1, 9999, 0);
        Assert.AreEqual((long)ZehosDeviceProtocol.EventSize * LinuxZehosDevice.MaxQueuedEvents, d.ReadAs(buf, null));
        Assert.AreEqual(frame, BinaryPrimitives.ReadInt32LittleEndian(buf));
        Assert.AreEqual(3, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(4)));
        Assert.AreEqual(4, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(16)));
        Assert.AreEqual(0, BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(16 + 8)));
    }

    [TestMethod]
    public void BlockingReadWakesOnEvent()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host), nonBlocking: false);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        long got = 0;
        var t = new Thread(() => got = d.ReadAs(new byte[16], null));
        t.Start();
        Thread.Sleep(50);
        host.Windows[0].Sink.Event(2, 13, 0, 0);
        Assert.IsTrue(t.Join(5000));
        Assert.AreEqual(16L, got);
    }

    [TestMethod]
    public void CloseByUserGivesHupEofEpipeAndCallsHubOnce()
    {
        var host = new FakeHost();
        var hub = new ZehosDeviceHub(host);
        var closed = new List<LinuxZehosDevice>();
        hub.WindowClosed = closed.Add;
        LinuxZehosDevice d = Open(hub, pid: 42, nonBlocking: false);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        host.Windows[0].Sink.Event(1, 1, 0, 0);
        host.Windows[0].Sink.Closed();
        host.Windows[0].Sink.Closed();
        Assert.AreEqual(1, closed.Count);
        Assert.AreSame(d, closed[0]);
        Assert.AreEqual(42, closed[0].OwnerPid);
        Assert.IsTrue(d.Held, "fd noch offen: die Frist gilt weiter");
        Assert.AreEqual((short)(LinuxPipe.PollIn | LinuxPipe.PollHup), d.PollEvents(LinuxPipe.PollIn));
        Assert.AreEqual((short)LinuxPipe.PollHup, d.PollEvents(0), "POLLHUP auch ungefragt");
        Assert.AreEqual(16L, d.ReadAs(new byte[16], null), "Rest vor dem Ende");
        Assert.AreEqual(0L, d.ReadAs(new byte[16], null), "blockierendes read endet mit 0");
        Assert.AreEqual(-EPIPE, Ioctl(d, ZehosDeviceProtocol.IocPresent, Frame(5, 1, 0, 4, 4, 4, 0), new Mem(new byte[64])));
        Assert.AreEqual(0, host.Windows[0].Presents);
        d.Close();
        Assert.IsFalse(d.Held, "letztes close");
    }

    private sealed class Flag : ILinuxAbort
    {
        public volatile bool Set;

        public bool IsAborted => Set;
    }

    [TestMethod]
    public void PresentWaiterLeavesOnAbortAndOnUserClose()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host), nonBlocking: false);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        FakeWindow w = host.Windows[0];
        w.Block = true;
        var mem = new Mem(new byte[64]);
        byte[] frame = Frame(5, 1, 0, 4, 4, 4, 0);

        // Halter blockiert im Fenster (verdeckt); ein zweiter PRESENT wartet auf den Puffer.
        long holder = 1;
        var t1 = new Thread(() => holder = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, null));
        t1.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => w.Entered, 5000));

        var abort = new Flag();
        long second = 1;
        var t2 = new Thread(() => second = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, abort));
        t2.Start();
        Thread.Sleep(120);
        abort.Set = true;
        Assert.IsTrue(t2.Join(5000), "Abbruch löst den Wartenden, obwohl der Halter weiter blockiert");
        Assert.AreEqual(-4L, second);

        long third = 1;
        var t3 = new Thread(() => third = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, new Flag()));
        t3.Start();
        Thread.Sleep(120);
        w.Sink.Closed();
        Assert.IsTrue(t3.Join(5000), "Schließen löst den Wartenden");
        Assert.AreEqual(-EPIPE, third);

        w.Block = false;
        Assert.IsTrue(t1.Join(5000));
        Assert.AreEqual(0L, holder);
        Assert.AreEqual(1, w.Presents);
    }

    [TestMethod]
    public void PresentWaiterSeesCloseAfterWinningTheGate()
    {
        // Review-P3 (2): Der Halter gibt den Puffer erst frei, nachdem das Fenster geschlossen wurde; der Wartende bekommt ihn noch in
        // derselben TryEnter-Scheibe und darf danach nicht mehr ins Fenster.
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host), nonBlocking: false);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        FakeWindow w = host.Windows[0];
        w.Block = true;
        w.CloseOnRelease = true;
        var mem = new Mem(new byte[64]);
        byte[] frame = Frame(5, 1, 0, 4, 4, 4, 0);

        long holder = 1;
        var t1 = new Thread(() => holder = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, null));
        t1.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => w.Entered, 5000));

        long second = 1;
        var t2 = new Thread(() => second = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, new Flag()));
        t2.Start();
        Thread.Sleep(120);
        w.Block = false;
        Assert.IsTrue(t1.Join(5000));
        Assert.IsTrue(t2.Join(5000));
        Assert.AreEqual(0L, holder);
        Assert.AreEqual(-EPIPE, second);
        Assert.AreEqual(1, w.Presents, "nach dem Schließen kein Bild mehr ins Fenster");
    }

    [TestMethod]
    public void PointerCaptureNeedsFocus()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Assert.AreEqual(-EINVAL, Ioctl(d, ZehosDeviceProtocol.IocPointerCapture, CaptureOn), "ohne Fenster");
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocPointerCapture, CaptureOn));
        Assert.AreEqual(true, host.Windows[0].Capture);
        host.Windows[0].Focus = false;
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocPointerCapture, CaptureOn));
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocPointerCapture, new byte[4]), "Ausschalten geht immer");
    }

    [TestMethod]
    public void WindowQuotaPerProcessAndReleaseOnClose()
    {
        var host = new FakeHost();
        var hub = new ZehosDeviceHub(host);
        var open = new List<LinuxZehosDevice>();
        for (int i = 0; i < ZehosDeviceProtocol.MaxWindowsPerProcess; i++)
            open.Add(Open(hub, pid: 3));
        Assert.AreEqual(-EMFILE, hub.Open(3, true, out _));
        Assert.AreEqual(0L, hub.Open(4, true, out _), "anderer Prozess");
        Ioctl(open[0], ZehosDeviceProtocol.IocCreate, Create(4, 4, "t"));
        open[0].Close();
        open[0].Close();
        Assert.AreEqual(1, host.Windows[0].Disposed);
        Assert.AreEqual(3, hub.OpenCount(3));
        Assert.AreEqual(0L, hub.Open(3, true, out _));
        Assert.AreEqual(0L, open[0].ReadAs(new byte[16], null), "nach close kein Warten mehr");
    }

    [TestMethod]
    public void PresentNoWaitShowsFirstFrameThenWaitsForPollOut()
    {
        // SDL-K: NOWAIT wartet nie; das erste Bild erreicht das Fenster (macht es sichtbar), wird aber nicht übernommen.
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t"));
        FakeWindow w = host.Windows[0];
        w.Ready = false;
        var mem = new Mem(new byte[16]);
        byte[] frame = Frame(5, 1, 0, 2, 2, 2, 0);
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollOut), "vor dem ersten Bild kein POLLOUT");
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocPresentNoWait, frame, mem));
        Assert.AreEqual(1, w.ShowAttempts, "erstes Bild geht ins Fenster");
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocPresentNoWait, frame, mem));
        Assert.AreEqual(1, w.ShowAttempts, "danach ohne Umrechnen abgewiesen");
        Assert.AreEqual(0, w.Presents);
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollOut));

        long seq = d.EdgeSeq;
        w.Ready = true;
        w.Sink.PresentReady();
        Assert.IsTrue(d.EdgeSeq > seq, "Flanke für epoll");
        Assert.AreEqual(LinuxPipe.PollOut, d.PollEvents((short)(LinuxPipe.PollIn | LinuxPipe.PollOut)));
        Assert.IsTrue(d.WaitPoll(LinuxPipe.PollOut, 0, null));
        Assert.AreEqual(0L, Ioctl(d, ZehosDeviceProtocol.IocPresentNoWait, frame, mem));
        Assert.AreEqual(1, w.Presents);
    }

    [TestMethod]
    public void PresentIgnoresONonblockForCompatibility()
    {
        // libzehos öffnet immer mit O_NONBLOCK und erwartet ein wartendes PRESENT: nur NOWAIT liefert -EAGAIN.
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host), nonBlocking: true);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t"));
        FakeWindow w = host.Windows[0];
        w.Ready = false;
        long r = 1;
        var t = new Thread(() => r = d.Ioctl(ZehosDeviceProtocol.IocPresent, Frame(5, 1, 0, 2, 2, 2, 0), _ => new Mem(new byte[16]), null));
        w.Block = true;
        t.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => w.Entered, 5000), "PRESENT geht mit wait ins Fenster");
        w.Block = false;
        Assert.IsTrue(t.Join(5000));
        Assert.AreEqual(0L, r);
    }

    [TestMethod]
    public void PresentNoWaitRejectsWhileAnotherPresentRunsAndSignalsItsEnd()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host), nonBlocking: false);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t"));
        FakeWindow w = host.Windows[0];
        var mem = new Mem(new byte[16]);
        byte[] frame = Frame(5, 1, 0, 2, 2, 2, 0);
        w.Block = true;
        long holder = 1;
        var t = new Thread(() => holder = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, null));
        t.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => w.Entered, 5000));
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollOut), "kein POLLOUT, solange ein PRESENT läuft");
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocPresentNoWait, frame, mem));
        long seq = d.EdgeSeq;
        w.Block = false;
        Assert.IsTrue(t.Join(5000));
        Assert.AreEqual(0L, holder);
        Assert.IsTrue(d.EdgeSeq > seq, "Ende des PRESENT weckt den abgewiesenen NOWAIT");
        Assert.AreEqual(LinuxPipe.PollOut, d.PollEvents(LinuxPipe.PollOut));
    }

    [TestMethod]
    public void PresentReadyDuringRunningPresentKeepsEdgeForItsEnd()
    {
        // Review-P3 SDL-K: Meldet das Fenster Bereitschaft, während ein PRESENT den Puffer hält, gilt POLLOUT noch nicht;
        // das Ende des PRESENT muss die Flanke für den abgewiesenen NOWAIT trotzdem liefern.
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host), nonBlocking: false);
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t"));
        FakeWindow w = host.Windows[0];
        var mem = new Mem(new byte[16]);
        byte[] frame = Frame(5, 1, 0, 2, 2, 2, 0);
        w.Block = true;
        long holder = 1;
        var t = new Thread(() => holder = d.Ioctl(ZehosDeviceProtocol.IocPresent, frame, _ => mem, null));
        t.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => w.Entered, 5000));
        Assert.AreEqual(-EAGAIN, Ioctl(d, ZehosDeviceProtocol.IocPresentNoWait, frame, mem));
        w.Sink.PresentReady();
        Assert.AreEqual((short)0, d.PollEvents(LinuxPipe.PollOut), "PRESENT läuft noch");
        long seq = d.EdgeSeq;
        w.Block = false;
        Assert.IsTrue(t.Join(5000));
        Assert.AreEqual(0L, holder);
        Assert.IsTrue(d.EdgeSeq > seq, "Ende des PRESENT liefert die Flanke trotz PresentReady dazwischen");
        Assert.AreEqual(LinuxPipe.PollOut, d.PollEvents(LinuxPipe.PollOut));
    }

    [TestMethod]
    public void PresentNoWaitAfterUserCloseIsEpipeWithoutPollOut()
    {
        var host = new FakeHost();
        LinuxZehosDevice d = Open(new ZehosDeviceHub(host));
        Ioctl(d, ZehosDeviceProtocol.IocCreate, Create(2, 2, "t"));
        host.Windows[0].Sink.Closed();
        Assert.AreEqual(-EPIPE, Ioctl(d, ZehosDeviceProtocol.IocPresentNoWait, Frame(5, 1, 0, 2, 2, 2, 0), new Mem(new byte[16])));
        Assert.AreEqual((short)(LinuxPipe.PollIn | LinuxPipe.PollHup), d.PollEvents((short)(LinuxPipe.PollIn | LinuxPipe.PollOut)));
        Assert.IsTrue(LinuxZehosDevice.KnownRequest(ZehosDeviceProtocol.IocPresentNoWait));
    }
}
