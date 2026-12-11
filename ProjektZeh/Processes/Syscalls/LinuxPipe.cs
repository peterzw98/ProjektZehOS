using System;
using System.Diagnostics;
using System.Threading;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// Ein Deskriptor, dessen Bereitschaft poll selbst erfragt und auf die es warten kann (V13: Pipe-Enden). Das Terminal bleibt bei
/// <see cref="ILinuxInput"/>; für ein Objekt, das beides ist, nimmt poll diese Schnittstelle.
/// </summary>
internal interface ILinuxPollable : ILinuxDescriptor
{
    /// <summary>
    /// Bereite Ereignisse ohne Warten: die Teilmenge von <paramref name="events"/> aus POLLIN und POLLOUT, dazu immer POLLERR und
    /// POLLHUP, wenn sie zutreffen (wie Linux, auch ungefragt).
    /// </summary>
    short PollEvents(short events);

    /// <summary>
    /// Wartet höchstens <paramref name="timeoutMs"/> (negativ: ohne Frist), bis <see cref="PollEvents"/> etwas meldet oder das Programm
    /// <paramref name="abort"/> abbricht; liefert, ob etwas bereit ist. Das Prüfen geschieht unter derselben Sperre wie das Wecken, damit kein
    /// Ereignis zwischen dem Durchsuchen in poll und dem Schlaf verloren geht.
    /// </summary>
    bool WaitPoll(short events, long timeoutMs, ILinuxAbort? abort);

    /// <summary>
    /// read/readv eines Prozesses, der bei seinem Abbruch nicht weiter warten darf. V16: Der Abbruch ist der des Aufrufers, nicht des
    /// Erzeugers; über vfork und SCM_RIGHTS benutzen andere Prozesse dasselbe Objekt, und der Erzeuger darf vorher enden. -EBADF, wenn nur zum
    /// Schreiben offen.
    /// </summary>
    long ReadAs(Span<byte> dst, ILinuxAbort? abort);

    /// <summary>write wie <see cref="ReadAs"/> mit dem Abbruch des Aufrufers; -EBADF, wenn nur zum Lesen offen.</summary>
    long WriteAs(ReadOnlySpan<byte> data, ILinuxAbort? abort);
}

/// <summary>
/// V22 (epoll mit EPOLLET): Zähler der Ereignisse, die ein Leser sehen soll (neue Daten, Ende der Gegenseite). epoll meldet einen
/// flankengesteuerten Eintrag erneut, wenn sich der Zähler seit der letzten Meldung bewegt hat, auch wenn der Deskriptor die ganze Zeit
/// lesbar blieb (Linux weckt bei jedem Schreiben). Deskriptoren ohne Zähler meldet epoll nur beim Übergang von nicht bereit zu bereit.
/// </summary>
internal interface ILinuxEdgeSource : ILinuxDescriptor
{
    /// <summary>Steigt bei jedem solchen Ereignis; der Wert selbst bedeutet nichts.</summary>
    long EdgeSeq { get; }
}

/// <summary>
/// Ein Deskriptor mit Statusflags der offenen Datei (V16): fcntl F_GETFL/F_SETFL für Pipe-Enden und Unix-Sockets. O_NONBLOCK gehört wie
/// bei Linux zur offenen Datei; dup und SCM_RIGHTS teilen es.
/// </summary>
internal interface ILinuxStatusFlags : ILinuxDescriptor
{
    /// <summary>O_NONBLOCK.</summary>
    bool NonBlocking { get; set; }

    /// <summary>Flags für F_GETFL: Zugriffsart (O_RDONLY, O_WRONLY, O_RDWR), dazu O_NONBLOCK.</summary>
    int StatusFlags { get; }
}

/// <summary>
/// Pipe innerhalb eines Prozesses (V13, pipe/pipe2): ein Ringpuffer bis <see cref="Capacity"/> Bytes, ein Lese- und ein Schreibende.
/// LibCore (Ladybird) weckt seine Ereignisschleife über eine solche Pipe aus anderen Threads; deshalb blockieren Lesen und Schreiben
/// wie bei Linux und poll wartet auf beide Enden.
/// <para>
/// Nebenläufigkeit: <see cref="_gate"/> ist eine Blattsperre. Darin wird nur der Puffer bewegt; Benutzerspeicher kopiert der Verteiler
/// vorher oder nachher, ohne die Sperre, und nimmt keine andere Sperre darin. Wer die Sperre hält und warten muss, schläft mit
/// <see cref="Monitor.Wait(object, int)"/> in Scheiben von <see cref="SliceMs"/>; so erreicht ein Abbruch (exit_group, Zeitlimit der
/// Shell) jeden Wartenden, auch wenn ein Wecken verloren ginge. Sperrreihenfolge: FileGate des Prozesses vor <see cref="_gate"/>
/// (close unter der Dateisperre schließt ein Ende); Lesen und Schreiben einer Pipe halten die Dateisperre nicht.
/// </para>
/// </summary>
internal sealed class LinuxPipe
{
    /// <summary>Puffergröße wie bei Linux (16 Seiten).</summary>
    public const int Capacity = 65536;

