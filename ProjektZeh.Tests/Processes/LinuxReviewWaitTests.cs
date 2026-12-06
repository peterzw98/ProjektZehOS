using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests.Processes;

/// <summary>
/// Lars-Review #862, Punkte 5 bis 9: Terminalausgabe aus mehreren Threads, begrenztes Drain, Startfrist ohne Fenster, poll auf
/// einen einzelnen Socket bis zur Frist, Signale beenden das Warten auf eventfd, timerfd und inotify.
/// </summary>
[TestClass]
public sealed class LinuxReviewWaitTests
{
    private const ulong Page = 4096;
    private const long Poll = 7, EINTR = 4;
    private const short PollIn = 1;

    private sealed class Pages : IUserPages
    {
        private readonly Dictionary<ulong, byte[]> _frames = new();
        private ulong _next = 0x100000;
        public ulong AllocateFrame() { _frames[_next] = new byte[Page]; _next += Page; return _next - Page; }
        public void FreeFrame(ulong frame) => _frames.Remove(frame);
        public Span<byte> Frame(ulong frame) => _frames[frame];
        public bool Map(ulong page, ulong frame, MapAccess access) => true;
        public bool Unmap(ulong page) => true;
        public void DestroyTable() { }
    }

    private sealed class Host : ILinuxHost
    {
        public long RealtimeNanos => 0;
        public long MonotonicNanos => 0;
        public bool TryFillRandom(Span<byte> dst) { dst.Fill(7); return true; }
        public void SleepNanos(long ns) { }
    }

    /// <summary>Zeilen ohne eigene Sperre: Gleichzeitige Aufrufe ohne Sperre im Deskriptor fielen hier als Ausnahme oder Verlust auf.</summary>
    private sealed class Lines : ITextOutput
    {
        public readonly List<string> All = new();
        private int _inside;

        public void WriteLine(string text)
        {
            if (Interlocked.Exchange(ref _inside, 1) != 0)
            {
                throw new InvalidOperationException("WriteLine gleichzeitig aus zwei Threads");
            }

            All.Add(text);
            Thread.SpinWait(20);
            Volatile.Write(ref _inside, 0);
        }

        public void Clear() => All.Clear();
    }

    /// <summary>Aufrufer mit anstehendem Signal (Handler, nicht blockiert), ohne Abbruch.</summary>
    private sealed class Signalled : ILinuxAbort, ILinuxSignalWake
    {
        public bool IsAborted => false;
        public bool SignalWaiting => true;
    }

