using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests.Processes;

/// <summary>N5-A: AF_INET-TCP zu Nicht-Loopback-Adressen über einen Fake-Connector, Grenze je Lauf, capability=net und DNS unter 127.0.0.53.</summary>
[TestClass]
public sealed class LinuxInetRemoteTests
{
    private const ulong Page = 4096;
    private const long Read = 0, Write = 1, Close = 3, Poll = 7;
    private const int Inet = 2, Stream = 1, Dgram = 2, SockNonblock = 0x800, SolSocket = 1, SoError = 4;
    private const short PollIn = 1, PollOut = 4, PollErr = 8, PollHup = 0x10, PollRdHup = 0x2000;
    private const long EAGAIN = 11, EACCES = 13, EMFILE = 24, ENETUNREACH = 101, ECONNREFUSED = 111, EINPROGRESS = 115, EALREADY = 114,
        EISCONN = 106, ECONNRESET = 104, EINVAL = 22;

    private static readonly byte[] LoopbackBytes = [127, 0, 0, 1];
    private static readonly byte[] AnswerRecord = [0xc0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 93, 184, 216, 34];

    private static readonly uint Remote = (93u << 24) | (184u << 16) | (216u << 8) | 34u; // 93.184.216.34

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

    private sealed class Lines : ITextOutput
    {
        public void WriteLine(string text) { }
        public void Clear() { }
    }

    /// <summary>Verbindung, deren Zustand der Test setzt; Senden landet in <see cref="Sent"/>, <see cref="Incoming"/> wird gelesen.</summary>
    private sealed class FakeConnection : IAppNetworkConnection
    {
        private readonly object _gate = new();
        public int State = AppNetworkError.Again;
        public readonly Queue<byte> Incoming = new();
        public readonly List<byte> Sent = new();
        public bool Eof;
        public bool Closed;
        public int SendRoom = int.MaxValue;

        public void Set(int state) { lock (_gate) State = state; }

        public void Feed(string text, bool eof = false)
        {
            lock (_gate)
            {
                foreach (byte b in Encoding.ASCII.GetBytes(text)) Incoming.Enqueue(b);
                Eof |= eof;
            }
        }

        public int Status() { lock (_gate) return State; }

        public int Send(ReadOnlySpan<byte> data, out int written)
        {
            lock (_gate)
            {
                written = 0;
                if (State != AppNetworkError.Success) return State;
                int n = Math.Min(data.Length, SendRoom);
                if (n == 0 && data.Length != 0) return AppNetworkError.Again;
                for (int i = 0; i < n; i++) Sent.Add(data[i]);
                SendRoom -= n;
                written = n;
                return AppNetworkError.Success;
            }
        }

        public int Receive(Span<byte> data, out int read)
        {
            lock (_gate)
            {
                read = 0;
                while (read < data.Length && Incoming.Count > 0) data[read++] = Incoming.Dequeue();
                if (read > 0 || Eof) return AppNetworkError.Success;
                return State == AppNetworkError.Success ? AppNetworkError.Again : State;
            }
        }

        public void Close() { lock (_gate) Closed = true; }
    }

    private sealed class FakeConnector : IAppNetworkConnector
    {
        public readonly List<(string Host, int Port, FakeConnection Connection)> Opened = new();
        public int Initial = AppNetworkError.Again;

        public IAppNetworkConnection Open(string host, int port, bool tls)
        {
            Assert.IsFalse(tls, "native Läufe bekommen kein Kernel-TLS");
            var c = new FakeConnection { State = Initial };
            lock (Opened) Opened.Add((host, port, c));
            return c;
        }

        public FakeConnection Last { get { lock (Opened) return Opened[^1].Connection; } }
    }

    private readonly LinuxUserProcess _p;
    private readonly ulong _mem;
    private readonly FakeConnector _connector = new();

    private ulong Addr => _mem;
    private ulong Len => _mem + 0x300;
    private ulong Opt => _mem + 0x340;
    private ulong Name => _mem + 0x200;
    private ulong Buf => _mem + 0x1000;
    private ulong Buf2 => _mem + 0x3000;

