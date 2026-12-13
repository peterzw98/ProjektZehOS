using System;
using System.Collections.Generic;
using System.Threading;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// Optional neben <see cref="ILinuxFiles"/> (V16): Verweise auf offene Dateien, die in einer Unix-Socket-Nachricht unterwegs sind
/// (SCM_RIGHTS). Linux zählt sie in <c>struct file.f_count</c> mit; ohne das schlösse ein close des Senders die Datei, bevor der Empfänger
/// sie bekommt. Beide Methoden setzen voraus, dass der Aufrufer <see cref="ILinuxFiles.FileGate"/> hält.
/// </summary>
internal interface ILinuxInFlight
{
    object FileGate { get; }

    /// <summary>Ein Verweis mehr auf <paramref name="d"/> (die Nachricht hält die Datei offen).</summary>
    void HoldInFlight(ILinuxDescriptor d);

    /// <summary>
    /// N5-J F3: Dateien, die Nachrichten dieses Laufs gerade halten (wie Linux' user-&gt;unix_inflight; ein Lauf gehört einem Benutzer).
    /// Der Aufrufer hält <see cref="FileGate"/>.
    /// </summary>
    int InFlightCount { get; }

    /// <summary>
    /// Ein Verweis weniger; war es der letzte im Lauf, wird die Datei geschlossen (wie close der letzten Nummer). Ein so geschlossenes
    /// Unix-Socket legt seine eigenen unterwegs gehaltenen Dateien in <paramref name="work"/> ab, statt sie hier freizugeben (N5-J F1).
    /// </summary>
    void ReleaseInFlight(ILinuxDescriptor d, LinuxSocketRelease work);
}

/// <summary>
/// N5-J F1: Arbeitsliste für das Freigeben über SCM_RIGHTS-Ketten. Ein Socket kann in seiner Warteschlange ein Socket tragen, das wieder
/// eines trägt; ein Programm baut so mit vier offenen Nummern eine Kette beliebiger Länge (je Runde socketpair, altes Paar hineinschicken,
/// altes Paar schließen). Rekursiv freigegeben (Close → Release → ReleaseInFlight → Close) brauchte das letzte close je Glied mehrere
/// Kernel-Stapelrahmen und lief bei langen Ketten über. Close und Release legen deshalb nur ab, was als Nächstes frei wird; Run arbeitet die
/// Liste in einer Schleife ab, die Stapeltiefe bleibt fest. Die Liste lebt auf dem Heap des Aufrufers (Systemaufruf, kein Interruptkontext).
/// </summary>
internal sealed class LinuxSocketRelease
{
    private List<LinuxSocketFds>? _fds;
    private List<LinuxUnixSocket>? _sockets;

    /// <summary>Unterwegs gehaltene Dateien einer verworfenen Nachricht, später freizugeben.</summary>
    public void Add(LinuxSocketFds fds) => (_fds ??= new List<LinuxSocketFds>()).Add(fds);

    /// <summary>Ein Socket ohne Verweis mehr (etwa eine nicht angenommene Verbindung), später zu schließen.</summary>
    public void Add(LinuxUnixSocket socket) => (_sockets ??= new List<LinuxUnixSocket>()).Add(socket);

    /// <summary>
    /// Arbeitet die Liste ab, bis nichts mehr frei wird. Der Aufrufer hält keine Sperre außer höchstens einer Dateisperre (FileGate vor Gate).
    /// Haltedauer (Review F1 P3): Kommt der Aufruf aus close (ReleaseIfUnused unter dem FileGate des Aufrufers), hält dieser sein FileGate für
    /// die ganze Kette (Zehntausende Glieder: Sekundenbruchteile bis Sekunden, LinuxOpenFiles sucht linear) und nimmt darin das FileGate der
    /// Lauf-Eigentümer der Nachrichten (<see cref="LinuxSocketFds.ReleaseInto"/>). Das war vor F1 rekursiv genauso (gleiche Sperren, gleiche
    /// Reihenfolge, auch die mögliche Kreuzung zweier Läufe), jetzt nur ohne Stapelüberlauf; F3 begrenzt die Länge je Lauf auf 1024 Dateien
    /// unterwegs.
    /// </summary>
    public void Run()
    {
        while (true)
        {
            if (_sockets is { Count: > 0 } sockets)
            {
                LinuxUnixSocket s = sockets[sockets.Count - 1];
                sockets.RemoveAt(sockets.Count - 1);
                s.Close(this);
                continue;
            }

            if (_fds is { Count: > 0 } fds)
            {
                LinuxSocketFds f = fds[fds.Count - 1];
                fds.RemoveAt(fds.Count - 1);
                f.ReleaseInto(0, this);
                continue;
            }

            return;
        }
    }
}

/// <summary>Dateien einer Nachricht samt dem Lauf, dessen Zähler sie hält; das Freigeben braucht dessen Dateisperre.</summary>
internal sealed class LinuxSocketFds
{
    public LinuxSocketFds(ILinuxDescriptor[] files, ILinuxInFlight owner)
    {
        Files = files;
        Owner = owner;
    }

