using System;
using System.Collections.Generic;
using System.Threading;
using ProjektZeh.Network;
using ProjektZeh.Scheduling;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// N5-A: Netz eines Linux-Laufs nach außen. Hängt an <see cref="LinuxUnixNames.Net"/>; ohne diesen Kontext bleibt AF_INET auf Loopback
/// (V27, connect auf andere Adressen -ENETUNREACH). TCP zu Nicht-Loopback-Adressen geht über den neutralen Connector aus N5-0 (ohne TLS),
/// DNS beantwortet <see cref="LinuxDnsService"/> unter 127.0.0.53:53 auf dem Loopback-UDP.
/// <para>
/// Die Grenze von <see cref="MaxRemote"/> gleichzeitigen entfernten Verbindungen gilt je Lauf und ist vom Wasm-Zähler getrennt: Der Lauf zählt
/// selbst (genau, beim close sofort frei). Das Kontingent des Connectors ist gleich groß: Er zählt schließende Verbindungen, die der Worker
/// erst in einer späteren Runde abbaut, nicht gegen die Grenze (#834) und hält insgesamt höchstens 2 × <see cref="MaxRemote"/> je Lauf.
/// </para>
/// </summary>
internal sealed class LinuxInetNet
{
    /// <summary>Gleichzeitig offene entfernte TCP-Verbindungen je Lauf (curl in Ladybird öffnet mehrere parallel).</summary>
    public const int MaxRemote = 64;

    /// <summary>Empfangspuffer je Verbindung im Connector; dazu kommt höchstens ein Block von <see cref="LinuxInetRemote.StageBytes"/>.</summary>
    public const int ReceiveBuffer = 64 * 1024;

    private readonly object _gate = new(); // Blattsperre: Zähler und Liste, nie über einen Connector-Aufruf gehalten
    private readonly List<LinuxInetRemote> _remotes = new();
    private int _open;

    public LinuxInetNet(IAppNetworkConnector connector, bool allowsRemote, LinuxDnsService? dns)
    {
        Connector = connector;
        AllowsRemote = allowsRemote;
        Dns = dns;
    }

    /// <summary>Kontingent für <see cref="CosmosAppNetworkConnector"/> eines Laufs (je Lauf ein eigenes Objekt, der Connector zählt je Objekt).</summary>
    public static AppNetworkQuota NewQuota() => new(MaxRemote, ReceiveBuffer);

    public IAppNetworkConnector Connector { get; }

    /// <summary>capability=net aus dem Paketmanifest: ohne sie liefert connect zu Nicht-Loopback -EACCES.</summary>
    public bool AllowsRemote { get; }

    /// <summary>DNS-Dienst unter 127.0.0.53:53 oder null (dann verfällt ein Datagramm dorthin wie an jeden Port ohne Empfänger).</summary>
    public LinuxDnsService? Dns { get; }

    /// <summary>Offene entfernte Verbindungen des Laufs (Tests).</summary>
    public int OpenCount
    {
        get
        {
            lock (_gate)
            {
                return _open;
            }
        }
    }

    public bool TryReserve()
    {
        lock (_gate)
        {
            if (_open >= MaxRemote)
            {
                return false;
            }

            _open++;
            return true;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _open--;
        }
    }

    /// <summary>Merkt eine aufgebaute Verbindung für <see cref="CloseAll"/> vor (Platz schon über <see cref="TryReserve"/> gezählt).</summary>
    public void Register(LinuxInetRemote remote)
    {
        lock (_gate)
        {
            _remotes.Add(remote);
        }
    }

    /// <summary>Gibt den Platz einer geschlossenen Verbindung frei und vergisst sie.</summary>
    public void Release(LinuxInetRemote remote)
    {
        lock (_gate)
        {
            _remotes.Remove(remote);
            _open--;
        }
    }

    /// <summary>
    /// N5-A-Review P3(b): Laufende. Schließt jede Verbindung, die noch offen ist, beim Connector, statt sich darauf zu verlassen, dass jede
    /// fd-Tabelle des Laufs ihre Sockets schließt (ein Deskriptor, den ein Prozess nie freigibt, hielte sonst einen Platz im gemeinsamen Netzworker
    /// bis zum Neustart). Gibt die Zahl der so geschlossenen Verbindungen zurück; 0 heißt, die fd-Tabellen haben schon alles geschlossen.
    /// </summary>
    public int CloseAll()
    {
        LinuxInetRemote[] open;
        lock (_gate)
        {
            open = _remotes.ToArray();
        }

        int closed = 0;
        foreach (LinuxInetRemote remote in open)
        {
            if (remote.Close())
            {
                closed++;
            }
        }

        return closed;
    }