    public LinuxInetRemoteTests()
    {
        var term = new TerminalDescriptor(new Lines());
        _p = new LinuxUserProcess(new Pages(), term, 1, 64 << 20, new Host(), new LinuxFileSystem(new MemoryFileStore(), term));
        _p.StartThread = _ => true;
        _mem = _p.MapAnonymous(16 * Page, 3);
        Assert.AreNotEqual(0UL, _mem);
    }

    private void Net(bool allowed, Func<string, uint>? resolve = null) =>
        _p.UnixNames.Net = new LinuxInetNet(_connector, allowed, new LinuxDnsService(resolve ?? (_ => throw new InvalidOperationException()), allowed));

    private long Call(long n, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0, ulong a5 = 0)
    {
        var a = new SyscallArgs { Number = n, A0 = a0, A1 = a1, A2 = a2, A3 = a3, A4 = a4, A5 = a5 };
        return LinuxSyscalls.Dispatch(ref a, _p);
    }

    private int Sock(int type) => (int)Call(LinuxSyscalls.Socket, Inet, (ulong)type, 0);

    private ulong PutIn(ulong at, uint ip, int port)
    {
        var b = new byte[16];
        BitConverter.TryWriteBytes(b.AsSpan(0, 2), (ushort)Inet);
        b[2] = (byte)(port >> 8);
        b[3] = (byte)port;
        b[4] = (byte)(ip >> 24);
        b[5] = (byte)(ip >> 16);
        b[6] = (byte)(ip >> 8);
        b[7] = (byte)ip;
        Assert.IsTrue(_p.TryWrite(at, b));
        return 16;
    }

    private long Connect(int fd, uint ip, int port) => Call(LinuxSyscalls.Connect, (ulong)fd, Addr, PutIn(Addr, ip, port));

    /// <summary>connect in einem eigenen Thread; der Test setzt währenddessen den Zustand der Fake-Verbindung.</summary>
    private long ConnectWhile(int fd, uint ip, int port, int state)
    {
        long r = long.MinValue;
        var t = new Thread(() => r = Connect(fd, ip, port));
        t.Start();
        FakeConnection c = WaitOpened();
        Thread.Sleep(30);
        Assert.IsTrue(t.IsAlive, "connect wartet auf den Aufbau");
        c.Set(state);
        Assert.IsTrue(t.Join(5000));
        return r;
    }

    private FakeConnection WaitOpened(int count = 1)
    {
        for (int i = 0; i < 500; i++)
        {
            lock (_connector.Opened)
            {
                if (_connector.Opened.Count >= count) return _connector.Opened[count - 1].Connection;
            }

            Thread.Sleep(10);
        }

        Assert.Fail("keine Verbindung beim Connector");
        return null!;
    }

    private short PollEvents(int fd, short events, int timeoutMs = 0)
    {
        var pfd = new byte[8];
        BitConverter.TryWriteBytes(pfd.AsSpan(0, 4), fd);
        BitConverter.TryWriteBytes(pfd.AsSpan(4, 2), events);
        Assert.IsTrue(_p.TryWrite(Buf + 0x700, pfd));
        _ = Call(Poll, Buf + 0x700, 1, (ulong)timeoutMs);
        var rb = new byte[2];
        Assert.IsTrue(_p.TryRead(Buf + 0x706, rb));
        return BitConverter.ToInt16(rb);
    }

    private long SoErrorOf(int fd, out int value)
    {
        Assert.IsTrue(_p.TryWrite(Len, BitConverter.GetBytes(4)));
        long r = Call(LinuxSyscalls.Getsockopt, (ulong)fd, SolSocket, SoError, Opt, Len);
        var b = new byte[4];
        Assert.IsTrue(_p.TryRead(Opt, b));
        value = BitConverter.ToInt32(b);
        return r;
    }

    private long WriteBytes(int fd, string s)
    {
        Assert.IsTrue(_p.TryWrite(Buf, Encoding.ASCII.GetBytes(s)));
        return Call(Write, (ulong)fd, Buf, (ulong)s.Length);
    }

    private string ReadBytes(int fd, out long r, int max = 64)
    {
        r = Call(Read, (ulong)fd, Buf2, (ulong)max);
        var b = new byte[Math.Max(0, (int)r)];
        Assert.IsTrue(_p.TryRead(Buf2, b));
        return Encoding.ASCII.GetString(b);
    }