    public ILinuxDescriptor[] Files { get; }

    public ILinuxInFlight Owner { get; }

    /// <summary>Gibt die unterwegs gehaltenen Verweise ab <paramref name="from"/> frei (verworfen oder nicht zugestellt). Nimmt die Dateisperre.</summary>
    public void Release(int from = 0)
    {
        var work = new LinuxSocketRelease();
        ReleaseInto(from, work);
        work.Run();
    }

    /// <summary>Wie <see cref="Release"/>, legt aber ab, was dadurch selbst frei wird (N5-J F1: keine Rekursion über Socket-Ketten).</summary>
    internal void ReleaseInto(int from, LinuxSocketRelease work)
    {
        lock (Owner.FileGate)
        {
            for (int i = from; i < Files.Length; i++)
            {
                Owner.ReleaseInFlight(Files[i], work);
            }
        }
    }
}

/// <summary>
/// Ende eines Unix-Sockets (V16, AF_UNIX SOCK_STREAM und SOCK_SEQPACKET): Ladybird verbindet Browser und WebContent über ein
/// socketpair und reicht Dateien (Bildpuffer, weitere Sockets) mit SCM_RIGHTS weiter. Jede Richtung ist ein eigener Kanal mit
/// Nachrichten bis <see cref="Capacity"/> Bytes; eine Nachricht trägt Bytes und höchstens eine Liste Dateien.
/// <para>
/// Stream: Lesen fasst Nachrichten zusammen und hält nach der ersten Nachricht mit Dateien an (wie unix_stream_read_generic in Linux 6.12:
/// ein Lesen liefert höchstens eine Dateiliste, zusammen mit den Bytes ihrer Nachricht). Seqpacket: ein Lesen ist genau eine Nachricht; was nicht in den Puffer passt, ist verloren (MSG_TRUNC).
/// </para>
/// <para>
/// Nebenläufigkeit: <see cref="Link.Gate"/> ist eine Blattsperre, die beide Enden eines Paars teilen. Darin werden nur Kanäle bewegt;
/// Benutzerspeicher und Dateitabelle bearbeitet der Verteiler davor oder danach. Reihenfolge: FileGate vor Gate (close unter der
/// Dateisperre schließt ein Ende); Senden und Empfangen halten die Dateisperre nicht, während sie warten. Gewartet wird in Scheiben von
/// <see cref="LinuxPipe.SliceMs"/> wie bei der Pipe, damit ein Abbruch jeden Wartenden erreicht. Der Abbruch ist der des aufrufenden
/// Prozesses, nicht des erzeugenden: Über SCM_RIGHTS und vfork benutzen auch andere Prozesse das Ende, und der Erzeuger darf vorher enden.
/// </para>
/// </summary>
internal sealed partial class LinuxUnixSocket : ILinuxPollable, ILinuxInput, ILinuxStatusFlags, ILinuxEdgeSource, ILinuxPollNotify
{
    public const int SockStream = 1, SockDgram = 2, SockSeqpacket = 5;

    /// <summary>Bytes je Richtung, wie Linux' Vorgabe für SO_SNDBUF (net.core.wmem_default).</summary>
    public const int Capacity = 212992;

    /// <summary>Linux net.unix.max_dgram_qlen: so viele Datagramme warten höchstens beim Empfänger, auch leere (sonst unbegrenzter Kernelspeicher).</summary>
    public const int MaxDgramQueue = 10;

    /// <summary>
    /// Leere Nachrichten (0 Byte) zählen seit <see cref="MessageOverhead"/> mit diesem Aufschlag gegen <see cref="Capacity"/> (P2-2); Linux belastet jede mit der Größe ihres sk_buff (rund 768 Byte,
    /// also etwa 277 je 212992). Ohne Grenze wüchse die Warteschlange unbegrenzt (1 Mio. = 54 MiB Heap). Gilt für SEQPACKET und UDP.
    /// </summary>
    public const int MaxEmptyQueue = 256;

    /// <summary>
    /// Verwaltungsaufschlag je Nachricht gegen <see cref="Capacity"/> (P2-2). Linux belastet den Sendepuffer mit der truesize des sk_buff
    /// (Nutzbytes plus Kopf und Struktur, mindestens rund 768 Byte, SKB_TRUESIZE); wir rechnen 512 Byte: etwa so viel wie der Kopf eines
    /// kleinen sk_buff ohne Daten und mehr als unser Record samt Array (rund 100 Byte). Damit nehmen 1-Byte-Nachrichten nur noch
    /// 415 statt 212992 an (513 Byte je Nachricht; Heap höchstens rund 40 KiB je Richtung statt 19 MiB). Gilt für Stream, Seqpacket und Datagramme.
    /// </summary>
    public const int MessageOverhead = 512;

    private bool DgramQueueFull(Channel ch) => IsDgram && ch.Records.Count >= MaxDgramQueue;

    /// <summary>SCM_MAX_FD: höchstens so viele Dateien je Nachricht.</summary>
    public const int MaxFds = 253;

    public const short PollRdHup = 0x2000;