    // P5: Zwei Threads schreiben ganze Zeilen und lange Zeilen ohne Zeilenende auf dasselbe fd 1; keine Zeile darf gemischt sein,
    // keine verloren gehen, und das Auffüllen bis MaxLine darf nicht über das Feld hinaus schreiben.
    [TestMethod]
    public void TerminalWriteFromTwoThreadsKeepsLinesWhole()
    {
        var lines = new Lines();
        var term = new TerminalDescriptor(lines);
        const int PerThread = 2000;
        byte[] a = Encoding.ASCII.GetBytes(new string('a', 61) + "\n");
        byte[] b = Encoding.ASCII.GetBytes(new string('b', 61) + "\n");
        byte[] longA = Encoding.ASCII.GetBytes(new string('A', TerminalDescriptor.MaxLine - 1));
        using var start = new Barrier(2);
        Exception? failure = null;
        void Writer(byte[] line, byte[] filler)
        {
            try
            {
                Assert.IsTrue(start.SignalAndWait(TimeSpan.FromSeconds(10)), "anderer Thread ausgefallen");
                for (int i = 0; i < PerThread; i++)
                {
                    Assert.AreEqual(line.Length, term.Write(line));
                }

                // Zweiter Abschnitt erst, wenn beide fertig sind: Angefangene Zeilen zweier Threads mischen sich auch unter Linux.
                Assert.IsTrue(start.SignalAndWait(TimeSpan.FromSeconds(10)), "anderer Thread ausgefallen");

                // Volle Zeile ohne Zeilenende aus beiden Threads: Ohne Sperre konnten beide bei MaxLine - 1 stehen und der zweite auf MaxLine schreiben.
                for (int i = 0; i < 200; i++)
                {
                    term.Write(filler);
                    term.Write(filler.AsSpan(0, 1));
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }

        Thread t1 = Start(() => Writer(a, longA));
        Thread t2 = Start(() => Writer(b, longA));
        Assert.IsTrue(t1.Join(TimeSpan.FromSeconds(30)) && t2.Join(TimeSpan.FromSeconds(30)), "Schreiber enden nicht");
        term.Flush();
        Assert.IsNull(failure, failure?.ToString());
        int whole = 0;
        foreach (string line in lines.All)
        {
            if (line.Length == 61 && (line == new string('a', 61) || line == new string('b', 61)))
            {
                whole++;
                continue;
            }

            Assert.IsTrue(line.Length <= TerminalDescriptor.MaxLine && line.Trim('A').Length == 0, "gemischte Zeile: " + line[..Math.Min(80, line.Length)]);
        }

        Assert.AreEqual(2 * PerThread, whole);
    }

    // Nachtrag P3 zu P5: Ein Writer, der in der vollen Sitzung wartet, darf _gate nicht halten. Sonst hingen poll/read anderer Threads
    // (PublishPrompt) und Flush ohne Abbruchprüfung an der Sperre, bis die Ereignisschleife Platz schafft.
    [TestMethod]
    public void FullSessionDoesNotBlockOtherThreadsOnTheGate()
    {
        var session = new LinuxTerminalSession(_ => Thread.Sleep(1));
        for (int i = 0; i < LinuxTerminalSession.MaxQueuedLines; i++)
        {
            session.WriteLine("v" + i);
        }

        var terminal = new TerminalDescriptor(session);
        bool written = false;
        Thread writer = Start(() =>
        {
            terminal.Write("erste\nzweite\n"u8);
            written = true;
        });
        try
        {
            // Der Writer steckt in WriteLine (Warteschlange voll, niemand leert sie).
            Thread.Sleep(100);
            Assert.IsFalse(written, "Writer müsste bei voller Warteschlange warten");

            // Anderer Thread: angefangene Zeile ohne Zeilenende, dann poll mit kurzer Frist. Vorher hing beides an _gate.
            Thread other = Start(() =>
            {
                terminal.Write("> "u8);
                terminal.WaitInputAs(10, null);
            });
            Assert.IsTrue(other.Join(TimeSpan.FromSeconds(10)), "anderer Thread hängt an der Sperre des Deskriptors");
        }
        finally
        {
            // Leeren, bis der Writer fertig ist; danach Reihenfolge prüfen.
            var shown = new List<string>();
            var stopwatch = Stopwatch.StartNew();
            while (!written && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                session.Drain(new ListOutput(shown));
                Thread.Sleep(1);
            }

            Assert.IsTrue(writer.Join(TimeSpan.FromSeconds(10)), "Writer kehrt nach dem Leeren nicht zurück");
            terminal.Flush();
            session.Drain(new ListOutput(shown));
            int first = shown.IndexOf("erste");
            Assert.IsTrue(first >= 0 && shown.IndexOf("zweite") == first + 1, "Reihenfolge: " + string.Join("|", shown.GetRange(Math.Max(0, shown.Count - 4), Math.Min(4, shown.Count))));
            Assert.AreEqual("v" + (LinuxTerminalSession.MaxQueuedLines - 1), shown[first - 1], "Zeilen nach den alten");
            session.Detach();
        }
    }

    // Nachtrag P3: Ein write mit vielen Zeilenenden geht stückweise (MaxPending), kommt aber ganz, in Reihenfolge und ohne Verlust an.
    [TestMethod]
    public void ManyLinesInOneWriteArriveInOrder()
    {
        var shown = new List<string>();
        var terminal = new TerminalDescriptor(new ListOutput(shown));
        var mirrored = new List<byte>();
        terminal.Mirror = data => mirrored.AddRange(data.ToArray());
        var text = new StringBuilder();
        int count = TerminalDescriptor.MaxPending * 5 + 3;
        for (int i = 0; i < count; i++)
        {
            text.Append('z').Append(i).Append('\n');
        }

        byte[] bytes = Encoding.ASCII.GetBytes(text.ToString() + "rest");
        Assert.AreEqual((long)bytes.Length, terminal.Write(bytes));
        Assert.AreEqual(count, shown.Count);
        for (int i = 0; i < count; i++)
        {
            Assert.AreEqual("z" + i, shown[i]);
        }

        CollectionAssert.AreEqual(bytes, mirrored.ToArray(), "Spiegel sieht alle Bytes in Reihenfolge");
        terminal.Flush();
        Assert.AreEqual("rest", shown[^1]);
        Assert.AreEqual(count + 1, shown.Count);
    }

    // Review p3-gate P3 b: Ein write, das wegen MaxPending stückweise geht, bleibt atomar; ein anderer Writer kommt erst danach.
    [TestMethod]
    public void SplitWriteStaysAtomic()
    {
        using var output = new GatedOutput();
        var terminal = new TerminalDescriptor(output);
        var text = new StringBuilder();
        for (int i = 0; i < TerminalDescriptor.MaxPending; i++)
        {
            text.Append('o').Append(i).Append('\n');
        }

        text.Append("A1 A2\n");
        Thread first = Start(() => terminal.Write(Encoding.ASCII.GetBytes(text.ToString())));
        // Das erste write hat MaxPending Zeilen gesammelt und steckt in der Ausgabe der ersten.
        Assert.IsTrue(output.Entered.Wait(TimeSpan.FromSeconds(10)), "erste Zeile kommt nicht an");
        Thread second = Start(() => terminal.Write("B\n"u8));
        Thread.Sleep(50);
        output.Open.Set();
        Assert.IsTrue(first.Join(TimeSpan.FromSeconds(10)) && second.Join(TimeSpan.FromSeconds(10)), "Writer hängen");
        Assert.AreEqual(TerminalDescriptor.MaxPending + 2, output.Lines.Count);
        Assert.AreEqual("A1 A2", output.Lines[TerminalDescriptor.MaxPending], "write geteilt: " + string.Join("|", output.Lines.GetRange(TerminalDescriptor.MaxPending - 2, 4)));
        Assert.AreEqual("B", output.Lines[^1]);
    }

    // Review p3-gate P3 c: Wer bei vollem _pending kein Byte unterbringt, meldet dem Spiegel keinen leeren Ausschnitt.
    [TestMethod]
    public void MirrorNeverGetsEmptySlice()
    {
        using var output = new GatedOutput();
        var terminal = new TerminalDescriptor(output);
        var slices = new List<int>();
        terminal.Mirror = data =>
        {
            lock (slices)
            {
                slices.Add(data.Length);
            }
        };

        // Eine Zeile wird ausgegeben (hängt), MaxPending weitere füllen _pending.
        var writers = new List<Thread>();
        for (int i = 0; i <= TerminalDescriptor.MaxPending; i++)
        {
            writers.Add(Start(() => terminal.Write("k\n"u8)));
        }

        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            lock (slices)
            {
                if (slices.Count == writers.Count)
                {
                    break;
                }
            }

            Thread.Sleep(1);
        }

        Thread last = Start(() => terminal.Write("x\n"u8));
        Thread.Sleep(50);
        output.Open.Set();
        writers.Add(last);
        foreach (Thread writer in writers)
        {
            Assert.IsTrue(writer.Join(TimeSpan.FromSeconds(10)), "Writer hängt");
        }

        CollectionAssert.DoesNotContain(slices, 0, "leerer Ausschnitt an den Spiegel");
        Assert.AreEqual(writers.Count, slices.Count);
        Assert.AreEqual("x", output.Lines[^1]);
    }

    // Review p3-gate P3 a: Wartet ein poll, während ein anderer Thread noch Zeilen ausgibt, zeigt der Ausgebende die angefangene
    // Zeile danach als Aufforderung; sonst wartete read ohne "> " bis zur nächsten Ausgabe.
    [TestMethod]
    public void PromptAppearsAfterOtherThreadsLinesAreDelivered()
    {
        var session = new LinuxTerminalSession(_ => Thread.Sleep(1));
        for (int i = 0; i < LinuxTerminalSession.MaxQueuedLines; i++)
        {
            session.WriteLine("v" + i);
        }

        var terminal = new TerminalDescriptor(session);
        bool written = false;
        Thread writer = Start(() =>
        {
            terminal.Write("erste\n"u8);
            written = true;
        });
        var shown = new List<string>();
        try
        {
            Thread.Sleep(100);
            Assert.IsFalse(written, "Writer müsste bei voller Warteschlange warten");
            Thread other = Start(() =>
            {
                terminal.Write("> "u8);
                terminal.WaitInputAs(10, null);
            });
            Assert.IsTrue(other.Join(TimeSpan.FromSeconds(10)), "poll hängt");
            Assert.AreEqual(string.Empty, session.Prompt, "Aufforderung vor der Zeile eines anderen Threads");
        }
        finally
        {
            var stopwatch = Stopwatch.StartNew();
            while (!written && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
            {
                session.Drain(new ListOutput(shown));
                Thread.Sleep(1);
            }

            Assert.IsTrue(writer.Join(TimeSpan.FromSeconds(10)), "Writer kehrt nach dem Leeren nicht zurück");
        }

        session.Drain(new ListOutput(shown));
        Assert.AreEqual("erste", shown[^1]);
        StringAssert.StartsWith(session.Prompt, ">", "Aufforderung nach der Ausgabe nicht gezeigt");
        session.Detach();
    }

    private sealed class GatedOutput : ITextOutput, IDisposable
    {
        public readonly List<string> Lines = new();
        public readonly ManualResetEventSlim Entered = new();
        public readonly ManualResetEventSlim Open = new();

        public void WriteLine(string text)
        {
            Entered.Set();
            Assert.IsTrue(Open.Wait(TimeSpan.FromSeconds(20)), "Ausgabe nie freigegeben");
            lock (Lines)
            {
                Lines.Add(text);
            }
        }

        public void Clear()
        {
        }

        public void Dispose()
        {
            Entered.Dispose();
            Open.Dispose();
        }
    }

    private sealed class ListOutput : ITextOutput
    {
        private readonly List<string> _lines;

        public ListOutput(List<string> lines) => _lines = lines;

        public void WriteLine(string text)
        {
            lock (_lines)
            {
                _lines.Add(text);
            }
        }

        public void Clear()
        {
        }
    }

    // P6: Ein Programm schreibt dauernd nach; Drain muss nach höchstens einer vollen Warteschlange zurückkehren.
    [TestMethod]
    public void DrainReturnsWhileProgramKeepsWriting()
    {
        var session = new LinuxTerminalSession(_ => Thread.Sleep(1));
        using var stop = new CancellationTokenSource();
        // Vorab eine volle Warteschlange, damit Drain sicher etwas findet; danach füllt der Schreiber dauernd nach.
        for (int i = 0; i < LinuxTerminalSession.MaxQueuedLines; i++)
        {
            session.WriteLine("y");
        }

        Thread writer = Start(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                session.WriteLine("y");
            }
        });
        try
        {
            var shown = new CountingOutput(() =>
            {
                // Zeichnen ist langsamer als Schreiben: Jede gezeigte Zeile lässt das Programm die Warteschlange wieder füllen.
                Thread.SpinWait(2000);
            });
            bool result = false;
            Thread drained = Start(() => result = session.Drain(shown));
            Assert.IsTrue(drained.Join(TimeSpan.FromSeconds(20)), "Drain kehrt nicht zurück");
            Assert.IsTrue(result);
            Assert.IsTrue(shown.Count <= LinuxTerminalSession.MaxQueuedLines, "mehr als eine Warteschlange in einem Durchgang: " + shown.Count);
            Assert.IsTrue(shown.Count > 0);
        }
        finally
        {
            stop.Cancel();
            session.Detach();
            writer.Join(TimeSpan.FromSeconds(5));
        }
    }