    [TestMethod]
    public void BlockierendesConnectSendenEmpfangenUndGegenstelle()
    {
        Net(true);
        int s = Sock(Stream);
        Assert.AreEqual(0, ConnectWhile(s, Remote, 80, AppNetworkError.Success));
        Assert.AreEqual(("93.184.216.34", 80), (_connector.Opened[0].Host, _connector.Opened[0].Port));
        FakeConnection c = _connector.Last;

        Assert.AreEqual(4, WriteBytes(s, "GET "));
        Assert.AreEqual("GET ", Encoding.ASCII.GetString(c.Sent.ToArray()));
        Assert.AreEqual(PollOut, PollEvents(s, PollIn | PollOut), "verbunden ohne Daten: nur schreibbereit");

        c.Feed("HTTP/1.0 200");
        Assert.AreEqual(PollIn | PollOut, PollEvents(s, PollIn | PollOut));
        Assert.AreEqual("HTTP/1.0 200", ReadBytes(s, out long r));
        Assert.AreEqual(12, r);

        Assert.IsTrue(_p.TryWrite(Len, BitConverter.GetBytes(16)));
        Assert.AreEqual(0, Call(LinuxSyscalls.Getpeername, (ulong)s, Name, Len));
        var b = new byte[8];
        Assert.IsTrue(_p.TryRead(Name, b));
        Assert.AreEqual((0, 80), (b[2], b[3]));
        Assert.AreEqual((93, 184, 216, 34), (b[4], b[5], b[6], b[7]));

        Assert.AreEqual(-EISCONN, Connect(s, Remote, 80));
        Assert.AreEqual(-EINVAL, Call(LinuxSyscalls.Listen, (ulong)s, 1), "listen auf eine Verbindung nach außen");

        // Ende der Gegenseite: Rest lesen, dann 0, poll meldet POLLIN und POLLRDHUP.
        c.Feed("!", eof: true);
        Assert.AreEqual("!", ReadBytes(s, out _));
        Assert.AreEqual(PollIn | PollRdHup, PollEvents(s, PollIn | PollRdHup));
        Assert.AreEqual(string.Empty, ReadBytes(s, out r));
        Assert.AreEqual(0, r);

        Assert.AreEqual(1, _p.UnixNames.Net!.OpenCount);
        Assert.AreEqual(0, Call(Close, (ulong)s));
        Assert.IsTrue(c.Closed);
        Assert.AreEqual(0, _p.UnixNames.Net.OpenCount);
    }

    [TestMethod]
    public void BlockierendesConnectVerweigertDanachNeuerVersuch()
    {
        Net(true);
        int s = Sock(Stream);
        Assert.AreEqual(-ECONNREFUSED, ConnectWhile(s, Remote, 81, AppNetworkError.ConnectionRefused));
        Assert.IsTrue(_connector.Last.Closed, "gescheiterte Verbindung wird geschlossen");
        Assert.AreEqual(0, _p.UnixNames.Net!.OpenCount);

        // Danach ist das Socket wieder unverbunden und darf neu verbinden.
        _connector.Initial = AppNetworkError.Success;
        Assert.AreEqual(0, Connect(s, Remote, 80));
        Assert.AreEqual(2, _connector.Opened.Count);
    }

    [TestMethod]
    public void NichtblockierendEinprogressPollUndSoError()
    {
        Net(true);
        int s = Sock(Stream | SockNonblock);
        Assert.AreEqual(-EINPROGRESS, Connect(s, Remote, 80));
        FakeConnection c = _connector.Last;
        Assert.AreEqual(0, PollEvents(s, PollIn | PollOut), "im Aufbau nichts bereit");
        Assert.AreEqual(-EALREADY, Connect(s, Remote, 80));
        Assert.AreEqual(-EAGAIN, WriteBytes(s, "x"), "senden im Aufbau, nichtblockierend");
        Assert.AreEqual(-EAGAIN, Call(Read, (ulong)s, Buf2, 8));

        c.Set(AppNetworkError.Success);
        Assert.AreEqual(PollOut, PollEvents(s, PollOut, 2000));
        Assert.AreEqual(0, SoErrorOf(s, out int err));
        Assert.AreEqual(0, err);
        Assert.AreEqual(0, Connect(s, Remote, 80), "erstes connect nach dem Aufbau meldet 0");
        Assert.AreEqual(-EISCONN, Connect(s, Remote, 80));

        // Voller Sendepuffer: so viel wie passt, dann -EAGAIN.
        c.SendRoom = 3;
        Assert.AreEqual(3, WriteBytes(s, "abcdef"));
        Assert.AreEqual(-EAGAIN, WriteBytes(s, "def"));
    }