    /// <summary>PIPE_BUF: Schreiben bis zu dieser Länge geschieht ganz oder gar nicht.</summary>
    public const int AtomicMax = 4096;

    /// <summary>Längster Schlaf am Stück; danach prüft der Wartende den Abbruch.</summary>
    public const int SliceMs = 50;

    public const short PollIn = 1, PollOut = 4, PollErr = 8, PollHup = 0x10;

    private const long EAGAIN = 11, EINTR = 4, EPIPE = 32;

    private readonly object _gate = new();
    private readonly ILinuxAbort? _abort;

    /// <summary>Anfangsgröße des Rings; sie zählt nicht gegen die Puffergrenze (wie das Objekt selbst, begrenzt über die Deskriptoren).</summary>
    private const int InitialSize = 256;

    // Review #862 Befund 20: Puffergrenze des Laufs; gebucht ist, was der Ring über InitialSize hinaus belegt (_charged). Ist der Ring
    // leer, fällt er auf InitialSize zurück und gibt die Buchung frei (ShrinkEmptyLocked, wie Linux die Seiten einer geleerten Pipe):
    // sonst hielten einmal gewachsene, leere Pipes die Grenze besetzt und jedes Senden des Laufs bliebe stehen.
    private readonly LinuxBufferBudget? _budget;
    private int _charged;

    // Klein anfangen: Weckpipes tragen nur wenige Bytes, gewachsen wird bis Capacity.
    private byte[] _buffer = new byte[InitialSize];
    private int _head;
    private int _count;
    private int _readers = 1;
    private int _writers = 1;

    // V22: Ereigniszähler je Richtung für EPOLLET (ILinuxEdgeSource): _inSeq für das Leseende (geschrieben, Schreibende zu),
    // _outSeq für das Schreibende (gelesen, Leseende zu). Getrennt wie Linux' rd_wait/wr_wait: Lesen weckt keinen EPOLLIN-Eintrag.
    private long _inSeq;
    private long _outSeq;

    // #1173: poll/epoll über mehrere Deskriptoren, je Ende getrennt: Lesen weckt nur, wer auf das Schreibende wartet, und umgekehrt.
    private readonly LinuxPollWaiterList _inWaiters = new();
    private readonly LinuxPollWaiterList _outWaiters = new();

    private LinuxPipe(ILinuxAbort? abort, LinuxBufferBudget? budget)
    {
        _abort = abort;
        _budget = budget;
    }

    /// <summary>
    /// Legt eine Pipe an. <paramref name="abort"/> (der Prozess) beendet Wartende beim Abbruch des Programms; <paramref name="budget"/> ist
    /// die Puffergrenze des Laufs (null: keine).
    /// </summary>
    public static (LinuxPipeReader Reader, LinuxPipeWriter Writer) Create(ILinuxAbort? abort, bool nonBlocking, LinuxBufferBudget? budget = null)
    {
        var pipe = new LinuxPipe(abort, budget);
        return (new LinuxPipeReader(pipe) { NonBlocking = nonBlocking }, new LinuxPipeWriter(pipe) { NonBlocking = nonBlocking });
    }

    /// <summary>Anzahl ungelesener Bytes (Tests).</summary>
    public int Buffered
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    // V16: der Abbruch des aufrufenden Prozesses; nur ohne ihn (Aufrufe über ILinuxInput/ILinuxDescriptor) der des Erzeugers wie bisher.
    // Sonst bekäme ein Prozess, dem die Pipe per vfork oder SCM_RIGHTS gehört, nach dem Ende des Erzeugers nur noch -EINTR.
    // V18: Ein wartendes Signal zählt nur beim Aufrufer (nicht beim Erzeuger der Pipe, der ein anderer Prozess sein kann).
    private bool Aborted(ILinuxAbort? caller) => (caller ?? _abort) is { IsAborted: true } || caller is ILinuxSignalWake { SignalWaiting: true };