    // P6: Der Rest folgt im nächsten Durchgang; der Abschlussstatus erscheint erst nach der letzten Zeile.
    [TestMethod]
    public void DrainContinuesWithRestAndStatusLast()
    {
        var session = new LinuxTerminalSession(_ => { });
        int total = LinuxTerminalSession.MaxQueuedLines;
        for (int i = 0; i < total; i++)
        {
            session.WriteLine("z" + i);
        }

        session.Finish("fertig");
        var first = new CountingOutput(null);
        Assert.IsTrue(session.Drain(first));
        Assert.AreEqual(total, first.Count, "erster Durchgang: volle Warteschlange");
        Assert.IsFalse(session.IsDone, "Status noch nicht gezeigt");
        var second = new CountingOutput(null);
        Assert.IsTrue(session.Drain(second));
        Assert.AreEqual(1, second.Count);
        Assert.AreEqual("fertig", second.Last);
        Assert.IsTrue(session.IsDone);
    }

    /// <summary>Eigener Hintergrundthread statt Threadpool: Im vollen Testlauf kann der Pool so ausgelastet sein, dass eine Frist ohne Fehler abläuft.</summary>
    private static Thread Start(Action body)
    {
        var thread = new Thread(() => body()) { IsBackground = true };
        thread.Start();
        return thread;
    }