    [TestMethod]
    public void NichtblockierendVerweigertMeldetPollErrUndSoErrorEinmal()
    {
        Net(true);
        int s = Sock(Stream | SockNonblock);
        Assert.AreEqual(-EINPROGRESS, Connect(s, Remote, 80));
        _connector.Last.Set(AppNetworkError.ConnectionRefused);
        short ev = PollEvents(s, PollIn | PollOut);
        Assert.AreEqual(PollIn | PollOut | PollErr | PollHup, ev);
        Assert.AreEqual(0, SoErrorOf(s, out int err));
        Assert.AreEqual((int)ECONNREFUSED, err);
        Assert.AreEqual(0, SoErrorOf(s, out err));
        Assert.AreEqual(0, err, "SO_ERROR löscht den Fehler");
        Assert.AreEqual(0, PollEvents(s, PollIn | PollOut) & PollErr);
        Assert.AreEqual(-103, Connect(s, Remote, 80), "Fehler schon abgeholt: ECONNABORTED wie Linux");
        Assert.AreEqual(0, _p.UnixNames.Net!.OpenCount);
    }

    [TestMethod]
    public void RstWaehrendDerVerbindungEinmalEconnreset()
    {
        Net(true);
        _connector.Initial = AppNetworkError.Success;
        int s = Sock(Stream);
        Assert.AreEqual(0, Connect(s, Remote, 80));
        _connector.Last.Set(AppNetworkError.ConnectionReset);
        Assert.AreEqual(PollErr, PollEvents(s, 0) & PollErr);
        _ = ReadBytes(s, out long r);
        Assert.AreEqual(-ECONNRESET, r);
        _ = ReadBytes(s, out r);
        Assert.AreEqual(0, r, "danach EOF");
        Assert.AreEqual(-32, WriteBytes(s, "x"), "danach EPIPE");
    }

    [TestMethod]
    public void HoechstensVierundsechzigVerbindungenJeLauf()
    {
        Net(true);
        _connector.Initial = AppNetworkError.Success;
        var fds = new List<int>();
        for (int i = 0; i < LinuxInetNet.MaxRemote; i++)
        {
            int s = Sock(Stream);
            Assert.AreEqual(0, Connect(s, Remote, 80), "Verbindung " + (i + 1));
            fds.Add(s);
        }

        int extra = Sock(Stream);
        Assert.AreEqual(-EMFILE, Connect(extra, Remote, 80), "65. Verbindung");
        Assert.AreEqual(64, _connector.Opened.Count, "die 65. erreicht den Connector nicht");

        Assert.AreEqual(0, Call(Close, (ulong)fds[0]));
        Assert.AreEqual(0, Connect(extra, Remote, 80), "nach einem close wieder Platz");
    }

    [TestMethod]
    public void OhneCapabilityNetEaccesLoopbackBleibtErlaubt()
    {
        Net(false);
        int s = Sock(Stream);
        Assert.AreEqual(-EACCES, Connect(s, Remote, 80));
        Assert.AreEqual(0, _connector.Opened.Count);

        // Loopback (V27) bleibt erlaubt.
        int l = Sock(Stream);
        Assert.AreEqual(0, Call(LinuxSyscalls.Bind, (ulong)l, Name, PutIn(Name, LinuxUnixSocket.Loopback, 0)));
        Assert.AreEqual(0, Call(LinuxSyscalls.Listen, (ulong)l, 4));
        Assert.IsTrue(_p.TryWrite(Len, BitConverter.GetBytes(16)));
        Assert.AreEqual(0, Call(LinuxSyscalls.Getsockname, (ulong)l, Name, Len));
        var b = new byte[4];
        Assert.IsTrue(_p.TryRead(Name, b));
        int port = (b[2] << 8) | b[3];
        Assert.AreEqual(0, Connect(s, LinuxUnixSocket.Loopback, port));
    }