    /// <summary>Fehler des Connectors (WASI-Nummern, <see cref="AppNetworkError"/>) als positives errno.</summary>
    public static int Errno(int appError) => appError switch
    {
        AppNetworkError.Access => 13, // EACCES
        AppNetworkError.Again => 11, // EAGAIN
        AppNetworkError.ConnectionRefused => 111, // ECONNREFUSED
        AppNetworkError.ConnectionReset => 104, // ECONNRESET
        AppNetworkError.HostUnreachable => 113, // EHOSTUNREACH
        AppNetworkError.NameNotFound => 113, // nur bei einem Namen statt einer Adresse; native Läufe übergeben immer Adressen
        AppNetworkError.Invalid => 22, // EINVAL
        AppNetworkError.TooManyFiles => 24, // EMFILE
        AppNetworkError.NotPermitted => 1, // EPERM
        AppNetworkError.Protocol => 71, // EPROTO
        AppNetworkError.TimedOut => 110, // ETIMEDOUT
        AppNetworkError.NotSupported => 95, // EOPNOTSUPP
        AppNetworkError.NoSystem => 38, // ENOSYS
        _ => 5, // EIO; Cosmos meldet einen gescheiterten Connect nur allgemein (CosmosAppNetworkConnector.MapError)
    };

    /// <summary>(a.b.c.d) aus einer Adresse in Rechnerreihenfolge, ohne Formatierer (im Kernel nur das Nötigste).</summary>
    public static string FormatAddress(uint ip)
    {
        var c = new char[15];
        int n = 0;
        for (int shift = 24; shift >= 0; shift -= 8)
        {
            uint part = (ip >> shift) & 0xff;
            if (part >= 100)
            {
                c[n++] = (char)('0' + part / 100);
            }

            if (part >= 10)
            {
                c[n++] = (char)('0' + part / 10 % 10);
            }

            c[n++] = (char)('0' + part % 10);
            if (shift > 0)
            {
                c[n++] = '.';
            }
        }

        return new string(c, 0, n);
    }
}

/// <summary>
/// N5-A: eine TCP-Verbindung zu einer Nicht-Loopback-Adresse, getragen von einem <see cref="LinuxUnixSocket"/> (Familie AF_INET, ohne
/// Link). Der Connector-Worker füllt und leert die Puffer der Verbindung alle 10 ms; hier gibt es kein Wecken, Wartende prüfen in Scheiben von
/// <see cref="WaitSliceMs"/>. Ein Block von höchstens <see cref="StageBytes"/> wird aus dem Connector vorgeholt, damit poll POLLIN melden kann,
/// ohne Daten zu verlieren.
/// <para>
/// Sperren: <c>_gate</c> ist eine Blattsperre bis auf die Sperre der Connector-Verbindung, die darunter genommen wird (Reihenfolge
/// <c>_gate</c> vor Connection.gate; der Worker ruft nie zurück). Gewartet wird nie unter <c>_gate</c>.
/// </para>
/// </summary>
internal sealed class LinuxInetRemote
{
    public const int StageBytes = 4096;
    public const int WaitSliceMs = 10;

    private const long EAGAIN = 11, EINTR = 4, EPIPE = 32, ENOTCONN = 107, ECONNABORTED = 103, EALREADY = 114, EISCONN = 106;

    private const int Connecting = 0, Connected = 1, Failed = 2;

    private readonly object _gate = new();
    private readonly object _sleep = new();
    private readonly LinuxInetNet _net;
    private readonly IAppNetworkConnection _connection;
    private readonly byte[] _stage = new byte[StageBytes];
    private int _stageOffset;
    private int _stageCount;
    private int _state = Connecting;
    private bool _eof;
    private long _error; // sk_err: einmal gemeldet (SO_ERROR, send, recv), danach EPIPE beziehungsweise EOF
    private bool _connectReported; // nach EINPROGRESS: das erste weitere connect meldet 0, danach -EISCONN
    private bool _readShut;
    private bool _writeShut;
    private bool _closed;
    private long _seq;