    /// <summary>Liest verfügbare Bytes; 0 am Ende (kein Schreibende mehr offen), -EAGAIN ohne Daten bei O_NONBLOCK, -EINTR beim Abbruch.</summary>
    public long Read(Span<byte> dst, bool nonBlocking, ILinuxAbort? caller = null)
    {
        if (dst.IsEmpty)
        {
            return 0;
        }

        lock (_gate)
        {
            while (true)
            {
                if (_count > 0)
                {
                    int n = Math.Min(dst.Length, _count);
                    int first = Math.Min(n, _buffer.Length - _head);
                    _buffer.AsSpan(_head, first).CopyTo(dst);
                    _buffer.AsSpan(0, n - first).CopyTo(dst.Slice(first));
                    _head = (_head + n) % _buffer.Length;
                    _count -= n;
                    if (_count == 0)
                    {
                        _head = 0;
                        ShrinkEmptyLocked();
                    }

                    _outSeq++;
                    Monitor.PulseAll(_gate); // Platz für wartende Schreiber
                    _outWaiters.SignalAll();
                    return n;
                }

                if (_writers == 0)
                {
                    return 0;
                }

                if (Aborted(caller))
                {
                    return -EINTR;
                }

                if (nonBlocking)
                {
                    return -EAGAIN;
                }

                Monitor.Wait(_gate, SliceMs);
            }
        }
    }

    /// <summary>
    /// Schreibt alles (blockierend) oder so viel wie passt (O_NONBLOCK). Bis <see cref="AtomicMax"/> Bytes nur ganz: ohne Platz dafür
    /// wartet der Aufruf oder liefert -EAGAIN. -EPIPE ohne Leseende (SIGPIPE wird nicht zugestellt, die Signale sind in S1 nur
    /// verwaltet), -EINTR beim Abbruch; wurde schon etwas geschrieben, zählt das.
    /// </summary>
    public long Write(ReadOnlySpan<byte> src, bool nonBlocking, ILinuxAbort? caller = null)
    {
        if (src.IsEmpty)
        {
            return 0;
        }

        bool atomic = src.Length <= AtomicMax;
        int done = 0;
        lock (_gate)
        {
            while (true)
            {
                if (_readers == 0)
                {
                    return done > 0 ? done : -EPIPE;
                }

                if (Aborted(caller))
                {
                    return done > 0 ? done : -EINTR;
                }

                int space = WritableLocked(atomic ? src.Length : src.Length - done, atomic);
                if (atomic ? space >= src.Length : space > 0)
                {
                    int take = Math.Min(space, src.Length - done);
                    Append(src.Slice(done, take));
                    done += take;
                    _inSeq++;
                    Monitor.PulseAll(_gate); // Daten für wartende Leser und poll
                    _inWaiters.SignalAll();
                    if (done == src.Length)
                    {
                        return done;
                    }

                    continue;
                }

                if (nonBlocking)
                {
                    return done > 0 ? done : -EAGAIN;
                }

                Monitor.Wait(_gate, SliceMs);
            }
        }
    }

    /// <summary>Größe des Rings, die <paramref name="need"/> Bytes fasst (Verdopplung, höchstens <see cref="Capacity"/>).</summary>
    private int GrownSize(int need)
    {
        int size = _buffer.Length;
        while (size < need)
        {
            size *= 2;
        }

        return Math.Min(size, Capacity);
    }

    /// <summary>
    /// Wie viele der nächsten <paramref name="want"/> Bytes der Ring aufnehmen kann. Braucht das ein Vergrößern, wird es hier bei der
    /// Puffergrenze gebucht (Review #862 Befund 20); reicht die Grenze nicht, nur der Platz im jetzigen Ring. <paramref name="whole"/>
    /// (atomarer Schreiber): passt nicht alles in <see cref="Capacity"/>, wird nichts gebucht, denn er schreibt dann nicht (Review-P3:
    /// sonst lief <see cref="_charged"/> dem Ring voraus). Nur unter <see cref="_gate"/>.
    /// </summary>
    private int WritableLocked(int want, bool whole)
    {
        int free = Capacity - _count;
        if (whole && want > free)
        {
            return free;
        }

        int need = _count + Math.Min(want, free);
        if (need <= _buffer.Length || _budget == null)
        {
            return free;
        }

        int grow = GrownSize(need) - Math.Max(_buffer.Length, InitialSize + _charged);
        if (grow <= 0 || _budget.TryCharge(grow))
        {
            _charged += Math.Max(grow, 0);
            return free;
        }

        return _buffer.Length - _count;
    }