    [TestMethod]
    public void OhneNetzkontextBleibtEsBeiEnetunreach()
    {
        int s = Sock(Stream);
        Assert.AreEqual(-ENETUNREACH, Connect(s, Remote, 80));
    }

    // ---- DNS ----

    private static byte[] Query(ushort id, string name, int type)
    {
        var q = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (string label in name.Split('.'))
        {
            q.Add((byte)label.Length);
            q.AddRange(Encoding.ASCII.GetBytes(label));
        }

        q.Add(0);
        q.AddRange(new byte[] { (byte)(type >> 8), (byte)type, 0, 1 });
        return q.ToArray();
    }

    /// <summary>Schickt die Anfrage an <paramref name="server"/>:53 (Standard 127.0.0.53) und wartet höchstens 5 s auf die Antwort.</summary>
    private byte[] Ask(int u, byte[] query, uint server = LinuxDnsService.Address)
    {
        Assert.IsTrue(_p.TryWrite(Buf, query));
        Assert.AreEqual(query.Length, Call(LinuxSyscalls.Sendto, (ulong)u, Buf, (ulong)query.Length, 0, Addr, PutIn(Addr, server, 53)));
        Assert.AreEqual(PollIn, PollEvents(u, PollIn, 5000), "Antwort des DNS-Dienstes");
        Assert.IsTrue(_p.TryWrite(Len, BitConverter.GetBytes(16)));
        long r = Call(LinuxSyscalls.Recvfrom, (ulong)u, Buf2, 512, 0, Name, Len);
        Assert.IsTrue(r >= 12, "Antwortlänge " + r);
        var from = new byte[8];
        Assert.IsTrue(_p.TryRead(Name, from));
        Assert.AreEqual((0, 53, (int)(server >> 24), (int)((server >> 16) & 0xff), (int)((server >> 8) & 0xff), (int)(server & 0xff)),
            (from[2], from[3], from[4], from[5], from[6], from[7]), "Absender ist die angefragte Adresse, Port 53");
        var reply = new byte[r];
        Assert.IsTrue(_p.TryRead(Buf2, reply));
        return reply;
    }

    [TestMethod]
    public void DnsBeantwortetAUndLeeresAaaa()
    {
        var asked = new List<string>();
        Net(true, name => { lock (asked) asked.Add(name); return Remote; });
        int u = Sock(Dgram);

        byte[] q = Query(0x1234, "example.org", 1);
        byte[] a = Ask(u, q);
        Assert.AreEqual((0x12, 0x34), (a[0], a[1]), "ID");
        Assert.AreEqual(0x81, a[2], "QR und RD");
        Assert.AreEqual(0x80, a[3], "RA, NOERROR");
        Assert.AreEqual((1, 1), (a[5], a[7]), "eine Frage, eine Antwort");
        CollectionAssert.AreEqual(q[12..], a[12..q.Length], "Frage übernommen");
        int at = q.Length;
        CollectionAssert.AreEqual(AnswerRecord, a[at..]);
        Assert.AreEqual("example.org", string.Join(",", asked));

        byte[] q6 = Query(0x4321, "example.org", 28);
        byte[] a6 = Ask(u, q6);
        Assert.AreEqual(0x80, a6[3], "AAAA: NOERROR");
        Assert.AreEqual((1, 0), (a6[5], a6[7]), "AAAA ohne Eintrag");
        Assert.AreEqual(q6.Length, a6.Length);
        Assert.AreEqual(1, asked.Count, "AAAA fragt den Kernel nicht");
    }

    [TestMethod]
    public void DnsAnLoopbackAdresseBekommtAntwortVonDieserAdresse()
    {
        // Ladybird (RequestServer) fragt 127.0.0.1:53 statt der Adresse aus /etc/resolv.conf (Gast 6. Dezember 2026: "Unable to resolve host").
        var asked = new List<string>();
        Net(true, name => { lock (asked) asked.Add(name); return Remote; });
        int u = Sock(Dgram);

        byte[] q = Query(0x2222, "example.org", 1);
        byte[] a = Ask(u, q, LinuxUnixSocket.Loopback);
        CollectionAssert.AreEqual(AnswerRecord, a[q.Length..]);
        Assert.AreEqual("example.org", string.Join(",", asked));
    }