    private LinuxInetRemote(LinuxInetNet net, IAppNetworkConnection connection, uint addr, int port)
    {
        _net = net;
        _connection = connection;
        PeerAddr = addr;
        PeerPort = port;
    }

    public uint PeerAddr { get; }

    public int PeerPort { get; }

    /// <summary>
    /// Baut die Verbindung beim Connector auf (sofort, ohne zu warten). -EACCES ohne capability=net, -EMFILE über <see cref="LinuxInetNet.MaxRemote"/>,
    /// -EAGAIN am Kontingent des Connectors, -ENOBUFS wenn der Netzworker nicht startet.
    /// </summary>
    public static long Open(LinuxInetNet net, uint addr, int port, out LinuxInetRemote? remote)
    {
        remote = null;
        if (!net.AllowsRemote)
        {
            return -13; // EACCES (Entwurf Abschnitt 5: ohne capability=net kein Netz außer Loopback)
        }

        if (!net.TryReserve())
        {
            return -24; // EMFILE
        }

        IAppNetworkConnection connection;
        try
        {
            connection = net.Connector.Open(LinuxInetNet.FormatAddress(addr), port, tls: false);
        }
        catch (AppNetworkCapacityException)
        {
            net.Release();
            return -EAGAIN;
        }
        catch (Exception)
        {
            net.Release();
            return -105; // ENOBUFS: Netzworker nicht gestartet
        }

        remote = new LinuxInetRemote(net, connection, addr, port);
        net.Register(remote);
        return 0;
    }

    /// <summary>Verbindung steht noch im Aufbau (poll: nichts bereit, connect: -EALREADY).</summary>
    public bool IsConnecting
    {
        get
        {
            lock (_gate)
            {
                Refresh();
                return _state == Connecting;
            }
        }
    }

    /// <summary>Ereigniszähler für EPOLLET: steigt bei Aufbau, Fehler, neuen Daten und Ende.</summary>
    public long EdgeSeq
    {
        get
        {
            lock (_gate)
            {
                Refresh();
                return _seq;
            }
        }
    }

    // Unter _gate: übernimmt den Zustand des Connectors und holt einen Block vor, wenn der vorige gelesen ist.
    private void Refresh()
    {
        if (_closed)
        {
            return;
        }

        if (_state == Connecting)
        {
            int status = _connection.Status();
            if (status == AppNetworkError.Again)
            {
                return;
            }

            if (status == AppNetworkError.Success)
            {
                _state = Connected;
            }
            else
            {
                _state = Failed;
                _error = LinuxInetNet.Errno(status);
            }

            _seq++;
        }

        if (_state != Connected || _eof || _stageCount > 0)
        {
            return;
        }

        int rc = _connection.Receive(_stage, out int read);
        if (read > 0)
        {
            _stageOffset = 0;
            _stageCount = read;
            _seq++;
        }
        else if (rc == AppNetworkError.Success)
        {
            _eof = true; // Gegenseite hat geschlossen (FIN)
            _seq++;
        }
        else if (rc != AppNetworkError.Again)
        {
            _state = Failed;
            _error = LinuxInetNet.Errno(rc);
            _seq++;
        }
    }

    private void Sleep()
    {
        lock (_sleep)
        {
            Monitor.Wait(_sleep, WaitSliceMs);
        }
    }

    /// <summary>
    /// Blockierendes connect nach <see cref="Open"/>: wartet auf den Aufbau. 0 aufgebaut, -errno gescheitert (der Aufrufer löst das Socket),
    /// -EINTR beim Abbruch (die Verbindung baut weiter auf, ein weiteres connect meldet -EALREADY wie Linux).
    /// </summary>
    public long WaitConnected(ILinuxAbort? abort)
    {
        while (true)
        {
            lock (_gate)
            {
                Refresh();
                if (_state == Connected)
                {
                    _connectReported = true;
                    return 0;
                }

                if (_state == Failed)
                {
                    long e = _error;
                    _error = 0;
                    return -(e != 0 ? e : ECONNABORTED);
                }
            }

            if (LinuxInterrupt.Check(abort))
            {
                return -EINTR;
            }

            Sleep();
        }
    }