    /// <summary>
    /// Leerer Ring: zurück auf <see cref="InitialSize"/> und Buchung freigeben (Review #862 Befund 20, P2). Kostet bei großen Übertragungen ein Neuanlegen je Füllung
    /// (GrownSize wächst in einem Schritt). Nur unter <see cref="_gate"/>.
    /// </summary>
    private void ShrinkEmptyLocked()
    {
        if (_buffer.Length > InitialSize)
        {
            _buffer = new byte[InitialSize];
        }

        _budget?.Uncharge(_charged);
        _charged = 0;
    }

    /// <summary>Hängt an den Ring an; vergrößert ihn vorher bis höchstens <see cref="Capacity"/>. Nur unter <see cref="_gate"/>.</summary>
    private void Append(ReadOnlySpan<byte> src)
    {
        int need = _count + src.Length;
        if (need > _buffer.Length)
        {
            var grown = new byte[GrownSize(need)];
            int first = Math.Min(_count, _buffer.Length - _head);
            _buffer.AsSpan(_head, first).CopyTo(grown);
            _buffer.AsSpan(0, _count - first).CopyTo(grown.AsSpan(first));
            _buffer = grown;
            _head = 0;
        }

        int tail = (_head + _count) % _buffer.Length;
        int part = Math.Min(src.Length, _buffer.Length - tail);
        src.Slice(0, part).CopyTo(_buffer.AsSpan(tail));
        src.Slice(part).CopyTo(_buffer.AsSpan(0));
        _count += src.Length;
    }

    /// <summary>Bereitschaft eines Endes; nur unter <see cref="_gate"/>.</summary>
    private short EventsLocked(bool reader, short events)
    {
        short r = 0;
        if (reader)
        {
            if (_count > 0)
            {
                r |= (short)(events & PollIn);
            }

            if (_writers == 0)
            {
                r |= PollHup; // Linux: Ende der Daten, auch ungefragt; POLLIN nur mit Bytes
            }
        }
        else
        {
            if (_readers == 0)
            {
                r |= PollErr;
            }

            // Wie Linux' pipe_poll: bereit, solange eine Seite frei ist, auch ohne Leser (dann POLLOUT|POLLERR; V22, gegen Linux 6.12
            // geprüft). Ohne Leser ist der Puffer geleert, also immer frei.
            // Befund 20: und solange der Ring ohne Vergrößern Platz hat oder die Puffergrenze das Vergrößern zulässt.
            if (Capacity - _count >= AtomicMax && (_budget == null || _readers == 0 || _buffer.Length - _count >= AtomicMax
                || _budget.Available >= GrownSize(_count + AtomicMax) - Math.Max(_buffer.Length, InitialSize + _charged)))
            {
                r |= (short)(events & PollOut);
            }
        }

        return r;
    }

    /// <summary>V22: Ereigniszähler des Endes (<see cref="ILinuxEdgeSource"/>).</summary>
    public long EdgeSeq(bool reader)
    {
        lock (_gate)
        {
            return reader ? _inSeq : _outSeq;
        }
    }

    /// <summary>#1173: Anmeldung eines poll/epoll_wait am Ende <paramref name="reader"/>.</summary>
    public void AddPollWaiter(bool reader, LinuxPollWaiter waiter)
    {
        lock (_gate)
        {
            (reader ? _inWaiters : _outWaiters).Add(waiter);
        }
    }

    public void RemovePollWaiter(bool reader, LinuxPollWaiter waiter)
    {
        lock (_gate)
        {
            (reader ? _inWaiters : _outWaiters).Remove(waiter);
        }
    }

    public short PollEvents(bool reader, short events)
    {
        lock (_gate)
        {
            return EventsLocked(reader, events);
        }
    }