    [TestMethod]
    public void EigenesProgrammAufPort53HatVorrang()
    {
        var asked = new List<string>();
        Net(true, name => { lock (asked) asked.Add(name); return Remote; });
        int server = Sock(Dgram);
        Assert.AreEqual(0, Call(LinuxSyscalls.Bind, (ulong)server, Name, PutIn(Name, LinuxUnixSocket.Loopback, 53)));
        int u = Sock(Dgram);

        byte[] q = Query(0x3333, "example.org", 1);
        Assert.IsTrue(_p.TryWrite(Buf, q));
        Assert.AreEqual(q.Length, Call(LinuxSyscalls.Sendto, (ulong)u, Buf, (ulong)q.Length, 0, Addr, PutIn(Addr, LinuxUnixSocket.Loopback, 53)));
        Assert.AreEqual(PollIn, PollEvents(server, PollIn, 5000), "Anfrage kommt beim Programm an");
        Assert.AreEqual(0, asked.Count, "der DNS-Dienst bekommt sie nicht");
    }

    [TestMethod]
    public void DnsAnWeitereLoopbackAdresseOhneProgrammGehtAnDenDienst()
    {
        var asked = new List<string>();
        Net(true, name => { lock (asked) asked.Add(name); return Remote; });
        Ask(Sock(Dgram), Query(0x4444, "example.org", 1), 0x7f000002);
        Assert.AreEqual("example.org", string.Join(",", asked));
    }

    [TestMethod]
    public void DnsOhneCapabilityRefusedUndFehlerServfail()
    {
        Net(false, _ => Remote);
        int u = Sock(Dgram);
        Assert.AreEqual(0x85, Ask(u, Query(1, "example.org", 1))[3], "REFUSED ohne net");

        Net(true, _ => throw new System.IO.IOException("DNS-Zeitlimit"));
        int v = Sock(Dgram);
        byte[] a = Ask(v, Query(2, "nirgends.invalid", 1));
        Assert.AreEqual(0x82, a[3], "SERVFAIL");
        Assert.AreEqual(0, a[7]);
    }

    [TestMethod]
    public void DnsLocalhostUndKaputteAnfrage()
    {
        Net(true, _ => throw new InvalidOperationException("darf nicht gefragt werden"));
        int u = Sock(Dgram);
        byte[] q = Query(3, "localhost", 1);
        byte[] a = Ask(u, q);
        Assert.AreEqual(0x80, a[3]);
        CollectionAssert.AreEqual(LoopbackBytes, a[^4..]);

        byte[] bad = Query(4, "x", 1);
        bad[12] = 0xc0; // Kompressionszeiger in der Frage
        Assert.AreEqual(0x81, Ask(u, bad)[3], "FORMERR");
    }

    private void Send(int u, byte[] query)
    {
        Assert.IsTrue(_p.TryWrite(Buf, query));
        Assert.AreEqual(query.Length, Call(LinuxSyscalls.Sendto, (ulong)u, Buf, (ulong)query.Length, 0, Addr, PutIn(Addr, LinuxDnsService.Address, 53)));
    }