    /// <summary>
    /// Weiteres connect auf ein Socket mit Verbindung (Linux __inet_stream_connect): im Aufbau -EALREADY; aufgebaut nach EINPROGRESS einmal 0,
    /// danach -EISCONN; gescheitert der Fehler (ohne anstehenden -ECONNABORTED), <paramref name="detach"/> sagt dem Aufrufer, das Socket zu lösen.
    /// </summary>
    public long Reconnect(out bool detach)
    {
        detach = false;
        lock (_gate)
        {
            Refresh();
            switch (_state)
            {
                case Connecting:
                    return -EALREADY;
                case Connected:
                    if (_connectReported)
                    {
                        return -EISCONN;
                    }

                    _connectReported = true;
                    return 0;
                default:
                    detach = true;
                    long e = _error;
                    _error = 0;
                    return -(e != 0 ? e : ECONNABORTED);
            }
        }
    }

    /// <summary>
    /// Senden wie tcp_sendmsg: im Aufbau blockierend warten (O_NONBLOCK -EAGAIN), dann alles (blockierend) oder so viel wie in den Puffer des
    /// Connectors passt. Nach einem Fehler einmal dieser, danach -EPIPE; nach shutdown(SHUT_WR) -EPIPE.
    /// </summary>
    public long Send(ReadOnlySpan<byte> data, bool nonBlocking, ILinuxAbort? abort)
    {
        int done = 0;
        while (true)
        {
            lock (_gate)
            {
                Refresh();
                if (_state == Failed || _writeShut)
                {
                    if (done > 0)
                    {
                        return done;
                    }

                    long e = _error;
                    _error = 0;
                    return -(e != 0 ? e : EPIPE);
                }

                if (_state == Connected)
                {
                    if (data.Length == 0)
                    {
                        return 0;
                    }

                    int rc = _connection.Send(data.Slice(done), out int written);
                    if (rc != AppNetworkError.Success && rc != AppNetworkError.Again)
                    {
                        _state = Failed;
                        _error = LinuxInetNet.Errno(rc);
                        _seq++;
                        continue;
                    }

                    done += written;
                    if (done == data.Length)
                    {
                        return done;
                    }
                }
            }

            if (nonBlocking)
            {
                return done > 0 ? done : -EAGAIN;
            }

            if (LinuxInterrupt.Check(abort))
            {
                return done > 0 ? done : -EINTR;
            }

            Sleep();
        }
    }

    /// <summary>
    /// Empfangen wie tcp_recvmsg: was sofort da ist (mit <paramref name="waitAll"/> bis <paramref name="dst"/> voll ist), 0 am Ende, ein
    /// anstehender Fehler einmal, -EAGAIN mit <paramref name="nonBlocking"/>, -EINTR beim Abbruch. Im Aufbau wird gewartet wie auf Daten.
    /// </summary>
    public long Receive(Span<byte> dst, bool peek, bool waitAll, bool nonBlocking, ILinuxAbort? abort)
    {
        if (dst.IsEmpty)
        {
            return 0;
        }

        int got = 0;
        while (true)
        {
            lock (_gate)
            {
                Refresh();
                while (_stageCount > 0 && got < dst.Length)
                {
                    int n = Math.Min(_stageCount, dst.Length - got);
                    _stage.AsSpan(_stageOffset, n).CopyTo(dst.Slice(got));
                    got += n;
                    if (peek)
                    {
                        return got; // MSG_PEEK sieht nur den vorgeholten Block
                    }

                    _stageOffset += n;
                    _stageCount -= n;
                    Refresh(); // nächsten Block holen, falls schon da
                }

                if (got == dst.Length || (got > 0 && !waitAll))
                {
                    return got;
                }

                if (_error != 0 && _stageCount == 0)
                {
                    if (got > 0)
                    {
                        return got;
                    }

                    long e = _error;
                    _error = 0;
                    return -e;
                }

                if (_eof || _readShut || _state == Failed)
                {
                    return got;
                }
            }

            if (nonBlocking)
            {
                return got > 0 ? got : -EAGAIN;
            }

            if (LinuxInterrupt.Check(abort))
            {
                return got > 0 ? got : -EINTR;
            }

            Sleep();
        }
    }