    private sealed class CountingOutput(Action? each) : ITextOutput
    {
        public int Count;
        public string? Last;

        public void WriteLine(string text)
        {
            Count++;
            Last = text;
            each?.Invoke();
        }

        public void Clear() { }
    }

    // P7: Startfrist eines Menülaufs.
    [TestMethod]
    public void StartDeadlineExpiresWithoutWindow()
    {
        int slept = 0;
        Assert.IsTrue(LinuxStartDeadline.Expired(() => false, () => false, 1000, 50, ms => slept += ms));
        Assert.AreEqual(1000, slept, "wartet bis zur Frist, nicht länger");
    }

    [TestMethod]
    public void StartDeadlineEndsEarlyWhenWindowAppearsOrRunEnds()
    {
        int slept = 0;
        Assert.IsFalse(LinuxStartDeadline.Expired(() => false, () => slept >= 200, 1000, 50, ms => slept += ms));
        Assert.AreEqual(200, slept);
        slept = 0;
        Assert.IsFalse(LinuxStartDeadline.Expired(() => slept >= 100, () => false, 1000, 50, ms => slept += ms));
        Assert.AreEqual(100, slept);
    }

    private sealed class FakeWindow : IZehosWindow
    {
        public long Present(uint[] pixels, int width, int height, bool wait, ILinuxAbort? abort) => 0;
        public bool CanPresent => true;
        public bool SetPointerCapture(bool on) => true;
        public bool HasFocus => true;
        public bool SetFullscreen(bool on) => true;
        public void Dispose() { }
    }