    [TestMethod]
    public void DnsWiederholungenUndGeschlosseneSocketsStauenNicht()
    {
        // Gast N5-A smp4: Ein nicht auflösbarer Name hält den Worker 5 s auf; musls Wiederholungen und die Anfragen eines schon beendeten
        // Programms stauten sich dahinter, der nächste Lauf bekam EAI_AGAIN. Wiederholungen bekommen die laufende Antwort, Anfragen
        // geschlossener Sockets verfallen.
        var asked = new List<string>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Net(true, name =>
        {
            lock (asked) asked.Add(name);
            if (name == "langsam.test")
            {
                entered.Set();
                Assert.IsTrue(release.Wait(10000), "Freigabe");
            }

            return Remote;
        });
        int u = Sock(Dgram), v = Sock(Dgram), w = Sock(Dgram);
        byte[] slow = Query(7, "langsam.test", 1);
        Send(u, slow);
        Assert.IsTrue(entered.Wait(5000), "Worker beantwortet langsam.test");
        Send(u, slow);
        Send(u, slow);
        Send(v, Query(8, "weg.test", 1));
        Assert.AreEqual(0, Call(Close, (ulong)v));
        Send(w, Query(9, "da.test", 1));
        release.Set();

        Assert.AreEqual(PollIn, PollEvents(w, PollIn, 5000), "Antwort für da.test");
        Assert.AreEqual(PollIn, PollEvents(u, PollIn, 0), "Antwort für langsam.test kam vorher");
        Assert.IsTrue(Call(LinuxSyscalls.Recvfrom, (ulong)u, Buf2, 512, 0, 0, 0) >= 12);
        Assert.AreEqual(0, PollEvents(u, PollIn, 200), "nur eine Antwort, Wiederholungen nicht erneut beantwortet");
        lock (asked)
        {
            Assert.AreEqual("langsam.test,da.test", string.Join(",", asked), "Wiederholungen und das geschlossene Socket fragen den Kernel nicht");
        }
    }

    [TestMethod]
    public void LaufendeSchliesstOffeneVerbindungen()
    {
        // N5-A-Review P3(b): Ein Deskriptor, den niemand schließt, hält sonst seine Verbindung im gemeinsamen Netzworker.
        Net(true);
        _connector.Initial = AppNetworkError.Success;
        int a = Sock(Stream), b = Sock(Stream);
        Assert.AreEqual(0, Connect(a, Remote, 80));
        Assert.AreEqual(0, Connect(b, Remote, 81));
        Assert.AreEqual(0, Call(Close, (ulong)a));
        LinuxInetNet net = _p.UnixNames.Net!;
        Assert.AreEqual(1, net.OpenCount);

        Assert.AreEqual(1, net.CloseAll(), "nur die noch offene Verbindung");
        Assert.IsTrue(_connector.Opened[0].Connection.Closed);
        Assert.IsTrue(_connector.Opened[1].Connection.Closed, "offene Verbindung beim Connector geschlossen");
        Assert.AreEqual(0, net.OpenCount);
        Assert.AreEqual(0, net.CloseAll(), "zweiter Aufruf ohne Wirkung");

        Assert.AreEqual(0, Call(Close, (ulong)b), "spätes close bleibt gültig");
        Assert.AreEqual(0, net.OpenCount, "spätes close gibt den Platz nicht zweimal frei");
    }

    [TestMethod]
    public void DnsVolleWarteschlangeVerwirftGeschlosseneSockets()
    {
        // N5-A-Review P3(a): Anfragen eines geschlossenen Sockets zählten bis zu ihrem Dequeue gegen MaxPending; ein lebendes Socket fand keinen Platz.
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Net(true, name =>
        {
            if (name == "halt.test")
            {
                entered.Set();
                Assert.IsTrue(release.Wait(10000), "Freigabe");
            }

            return Remote;
        });
        int u = Sock(Dgram), v = Sock(Dgram), w = Sock(Dgram);
        Send(u, Query(1, "halt.test", 1));
        Assert.IsTrue(entered.Wait(5000), "Worker hängt an halt.test");
        for (int i = 0; i < LinuxDnsService.MaxPending; i++)
        {
            Send(v, Query((ushort)(100 + i), "n" + i + ".test", 1));
        }

        Assert.AreEqual(0, Call(Close, (ulong)v));
        Send(w, Query(2, "da.test", 1));
        release.Set();

        Assert.AreEqual(PollIn, PollEvents(w, PollIn, 5000), "Antwort für da.test trotz voller Warteschlange");
    }

    [TestMethod]
    public void DnsServiceAntwortetDirekt()
    {
        var dns = new LinuxDnsService(_ => Remote, true);
        Assert.IsNull(dns.Answer(new byte[5]), "ohne Kopf keine Antwort");
        byte[] notImp = Query(5, "example.org", 1);
        notImp[2] = 0x10; // Opcode 2 (STATUS)
        Assert.AreEqual(0x84, dns.Answer(notImp)![3]);
    }
}