    /// <summary>
    /// Bereitschaft wie tcp_poll: im Aufbau nichts; aufgebaut POLLOUT (der Füllstand des Connectors ist nicht abfragbar, ein volles
    /// nichtblockierendes send liefert dann -EAGAIN) und POLLIN mit Daten oder am Ende; gescheitert POLLIN|POLLOUT|POLLRDHUP|POLLHUP, dazu
    /// POLLERR, solange der Fehler ansteht.
    /// </summary>
    public short PollEvents(short events)
    {
        lock (_gate)
        {
            Refresh();
            short r = _error != 0 ? LinuxPipe.PollErr : (short)0;
            if (_state == Connecting)
            {
                return r;
            }

            bool failed = _state == Failed;
            bool rcvShut = _eof || _readShut || failed;
            if (_stageCount > 0 || rcvShut)
            {
                r |= (short)(events & LinuxPipe.PollIn);
            }

            if (rcvShut)
            {
                r |= (short)(events & LinuxUnixSocket.PollRdHup);
            }

            if (failed || (rcvShut && _writeShut))
            {
                r |= LinuxPipe.PollHup;
            }

            r |= (short)(events & LinuxPipe.PollOut);
            return r;
        }
    }

    public bool WaitPoll(short events, long timeoutMs, ILinuxAbort? abort)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (PollEvents(events) == 0)
        {
            long left = timeoutMs < 0 ? WaitSliceMs : timeoutMs - LinuxPipe.ElapsedMs(start);
            if (LinuxInterrupt.Check(abort) || left <= 0)
            {
                return false;
            }

            lock (_sleep)
            {
                Monitor.Wait(_sleep, (int)Math.Min(WaitSliceMs, left));
            }
        }

        return true;
    }

    /// <summary>getsockopt SO_ERROR: der anstehende Fehler (positiv), danach 0.</summary>
    public int TakeError()
    {
        lock (_gate)
        {
            Refresh();
            int e = (int)_error;
            _error = 0;
            return e;
        }
    }

    /// <summary>FIONREAD: Bytes des vorgeholten Blocks (was der Connector darüber hinaus puffert, zählt nicht).</summary>
    public long ReadableBytes()
    {
        lock (_gate)
        {
            Refresh();
            return _stageCount;
        }
    }

    /// <summary>
    /// shutdown: SHUT_RD liest danach nur noch das Vorgeholte und dann EOF; SHUT_WR sperrt das Senden (-EPIPE). Abweichung: Der Connector kennt
    /// kein halbes Schließen, die Gegenseite bekommt kein FIN, bis das Socket geschlossen wird (LINUX_ABI.md). Im Aufbau oder gescheitert -ENOTCONN.
    /// </summary>
    public long Shutdown(int how)
    {
        lock (_gate)
        {
            Refresh();
            if (_state != Connected)
            {
                return -ENOTCONN;
            }

            if (how != 1)
            {
                _readShut = true;
            }

            if (how != 0)
            {
                _writeShut = true;
            }

            _seq++;
            return 0;
        }
    }

    /// <summary>
    /// Letztes close, Lösen nach einem gescheiterten connect oder <see cref="LinuxInetNet.CloseAll"/>: Verbindung beim Connector schließen, Platz im
    /// Lauf freigeben. Nur der erste Aufruf wirkt (true).
    /// </summary>
    public bool Close()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            _closed = true;
        }

        _connection.Close();
        _net.Release(this);
        return true;
    }
}

/// <summary>
/// N5-A: DNS-Dienst eines Laufs unter 127.0.0.53:53 (Loopback-UDP, V27). Beantwortet A über die Kernel-Auflösung (<c>resolve</c>, im Kernel
/// CosmosNetworkService.Resolve) und AAAA leer (NOERROR ohne Eintrag, IPv6 gibt es nicht); andere Typen ebenfalls leer. Ohne capability=net
/// REFUSED, ohne Auflösung SERVFAIL (musl: EAI_AGAIN). Die Auflösung blockiert und läuft deshalb nicht im sendto des Programms, sondern in
/// einem gemeinsamen Worker aller Läufe; die Antwort kommt als Datagramm beim fragenden Socket an (verfällt, wenn es geschlossen ist).
/// </summary>
internal sealed class LinuxDnsService
{
    /// <summary>127.0.0.53 in Rechnerreihenfolge (wie systemd-resolved).</summary>
    public const uint Address = 0x7f000035;

    public const int Port = 53;

    /// <summary>Höchstens so viele Anfragen warten über alle Läufe; weitere verfallen wie verlorene UDP-Pakete (musl wiederholt).</summary>
    public const int MaxPending = 64;

    private const int TypeA = 1, ClassIn = 1, Ttl = 60;
    private const int RcodeFormErr = 1, RcodeServFail = 2, RcodeNotImp = 4, RcodeRefused = 5;

    private static readonly object Gate = new();
    private static readonly Queue<Request> Pending = new();
    private static Thread? worker;