    private sealed class FakeHost : IZehosWindowHost
    {
        public IZehosWindow? Open(string title, int width, int height, IZehosWindowSink sink) => new FakeWindow();
    }

    // P7: Erst ein erfolgreiches CREATE zählt als Fenster; open allein nicht.
    [TestMethod]
    public void HubReportsWindowOnlyAfterCreate()
    {
        var hub = new ZehosDeviceHub(new FakeHost());
        Assert.AreEqual(0L, hub.Open(3, true, out LinuxZehosDevice? device));
        Assert.IsFalse(hub.WindowCreated);
        var create = new byte[ZehosDeviceProtocol.CreateSize];
        BinaryPrimitives.WriteUInt32LittleEndian(create, 64);
        BinaryPrimitives.WriteUInt32LittleEndian(create.AsSpan(4), 48);
        Encoding.UTF8.GetBytes("t").CopyTo(create, 8);
        Assert.AreEqual(0L, device!.Ioctl(ZehosDeviceProtocol.IocCreate, create, _ => null, null));
        Assert.IsTrue(hub.WindowCreated);
    }

    // P8: poll auf einen einzelnen unverbundenen Socket wartet die Frist ab, nicht nur eine Scheibe von 50 ms.
    [TestMethod]
    public void PollOnSingleUnconnectedSocketWaitsWholeTimeout()
    {
        var term = new TerminalDescriptor(new Lines());
        var p = new LinuxUserProcess(new Pages(), term, 1, 64 << 20, new Host(), new LinuxFileSystem(new MemoryFileStore(), term));
        ulong mem = p.MapAnonymous(4 * Page, 3);
        long fd = Call(p, LinuxSyscalls.Socket, 1, 1); // AF_UNIX, SOCK_STREAM, unverbunden
        Assert.IsTrue(fd >= 0, "socket: " + fd);
        var entry = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(entry, (int)fd);
        BinaryPrimitives.WriteInt16LittleEndian(entry.AsSpan(4), PollIn);
        Assert.IsTrue(p.TryWrite(mem, entry));
        var watch = Stopwatch.StartNew();
        Assert.AreEqual(0, Call(p, Poll, mem, 1, 400));
        Assert.IsTrue(watch.ElapsedMilliseconds >= 380, "poll kehrte nach " + watch.ElapsedMilliseconds + " ms zurück, Frist 400 ms");
    }