    private const long EAGAIN = 11, EINTR = 4, EPIPE = 32, EMSGSIZE = 90, ENOTCONN = 107, ECONNRESET = 104;

    private readonly object _idle = new();
    private Link? _link;
    private bool _sideA;
    private int _closed;

    // sk_err wie bei Linux: ECONNRESET, wenn die Gegenseite mit ungelesenen Daten geschlossen hat. Einmal gemeldet (send, recv ohne Daten,
    // SO_ERROR), danach EPIPE beziehungsweise EOF. Nur unter Link.Gate.
    private long _pendingError;

    // Review #862 Befund 20: Puffergrenze des Laufs, der das Socket anlegte; Connect gibt sie an den Link (beide Richtungen buchen dort).
    private readonly LinuxBufferBudget? _budget;

    public LinuxUnixSocket(int type, bool nonBlocking, int creatorPid = 0, LinuxBufferBudget? budget = null)
    {
        if (type != SockStream && type != SockSeqpacket && type != SockDgram)
        {
            throw new ArgumentOutOfRangeException(nameof(type));
        }

        Type = type;
        NonBlocking = nonBlocking;
        CreatorPid = creatorPid;
        _budget = budget;
    }

    /// <summary>SOCK_STREAM, SOCK_SEQPACKET oder SOCK_DGRAM.</summary>
    public int Type { get; }

    /// <summary>O_NONBLOCK; gehört wie bei Linux zur offenen Datei, dup und SCM_RIGHTS teilen es.</summary>
    public bool NonBlocking { get; set; }

    /// <summary>Flags für F_GETFL: O_RDWR, dazu O_NONBLOCK.</summary>
    public int StatusFlags => 2 | (NonBlocking ? LinuxPipeEnd.ONonblock : 0);

    /// <summary>PID des Erzeugers (SO_PEERCRED der Gegenseite bei socketpair, wie Linux).</summary>
    public int CreatorPid { get; }

    /// <summary>Gegenseite, solange verbunden (auch nach deren close bleibt sie eingetragen; die Kanäle melden das Ende).</summary>
    public LinuxUnixSocket? Peer { get; private set; }

    public bool IsConnected => Volatile.Read(ref _link) != null;

    /// <summary>getsockopt SO_ERROR: liefert den anstehenden Fehler (positiv) und löscht ihn wie Linux.</summary>
    public int TakeError()
    {
        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            return Remote is { } remote ? remote.TakeError() : TakeConnectError(); // V27: verweigertes nichtblockierendes connect (AF_INET)
        }