    // Die Anfrage, die der Worker gerade beantwortet (unter Gate). Ein Name, den der Kernel nicht auflösen kann, hält ihn bis zum Zeitlimit
    // der Kernel-Auflösung auf (Cosmos 5f4a517 unterscheidet NXDOMAIN nicht vom Ausbleiben, 5 s); musl wiederholt dieselbe Anfrage in der
    // Zeit. Ohne Abgleich stauten sich die Wiederholungen und auch Anfragen schon beendeter Programme vor allen späteren (Gast N5-A, smp4:
    // der nächste Lauf bekam EAI_AGAIN).
    private static Request? current;

    private readonly Func<string, uint> _resolve;
    private readonly bool _allowed;

    /// <param name="resolve">Name zu IPv4 (Rechnerreihenfolge); eine Ausnahme bedeutet SERVFAIL.</param>
    /// <param name="allowed">capability=net; ohne sie REFUSED, ohne dass der Name den Kernel verlässt.</param>
    public LinuxDnsService(Func<string, uint> resolve, bool allowed)
    {
        _resolve = resolve;
        _allowed = allowed;
    }

    /// <summary>Nimmt eine Anfrage von <paramref name="from"/> an (an <paramref name="serverAddress"/>, 127.0.0.53 oder eine andere Loopback-Adresse, Port 53) (aus sendto, ohne Socketsperre); false, wenn sie verfällt.</summary>
    public bool Submit(byte[] query, LinuxUnixSocket from, uint serverAddress = Address)
    {
        lock (Gate)
        {
            // N5-A-Review P3(a): Anfragen geschlossener Sockets belegen sonst bis zu ihrem Dequeue Plätze, die eine lebende Anfrage braucht.
            if (Pending.Count >= MaxPending)
            {
                DropClosedLocked();
            }

            if (Pending.Count >= MaxPending)
            {
                return false;
            }

            if (worker == null)
            {
                var started = ThreadStarter.TryStart(Work, background: true);
                if (!started.IsOK())
                {
                    return false;
                }

                worker = started.Value;
            }

            // Eine Wiederholung (gleiches Socket, gleiche Bytes) einer wartenden oder laufenden Anfrage bekommt deren Antwort.
            if (IsRepeat(current, query, from))
            {
                return true;
            }

            foreach (Request waiting in Pending)
            {
                if (IsRepeat(waiting, query, from))
                {
                    return true;
                }
            }

            Pending.Enqueue(new Request(this, query, from, serverAddress));
            Monitor.Pulse(Gate);
            return true;
        }
    }

    private static void Work()
    {
        while (true)
        {
            Request next;
            lock (Gate)
            {
                current = null;
                do
                {
                    while (Pending.Count == 0)
                    {
                        Monitor.Wait(Gate);
                    }

                    next = Pending.Dequeue();
                }
                while (next.From.IsClosedForDns); // das fragende Programm hat das Socket geschlossen: niemand liest die Antwort

                current = next;
            }

            byte[]? reply;
            try
            {
                reply = next.Service.Answer(next.Query);
            }
            catch (Exception)
            {
                reply = null;
            }

            if (reply != null)
            {
                next.From.DeliverDnsReply(reply, next.ServerAddress);
            }
        }
    }

    // Unter Gate; nur bei voller Warteschlange, die Reihenfolge der übrigen Anfragen bleibt.
    private static void DropClosedLocked()
    {
        int count = Pending.Count;
        for (int i = 0; i < count; i++)
        {
            Request request = Pending.Dequeue();
            if (!request.From.IsClosedForDns)
            {
                Pending.Enqueue(request);
            }
        }
    }

    private static bool IsRepeat(Request? request, byte[] query, LinuxUnixSocket from) =>
        request != null && ReferenceEquals(request.From, from) && request.Query.AsSpan().SequenceEqual(query);