    private static long Call(LinuxUserProcess p, long n, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0)
    {
        var a = new SyscallArgs { Number = n, A0 = a0, A1 = a1, A2 = a2 };
        return LinuxSyscalls.Dispatch(ref a, p);
    }

    // P9: ein anstehendes Signal beendet blockierendes read und poll auf eventfd, timerfd und inotify sofort.
    [TestMethod]
    public void PendingSignalInterruptsEventFdTimerFdAndInotify()
    {
        // Ohne Signalprüfung blockierten die Aufrufe für immer: im Hintergrund mit Frist, damit der Test scheitert statt hängt.
        Exception? failure = null;
        Thread check = Start(() =>
        {
            try
            {
                CheckSignalInterrupts();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        Assert.IsTrue(check.Join(TimeSpan.FromSeconds(10)), "Warten endet nicht beim Signal");
        Assert.IsNull(failure, failure?.ToString());
    }

    private static void CheckSignalInterrupts()
    {
        var caller = new Signalled();
        var buffer = new byte[64];

        var empty = new LinuxEventFd(0, semaphore: false, nonBlocking: false);
        Assert.AreEqual(-EINTR, empty.ReadAs(buffer.AsSpan(0, 8), caller), "eventfd read");
        Assert.IsFalse(empty.WaitPoll(PollIn, -1, caller), "eventfd poll");

        var full = new LinuxEventFd(0, semaphore: false, nonBlocking: false);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, ulong.MaxValue - 1);
        Assert.AreEqual(8, full.WriteAs(buffer.AsSpan(0, 8), null));
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, 1);
        Assert.AreEqual(-EINTR, full.WriteAs(buffer.AsSpan(0, 8), caller), "eventfd write bei vollem Zähler");

        var timer = new LinuxTimerFd(() => 0, nonBlocking: false);
        Assert.AreEqual(-EINTR, timer.ReadAs(buffer.AsSpan(0, 8), caller), "timerfd read");
        Assert.IsFalse(timer.WaitPoll(PollIn, -1, caller), "timerfd poll");

        var inotify = new LinuxInotify(nonBlocking: false);
        Assert.AreEqual(-EINTR, inotify.ReadAs(buffer, caller), "inotify read");
        Assert.IsFalse(inotify.WaitPoll(PollIn, -1, caller), "inotify poll");

        // Review P2: auch poll auf dem Fenstergerät (/dev/zehos) endet beim Signal.
        Assert.AreEqual(0L, new ZehosDeviceHub(new FakeHost()).Open(3, false, out LinuxZehosDevice? device));
        Assert.IsFalse(device!.WaitPoll(PollIn, -1, caller), "zehos-Gerät poll");
    }
}