    public bool WaitPoll(bool reader, short events, long timeoutMs, ILinuxAbort? caller = null)
    {
        // Die Frist läuft nach der Uhr, nicht nach Scheiben: PulseAll weckt bei jedem Lesen oder Schreiben eines anderen Threads vorzeitig,
        // ein Zählen der nominalen Scheibe verkürzte die Frist dann beliebig (V13-Review P2-1: 1500 ms wurden 71 ms).
        long start = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            while (EventsLocked(reader, events) == 0)
            {
                long left = timeoutMs < 0 ? SliceMs : timeoutMs - ElapsedMs(start);
                if (Aborted(caller) || left <= 0)
                {
                    return false;
                }

                Monitor.Wait(_gate, (int)Math.Min(SliceMs, left));
            }

            return true;
        }
    }

    /// <summary>Vergangene Millisekunden seit <paramref name="start"/> (Stopwatch-Ticks, im Gast an den TSC gebunden).</summary>
    internal static long ElapsedMs(long start) => (long)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);

    /// <summary>Das letzte Verweis auf ein Ende ist zu: Leser bekommen EOF, Schreiber EPIPE; Wartende wachen auf.</summary>
    public void CloseEnd(bool reader)
    {
        lock (_gate)
        {
            if (reader)
            {
                _readers--;
                _outSeq++;
                if (_readers == 0)
                {
                    // Ungelesenes verwerfen wie Linux; der Puffer wird nicht mehr gebraucht.
                    _buffer = new byte[1];
                    _head = 0;
                    _count = 0;
                    _budget?.Uncharge(_charged);
                    _charged = 0;
                }
            }
            else
            {
                _writers--;
                _inSeq++;
            }

            Monitor.PulseAll(_gate);
            _inWaiters.SignalAll();
            _outWaiters.SignalAll();
        }
    }
}

/// <summary>Gemeinsames eines Pipe-Endes: Statusflags (O_NONBLOCK) und einmaliges Schließen.</summary>
internal abstract class LinuxPipeEnd : ILinuxPollable, ILinuxStatusFlags, ILinuxEdgeSource, ILinuxPollNotify
{
    public const int ONonblock = 0x800;

    private int _closed;

    protected LinuxPipeEnd(LinuxPipe pipe) => Pipe = pipe;

    public LinuxPipe Pipe { get; }

    /// <summary>O_NONBLOCK; gehört wie bei Linux zur offenen Datei, dup teilt es.</summary>
    public bool NonBlocking { get; set; }

    public abstract bool IsReader { get; }

    /// <summary>Flags für F_GETFL: O_RDONLY oder O_WRONLY, dazu O_NONBLOCK.</summary>
    public int StatusFlags => (IsReader ? 0 : 1) | (NonBlocking ? ONonblock : 0);

    public abstract long Write(ReadOnlySpan<byte> data);

    public short PollEvents(short events) => Pipe.PollEvents(IsReader, events);

    public long EdgeSeq => Pipe.EdgeSeq(IsReader);

    public bool AddPollWaiter(LinuxPollWaiter waiter)
    {
        Pipe.AddPollWaiter(IsReader, waiter);
        return true;
    }

    public void RemovePollWaiter(LinuxPollWaiter waiter) => Pipe.RemovePollWaiter(IsReader, waiter);

    public bool WaitPoll(short events, long timeoutMs, ILinuxAbort? abort) => Pipe.WaitPoll(IsReader, events, timeoutMs, abort);

    public long ReadAs(Span<byte> dst, ILinuxAbort? abort) => IsReader ? Pipe.Read(dst, NonBlocking, abort) : -9; // EBADF

    public long WriteAs(ReadOnlySpan<byte> data, ILinuxAbort? abort) => IsReader ? -9 : Pipe.Write(data, NonBlocking, abort);

    /// <summary>Beim letzten close (keine Nummer zeigt mehr darauf); ein zweiter Aufruf ändert nichts.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            Pipe.CloseEnd(IsReader);
        }
    }
}

/// <summary>Leseende: liest über <see cref="ILinuxInput"/>, damit read und readv ohne Dateisperre blockieren dürfen wie fd 0.</summary>
internal sealed class LinuxPipeReader : LinuxPipeEnd, ILinuxInput
{
    public LinuxPipeReader(LinuxPipe pipe)
        : base(pipe)
    {
    }

    public override bool IsReader => true;

    public override long Write(ReadOnlySpan<byte> data) => -9; // EBADF: nur zum Lesen offen

    public long ReadInput(Span<byte> dst) => Pipe.Read(dst, NonBlocking);

    public bool InputReady => PollEvents(LinuxPipe.PollIn) != 0;

    public bool WaitInput(long timeoutMs) => WaitPoll(LinuxPipe.PollIn, timeoutMs, null);
}

/// <summary>Schreibende; read darauf liefert -EBADF.</summary>
internal sealed class LinuxPipeWriter : LinuxPipeEnd
{
    public LinuxPipeWriter(LinuxPipe pipe)
        : base(pipe)
    {
    }

    public override bool IsReader => false;

    public override long Write(ReadOnlySpan<byte> data) => Pipe.Write(data, NonBlocking);
}