    /// <summary>Antwort auf <paramref name="query"/> oder null, wenn die Anfrage nicht einmal einen Kopf hat (verfällt still).</summary>
    public byte[]? Answer(byte[] query)
    {
        if (query.Length < 12 || (query[2] & 0x80) != 0)
        {
            return null; // zu kurz oder selbst eine Antwort
        }

        int opcode = (query[2] >> 3) & 0xf;
        if (opcode != 0)
        {
            return Reply(query, 0, RcodeNotImp, null, 0);
        }

        int qd = (query[4] << 8) | query[5];
        if (qd != 1 || !ReadQuestion(query, out string name, out int end, out int type, out int cls))
        {
            return Reply(query, 0, RcodeFormErr, null, 0);
        }

        if (!_allowed)
        {
            return Reply(query, end, RcodeRefused, null, 0);
        }

        if (cls != ClassIn || type != TypeA)
        {
            return Reply(query, end, 0, null, 0); // AAAA und andere: NOERROR ohne Eintrag
        }

        uint ip;
        if (string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            ip = LinuxUnixSocket.Loopback; // ohne /etc/hosts im Paketbaum fragt musl auch dafür den Server
        }
        else
        {
            try
            {
                ip = _resolve(name);
            }
            catch (Exception)
            {
                return Reply(query, end, RcodeServFail, null, 0);
            }
        }

        return Reply(query, end, 0, name, ip);
    }

    /// <summary>Liest die eine Frage ab Byte 12: Namen ohne Kompression (nur ASCII, höchstens 253 Zeichen), Typ und Klasse.</summary>
    private static bool ReadQuestion(byte[] q, out string name, out int end, out int type, out int cls)
    {
        name = string.Empty;
        end = 0;
        type = 0;
        cls = 0;
        var chars = new char[256];
        int length = 0;
        int i = 12;
        while (true)
        {
            if (i >= q.Length)
            {
                return false;
            }

            int label = q[i++];
            if (label == 0)
            {
                break;
            }

            if (label > 63 || i + label > q.Length || length + label + 1 > 253 + 1)
            {
                return false; // auch Kompressionszeiger (0xC0): in einer Frage nicht erlaubt
            }

            if (length > 0)
            {
                chars[length++] = '.';
            }

            for (int k = 0; k < label; k++)
            {
                byte b = q[i + k];
                if (b < 0x21 || b > 0x7e)
                {
                    return false;
                }

                chars[length++] = (char)b;
            }

            i += label;
        }

        if (length == 0 || i + 4 > q.Length)
        {
            return false;
        }

        type = (q[i] << 8) | q[i + 1];
        cls = (q[i + 2] << 8) | q[i + 3];
        end = i + 4;
        name = new string(chars, 0, length);
        return true;
    }

    /// <summary>
    /// Antwort mit Kopf der Anfrage (ID, RD), QR und RA gesetzt; die Frage bis <paramref name="questionEnd"/> wird übernommen (0: ohne Frage).
    /// Mit <paramref name="name"/> ein A-Eintrag mit Zeiger auf den Namen der Frage.
    /// </summary>
    private static byte[] Reply(byte[] query, int questionEnd, int rcode, string? name, uint ip)
    {
        int question = questionEnd > 0 ? questionEnd - 12 : 0;
        byte[] r = new byte[12 + question + (name != null ? 16 : 0)];
        r[0] = query[0];
        r[1] = query[1];
        r[2] = (byte)(0x80 | (query[2] & 0x79)); // QR, Opcode und RD aus der Anfrage, AA/TC aus
        r[3] = (byte)(0x80 | rcode); // RA
        r[5] = (byte)(question > 0 ? 1 : 0);
        r[7] = (byte)(name != null ? 1 : 0);
        Array.Copy(query, 12, r, 12, question);
        if (name != null)
        {
            int a = 12 + question;
            r[a] = 0xc0;
            r[a + 1] = 12; // Zeiger auf den Namen der Frage
            r[a + 3] = TypeA;
            r[a + 5] = ClassIn;
            r[a + 9] = Ttl;
            r[a + 11] = 4;
            r[a + 12] = (byte)(ip >> 24);
            r[a + 13] = (byte)(ip >> 16);
            r[a + 14] = (byte)(ip >> 8);
            r[a + 15] = (byte)ip;
        }

        return r;
    }

    private sealed class Request
    {
        public Request(LinuxDnsService service, byte[] query, LinuxUnixSocket from, uint serverAddress)
        {
            ServerAddress = serverAddress;
            Service = service;
            Query = query;
            From = from;
        }

        public LinuxDnsService Service { get; }

        public byte[] Query { get; }

        public LinuxUnixSocket From { get; }

        /// <summary>Adresse, an die die Anfrage ging; die Antwort kommt von ihr (ein verbundenes UDP-Socket nimmt nur Antworten des Partners an).</summary>
        public uint ServerAddress { get; }
    }
}