        lock (l.Gate)
        {
            int err = (int)_pendingError;
            _pendingError = 0;
            return err;
        }
    }

    private bool IsStream => Type == SockStream;

    // V23: SOCK_DGRAM (nur socketpair, verbunden) ist wie Seqpacket nachrichtenorientiert, kennt aber kein EOF beim close der Gegenseite
    // (Empfang wartet weiter) und meldet beim Senden dorthin ECONNREFUSED statt EPIPE, ohne ECONNRESET (Linux unix_release_sock/unix_dgram_sendmsg).
    private bool IsDgram => Type == SockDgram;

    /// <summary>Hat die Gegenseite geschlossen (nicht nur shutdown)? Nur für Datagramm-Sockets von Belang.</summary>
    private bool PeerClosed => Peer is { } p && Volatile.Read(ref p._closed) != 0;

    /// <summary>Nachrichtenorientiert (Seqpacket, Dgram): ein Lesen ist genau eine Nachricht.</summary>
    public bool IsMessage => Type != SockStream;

    /// <summary>Beim letzten close vor dem Schließen der Kanäle; ohne Umsetzung entfällt der Aufruf.</summary>
    partial void OnLastClose(LinuxSocketRelease work);

    /// <summary>poll eines lauschenden Sockets: setzt <paramref name="listening"/> und die Ereignisse; ohne Umsetzung entfällt der Aufruf.</summary>
    partial void ListenEvents(short events, ref short result, ref bool listening);

    /// <summary>socketpair: zwei verbundene Enden desselben Typs.</summary>
    public static (LinuxUnixSocket A, LinuxUnixSocket B) CreatePair(int type, bool nonBlocking, int creatorPid = 0, LinuxBufferBudget? budget = null)
    {
        var a = new LinuxUnixSocket(type, nonBlocking, creatorPid, budget);
        var b = new LinuxUnixSocket(type, nonBlocking, creatorPid, budget);
        Connect(a, b);
        return (a, b);
    }

    /// <summary>
    /// Verbindet zwei noch unverbundene Enden gleichen Typs (socketpair, connect/accept). Vorher sieht niemand die Kanäle
    /// (unverbunden: ENOTCONN), deshalb reicht das Veröffentlichen mit <see cref="Volatile.Write{T}(ref T, T)"/>.
    /// </summary>
    public static void Connect(LinuxUnixSocket a, LinuxUnixSocket b)
    {
        if (a.Type != b.Type || a.IsConnected || b.IsConnected || ReferenceEquals(a, b))
        {
            throw new InvalidOperationException("Unix-Sockets nur einmal und paarweise gleichen Typs verbinden");
        }

        var link = new Link(a._budget ?? b._budget);
        a._sideA = true;
        b._sideA = false;
        a.Peer = b;
        b.Peer = a;
        Volatile.Write(ref a._link, link);
        Volatile.Write(ref b._link, link);
    }

    private Channel Outgoing(Link l) => _sideA ? l.AtoB : l.BtoA;

    private Channel Incoming(Link l) => _sideA ? l.BtoA : l.AtoB;

    private static bool Aborted(ILinuxAbort? abort) => LinuxInterrupt.Check(abort); // V18: auch ein wartendes Signal (-EINTR)

    /// <summary>
    /// Sendet <paramref name="data"/>; <paramref name="fds"/> reisen mit der ersten Nachricht (<paramref name="fdsTaken"/>: übernommen,
    /// sonst gibt der Aufrufer sie frei). Stream: blockierend alles, O_NONBLOCK so viel wie passt; Seqpacket: ganz oder gar nicht,
    /// länger als <see cref="Capacity"/> minus <see cref="MessageOverhead"/> -EMSGSIZE. -EPIPE nach dem Ende der Gegenseite oder shutdown, -ENOTCONN unverbunden, -EINTR beim
    /// Abbruch; wurde schon etwas gesendet, zählt das.
    /// </summary>
    public long Send(ReadOnlySpan<byte> data, LinuxSocketFds? fds, bool nonBlocking, ILinuxAbort? abort, out bool fdsTaken)
    {
        fdsTaken = false;
        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            if (Remote is { } remote)
            {
                return remote.Send(data, nonBlocking, abort); // N5-A: TCP nach außen
            }

            return IsInetDgram ? SendDatagramToPeer(data) : -ENOTCONN; // V27: UDP hat keine Verbindung, nur eine Gegenstelle
        }

        if (!IsStream && data.Length + MessageOverhead > Capacity)
        {
            return -EMSGSIZE;
        }

        if (IsStream && data.IsEmpty)
        {
            return 0; // Linux sendet bei Länge 0 auf einem Stream nichts, auch keine Dateien
        }

        int done = 0;
        lock (l.Gate)
        {
            Channel ch = Outgoing(l);
            while (true)
            {
                if (done == 0 && _pendingError != 0)
                {
                    long err = _pendingError;
                    _pendingError = 0;
                    return -err;
                }

                if (ch.WriteClosed)
                {
                    return done > 0 ? done : -EPIPE; // eigenes SHUT_WR geht vor ECONNREFUSED (Linux: sk_shutdown & SEND_SHUTDOWN zuerst)
                }

                if (IsDgram && PeerClosed)
                {
                    return -ECONNREFUSED;
                }

                if (ch.ReadClosed)
                {
                    return done > 0 ? done : -EPIPE;
                }

                if (Aborted(abort))
                {
                    return done > 0 ? done : -EINTR;
                }

                int space = Capacity - ch.Charged - MessageOverhead; // Platz für Nutzbytes einer weiteren Nachricht
                int want = data.Length - done;
                bool emptyFull = want == 0 && ch.Records.Count >= MaxEmptyQueue; // nur bei Nachrichten ohne Nutzdaten (siehe MaxEmptyQueue)
                int take = Math.Min(space, want);
                if ((IsStream ? space > 0 : space >= want && !DgramQueueFull(ch) && !emptyFull) && ChargeBudget(l.Budget, ref take, IsStream))
                {
                    ch.Records.Enqueue(new Record(data.Slice(done, take).ToArray(), fdsTaken ? null : fds));
                    fdsTaken = true;
                    ch.Bytes += take;
                    ch.Charged += take + MessageOverhead;
                    ch.Held += take + MessageOverhead;
                    ch.Seq++;
                    done += take;
                    Monitor.PulseAll(l.Gate); // Daten für wartende Leser und poll
                    Waiters(l, own: false).SignalAll();
                    if (done == data.Length)
                    {
                        return done;
                    }

                    continue;
                }

                if (nonBlocking)
                {
                    return done > 0 ? done : -EAGAIN;
                }

                Monitor.Wait(l.Gate, LinuxPipe.SliceMs);
            }
        }
    }

    /// <summary>
    /// Empfängt in <paramref name="dst"/>. Stream: verfügbare Bytes (mit <paramref name="waitAll"/> bis <paramref name="dst"/> voll, EOF oder
    /// Dateien); Seqpacket: eine Nachricht, <paramref name="fullLength"/> ist ihre ganze Länge. <paramref name="fds"/>: mitgekommene Dateien,
    /// deren Verweise jetzt der Aufrufer hält (bei <paramref name="peek"/> bleiben sie in der Nachricht, der Aufrufer gibt nichts frei).
    /// 0 am Ende (Gegenseite zu oder shutdown), -EAGAIN ohne Daten bei O_NONBLOCK, -EINTR beim Abbruch, -ENOTCONN unverbunden.
    /// </summary>
    public long Receive(Span<byte> dst, bool peek, bool waitAll, bool nonBlocking, ILinuxAbort? abort, out LinuxSocketFds? fds, out int fullLength)
    {
        fds = null;
        fullLength = 0;
        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            if (Remote is { } remote)
            {
                return remote.Receive(dst, peek, waitAll, nonBlocking, abort); // N5-A: TCP nach außen
            }

            return IsInetDgram ? ReceiveDatagram(dst, peek, nonBlocking, abort, out fullLength, out _, out _) : -ENOTCONN;
        }

        if (IsStream && dst.IsEmpty)
        {
            return 0;
        }

        int got = 0;
        lock (l.Gate)
        {
            Channel ch = Incoming(l);
            while (true)
            {
                if (ch.Records.Count > 0)
                {
                    bool stop = IsStream ? TakeStream(ch, l.Budget, dst, ref got, peek, ref fds) : TakeRecord(ch, l.Budget, dst, ref got, peek, out fds, out fullLength);
                    if (!peek)
                    {
                        Monitor.PulseAll(l.Gate); // Platz für wartende Sender
                        Waiters(l, own: false).SignalAll();
                    }

                    if (stop || !waitAll || peek || got == dst.Length)
                    {
                        return got;
                    }

                    continue;
                }

                if (got == 0 && _pendingError != 0)
                {
                    long err = _pendingError;
                    _pendingError = 0;
                    return -err;
                }

                if ((ch.WriteClosed || ch.ReadClosed) && !(IsDgram && PeerClosed && !ch.ReadClosed))
                {
                    return got;
                }

                if (Aborted(abort))
                {
                    return got > 0 ? got : -EINTR;
                }

                if (nonBlocking)
                {
                    return got > 0 ? got : -EAGAIN;
                }

                Monitor.Wait(l.Gate, LinuxPipe.SliceMs);
            }
        }
    }

    /// <summary>
    /// Review #862 Befund 20: bucht eine Nachricht von <paramref name="take"/> Nutzbytes samt <see cref="MessageOverhead"/> bei der Grenze des
    /// Laufs. <paramref name="partial"/> (Stream): reicht die Grenze nicht für alles, wird <paramref name="take"/> auf den Rest gekürzt;
    /// Nachrichten (Seqpacket, Dgram) gehen nur ganz. false: nichts gebucht, der Sender wartet oder bekommt -EAGAIN wie bei vollem Kanal.
    /// </summary>
    private static bool ChargeBudget(LinuxBufferBudget? budget, ref int take, bool partial)
    {
        if (budget == null || budget.TryCharge((long)take + MessageOverhead))
        {
            return true;
        }

        long rest = budget.Available - MessageOverhead;
        if (!partial || rest <= 0)
        {
            return false;
        }

        int smaller = (int)Math.Min(take, rest);
        if (!budget.TryCharge((long)smaller + MessageOverhead))
        {
            return false; // ein anderer Schreiber war schneller; nächste Runde
        }

        take = smaller;
        return true;
    }

    /// <summary>
    /// poll: ob die Puffergrenze ein Senden jetzt zulässt. Stream sendet Teile, also genügt eine Nachricht mit einem Byte. Seqpacket und
    /// Dgram gehen nur ganz: POLLOUT erst, wenn jede Nachricht, die der Kanal mit <paramref name="charged"/> noch annimmt, auch in die
    /// Grenze passt (Review-P3: sonst meldete poll bereit, send gäbe -EAGAIN und ein epoll-Schreiber kreiste).
    /// </summary>
    private static bool BudgetRoom(LinuxBufferBudget? budget, bool stream, int charged)
        => budget == null || (stream ? budget.Available > MessageOverhead : budget.Available >= Capacity - (long)charged);

    /// <summary>Stream: Bytes aus den vorderen Nachrichten; true, wenn nach einer Nachricht mit Dateien angehalten wurde. Nur unter Gate.</summary>
    private static bool TakeStream(Channel ch, LinuxBufferBudget? budget, Span<byte> dst, ref int got, bool peek, ref LinuxSocketFds? fds)
    {
        bool stopped = false;
        foreach (Record r in ch.Records)
        {
            if (got == dst.Length)
            {
                break;
            }

            LinuxSocketFds? carried = r.Fds;
            int n = Math.Min(dst.Length - got, r.Data.Length - r.Offset);
            r.Data.AsSpan(r.Offset, n).CopyTo(dst.Slice(got));
            got += n;
            if (!peek)
            {
                r.Offset += n;
                ch.Bytes -= n;
                ch.Charged -= n; // Flusskontrolle: Platz im Kanal; die Grenze des Laufs bleibt gebucht, bis das Array frei ist (Befund 26)
                r.Fds = null; // übergeben; der Rest der Nachricht trägt sie nicht mehr
            }

            if (carried != null)
            {
                fds = carried;
                stopped = true; // Linux: nach Dateien endet das Lesen, die nächste Liste kommt mit dem nächsten Aufruf
                break;
            }
        }

        if (!peek)
        {
            while (ch.Records.Count > 0 && ch.Records.Peek().Offset == ch.Records.Peek().Data.Length)
            {
                Record done = ch.Records.Dequeue();
                ch.Charged -= MessageOverhead;
                ch.Held -= done.Data.Length + MessageOverhead;
                budget?.Uncharge(done.Data.Length + MessageOverhead);
            }
        }

        return stopped;
    }

    /// <summary>Seqpacket: genau die vorderste Nachricht. Nur unter Gate.</summary>
    private static bool TakeRecord(Channel ch, LinuxBufferBudget? budget, Span<byte> dst, ref int got, bool peek, out LinuxSocketFds? fds, out int fullLength)
    {
        Record r = peek ? ch.Records.Peek() : ch.Records.Dequeue();
        fullLength = r.Data.Length;
        int n = Math.Min(dst.Length, r.Data.Length);
        r.Data.AsSpan(0, n).CopyTo(dst);
        got = n;
        fds = r.Fds;
        if (!peek)
        {
            ch.Bytes -= r.Data.Length;
            ch.Charged -= r.Data.Length + MessageOverhead;
            ch.Held -= r.Data.Length + MessageOverhead;
            budget?.Uncharge(r.Data.Length + MessageOverhead);
        }

        return true;
    }

    /// <summary>shutdown: 0 = SHUT_RD, 1 = SHUT_WR, 2 = beides. -ENOTCONN unverbunden; ungültiges <paramref name="how"/> prüft der Verteiler.</summary>
    public long Shutdown(int how)
    {
        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            return Remote is { } remote ? remote.Shutdown(how) : -ENOTCONN;
        }

        lock (l.Gate)
        {
            if (how != 1)
            {
                Incoming(l).ReadClosed = true; // Gegenseite bekommt EPIPE; Gepuffertes bleibt lesbar, danach EOF
            }

            if (how != 0)
            {
                Outgoing(l).WriteClosed = true; // Gegenseite liest den Rest, dann EOF; eigenes Senden -EPIPE
                Outgoing(l).Seq++;
            }

            Monitor.PulseAll(l.Gate);
            l.WaitersA.SignalAll();
            l.WaitersB.SignalAll();
        }

        return 0;
    }

    /// <summary>
    /// Beim letzten Verweis (close der letzten Nummer, auch unterwegs gehaltene): beide Richtungen zu; Ungelesenes verfällt wie bei Linux,
    /// mitgeschickte Dateien werden freigegeben. Der Aufrufer hält die Dateisperre oder keine Sperre; ein zweiter Aufruf ändert nichts.
    /// </summary>
    public void Close()
    {
        var work = new LinuxSocketRelease();
        Close(work);
        work.Run();
    }

    /// <summary>
    /// Wie <see cref="Close()"/>, gibt aber nichts weiter frei: Mitgeschickte Dateien und nicht angenommene Verbindungen landen in
    /// <paramref name="work"/> (N5-J F1). So bleibt die Stapeltiefe fest, wie lang die Kette aus Sockets in Sockets auch ist.
    /// </summary>
    internal void Close(LinuxSocketRelease work)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        OnLastClose(work); // V16 senior2 (LinuxUnixSocket.Listen.cs): Namen freigeben, Wartende eines Listeners wecken
        DetachRemote(); // N5-A: Verbindung nach außen schließen, Platz im Lauf frei

        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            return;
        }

        List<LinuxSocketFds>? dropped = null;
        lock (l.Gate)
        {
            Channel incoming = Incoming(l);
            Outgoing(l).WriteClosed = true;
            Outgoing(l).Seq++;
            incoming.ReadClosed = true;
            if (!IsDgram && incoming.Records.Count > 0 && Peer != null)
            {
                Peer._pendingError = ECONNRESET; // wie unix_release_sock: Ungelesenes verworfen, die Gegenseite erfährt es einmal
            }
            foreach (Record r in incoming.Records)
            {
                if (r.Fds != null)
                {
                    (dropped ??= new List<LinuxSocketFds>()).Add(r.Fds);
                }
            }

            incoming.Records.Clear();
            incoming.Bytes = 0;
            l.Budget?.Uncharge(incoming.Held);
            incoming.Charged = 0;
            incoming.Held = 0;
            Monitor.PulseAll(l.Gate);
            l.WaitersA.SignalAll();
            l.WaitersB.SignalAll();
        }

        // Erst der Aufrufer gibt frei (LinuxSocketRelease.Run, außerhalb von Gate, Reihenfolge FileGate vor Gate): Ein freigegebenes Socket
        // kann selbst Dateien halten, die Kette endet bei Dateien ohne weitere Verweise. Zyklen (ein Socket trägt sich selbst) bleiben offen:
        // Linux räumt sie per Garbage Collector ab, hier nicht (LINUX_ABI.md).
        if (dropped != null)
        {
            foreach (LinuxSocketFds f in dropped)
            {
                work.Add(f);
            }
        }
    }

    /// <summary>V22: Ereigniszähler der eingehenden Richtung; unverbunden und lauschend 0 (epoll meldet dann nur Übergänge).</summary>
    public long EdgeSeq
    {
        get
        {
            Link? l = Volatile.Read(ref _link);
            if (l == null)
            {
                return Remote is { } remote ? remote.EdgeSeq : IsInetDgram ? DatagramSeq : 0;
            }

            lock (l.Gate)
            {
                return Incoming(l).Seq;
            }
        }
    }

    /// <summary>Bereitschaft wie Linux' unix_poll; unverbunden nur schreibbereit.</summary>
    public short PollEvents(short events)
    {
        // Ein lauschendes Socket (listen) beantwortet poll selbst (POLLIN bei wartender Verbindung); Teil von senior2.
        short listen = 0;
        bool listening = false;
        ListenEvents(events, ref listen, ref listening);
        if (listening)
        {
            return listen;
        }

        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            if (Remote is { } remote)
            {
                return remote.PollEvents(events); // N5-A
            }

            return UnconnectedEvents(events); // schreibbereit; V27: UDP-Eingang, verweigertes connect
        }

        lock (l.Gate)
        {
            return EventsLocked(l, events);
        }
    }

    // #1173: Wartende je Seite, damit eigenes Senden und Empfangen nicht den eigenen poll weckt. Nur unter Link.Gate.
    private LinuxPollWaiterList Waiters(Link l, bool own) => _sideA == own ? l.WaitersA : l.WaitersB;

    /// <summary>Nur verbundene Sockets wecken; die übrigen fragt poll weiter in Scheiben ab. Ein Link bleibt nach dem Verbinden derselbe.</summary>
    public bool AddPollWaiter(LinuxPollWaiter waiter)
    {
        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            return false;
        }

        lock (l.Gate)
        {
            Waiters(l, own: true).Add(waiter);
        }

        return true;
    }

    public void RemovePollWaiter(LinuxPollWaiter waiter)
    {
        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            return;
        }

        lock (l.Gate)
        {
            Waiters(l, own: true).Remove(waiter);
        }
    }

    private short EventsLocked(Link l, short events)
    {
        Channel inc = Incoming(l);
        Channel outc = Outgoing(l);
        bool rcvShut = (inc.WriteClosed && !(IsDgram && PeerClosed)) || inc.ReadClosed;
        bool sndShut = outc.WriteClosed || outc.ReadClosed;
        short r = _pendingError != 0 ? LinuxPipe.PollErr : (short)0;
        if (inc.Records.Count > 0 || rcvShut)
        {
            r |= (short)(events & LinuxPipe.PollIn);
        }

        if (rcvShut)
        {
            r |= (short)(events & PollRdHup);
        }

        if (rcvShut && sndShut)
        {
            r |= LinuxPipe.PollHup; // wie Linux: beide Richtungen zu, auch ungefragt
        }

        // Linux: schreibbereit, solange höchstens ein Viertel des Sendepuffers belegt ist; nach dem Ende der Gegenseite auch (write: EPIPE).
        // Befund 20: und solange die Puffergrenze des Laufs eine weitere Nachricht zulässt, sonst kreiste ein epoll-Schreiber um -EAGAIN.
        if (sndShut || (outc.Charged * 4L <= Capacity && !DgramQueueFull(outc) && BudgetRoom(l.Budget, IsStream, outc.Charged)))
        {
            r |= (short)(events & LinuxPipe.PollOut);
        }

        return r;
    }

    public bool WaitPoll(short events, long timeoutMs, ILinuxAbort? abort)
    {
        Link? l = Volatile.Read(ref _link);
        if (l == null && Remote is { } remote)
        {
            return remote.WaitPoll(events, timeoutMs, abort); // N5-A: der Connector weckt nicht, Scheiben von 10 ms
        }

        if (l == null)
        {
            // Unverbunden oder lauschend weckt hier niemand (connect gehört dem Verbindenden): in Scheiben bis zur Frist, zum Abbruch
            // oder bis ein Ereignis da ist. Nur eine Scheibe meldete poll auf diesen einen Socket nach 50 ms 0 (Lars-Review #862 P8).
            // Monitor.Wait statt Thread.Sleep, wie die übrigen Wartenden im Kernel. Verbindet ein anderer Thread den Socket, gilt ab der
            // nächsten Scheibe dessen Warteweg.
            long since = System.Diagnostics.Stopwatch.GetTimestamp();
            while (PollEvents(events) == 0)
            {
                long rest = timeoutMs < 0 ? LinuxPipe.SliceMs : timeoutMs - LinuxPipe.ElapsedMs(since);
                if (Aborted(abort) || rest <= 0)
                {
                    return false;
                }

                if (Volatile.Read(ref _link) != null || Remote != null)
                {
                    return WaitPoll(events, timeoutMs < 0 ? -1 : rest, abort);
                }

                lock (_idle)
                {
                    Monitor.Wait(_idle, (int)Math.Min(LinuxPipe.SliceMs, rest));
                }
            }

            return true;
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (l.Gate)
        {
            while (EventsLocked(l, events) == 0)
            {
                long left = timeoutMs < 0 ? LinuxPipe.SliceMs : timeoutMs - LinuxPipe.ElapsedMs(start);
                if (Aborted(abort) || left <= 0)
                {
                    return false;
                }

                Monitor.Wait(l.Gate, (int)Math.Min(LinuxPipe.SliceMs, left));
            }

            return true;
        }
    }

    // ILinuxDescriptor/ILinuxInput: write und read ohne Prozess (der Verteiler nimmt sonst Send/Receive mit dem Abbruch des Aufrufers).
    // Dateien in gelesenen Nachrichten verfallen wie bei Linux' read auf einem Unix-Socket.
    public long Write(ReadOnlySpan<byte> data) => Send(data, null, NonBlocking, null, out _);

    public long ReadInput(Span<byte> dst) => ReadDiscardingFds(dst, null);

    public long ReadAs(Span<byte> dst, ILinuxAbort? abort) => ReadDiscardingFds(dst, abort);

    public long WriteAs(ReadOnlySpan<byte> data, ILinuxAbort? abort) => Send(data, null, NonBlocking, abort, out _);

    /// <summary>read/readv: wie recv ohne Hilfsdaten; mitgekommene Dateien werden freigegeben.</summary>
    public long ReadDiscardingFds(Span<byte> dst, ILinuxAbort? abort)
    {
        long r = Receive(dst, peek: false, waitAll: false, NonBlocking, abort, out LinuxSocketFds? fds, out _);
        fds?.Release();
        return r;
    }

    /// <summary>
    /// ioctl FIONREAD/SIOCINQ (V33): ungelesene Bytes wie Linux' unix_inq_len. Stream und Seqpacket: alle wartenden Bytes; Datagramm
    /// (auch UDP): Länge des vordersten Datagramms; unverbunden 0; lauschend -EINVAL. Mitgeschickte Dateien zählen nicht.
    /// </summary>
    public long ReadableBytes()
    {
        if (IsListening)
        {
            return -EINVAL;
        }

        Link? l = Volatile.Read(ref _link);
        if (l == null)
        {
            return Remote is { } remote ? remote.ReadableBytes() : IsInetDgram ? FirstDatagramLength() : 0;
        }

        lock (l.Gate)
        {
            Channel ch = Incoming(l);
            if (IsDgram)
            {
                return ch.Records.Count > 0 ? ch.Records.Peek().Data.Length : 0;
            }

            return ch.Bytes;
        }
    }

    public bool InputReady => PollEvents(LinuxPipe.PollIn) != 0;

    public bool WaitInput(long timeoutMs) => WaitPoll(LinuxPipe.PollIn, timeoutMs, null);

    /// <summary>Eine Nachricht im Kanal: Bytes ab <see cref="Offset"/> (Stream liest Teile) und die Dateien, bis sie übergeben sind.</summary>
    private sealed class Record
    {
        public Record(byte[] data, LinuxSocketFds? fds)
        {
            Data = data;
            Fds = fds;
        }

        public byte[] Data { get; }

        public int Offset { get; set; }

        public LinuxSocketFds? Fds { get; set; }
    }

    /// <summary>Eine Richtung. WriteClosed: der Sender sendet nicht mehr (close, SHUT_WR); ReadClosed: der Empfänger liest nicht mehr (close, SHUT_RD).</summary>
    private sealed class Channel
    {
        public Queue<Record> Records { get; } = new();

        public int Bytes { get; set; }

        /// <summary>Bytes plus <see cref="MessageOverhead"/> je wartender Nachricht: das zählt gegen <see cref="Capacity"/>; <see cref="Bytes"/> bleibt der Lesbestand (FIONREAD).</summary>
        public int Charged { get; set; }

        /// <summary>
        /// Review #862 Befund 26: was die Richtung bei <see cref="Link.Budget"/> gebucht hat, also der gehaltene Heap: volle Arraylänge plus
        /// <see cref="MessageOverhead"/> je Nachricht, bis die Nachricht ausgereiht ist. <see cref="Charged"/> sinkt beim Teillesen sofort
        /// (Flusskontrolle wie Linux), das Array bleibt aber bis zum letzten Byte erreichbar; früher zählte die Grenze deshalb nur Ungelesenes.
        /// </summary>
        public int Held { get; set; }

        public bool WriteClosed { get; set; }

        public bool ReadClosed { get; set; }

        /// <summary>V22: steigt mit jedem Datensatz und mit dem Ende des Senders (EPOLLET des Empfängers, <see cref="ILinuxEdgeSource"/>).</summary>
        public long Seq { get; set; }
    }

    /// <summary>Gemeinsamer Zustand eines verbundenen Paars: Sperre, beide Richtungen und die Puffergrenze des Laufs.</summary>
    private sealed class Link
    {
        public Link(LinuxBufferBudget? budget) => Budget = budget;

        public object Gate { get; } = new();

        /// <summary>Review #862 Befund 20/26: bucht <see cref="Channel.Held"/> beider Richtungen; null ohne Grenze.</summary>
        public LinuxBufferBudget? Budget { get; }

        public Channel AtoB { get; } = new();

        public Channel BtoA { get; } = new();

        public LinuxPollWaiterList WaitersA { get; } = new();

        public LinuxPollWaiterList WaitersB { get; } = new();
    }
}
