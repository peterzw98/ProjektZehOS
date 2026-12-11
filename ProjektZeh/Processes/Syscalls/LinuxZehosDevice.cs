using System;
using System.Collections.Generic;
using System.Threading;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>N3-F: Pixelquelle für <c>ZEHOS_IOC_PRESENT</c> (ein <c>memfd</c>); die Hosttests setzen ein Array ein.</summary>
internal interface IZehosPixelSource
{
    /// <summary>Aktuelle Länge in Bytes.</summary>
    long Length { get; }

    /// <summary>Liest ab <paramref name="at"/> ohne die Dateiposition zu ändern; Anzahl der gelesenen Bytes (kürzer am Ende).</summary>
    long ReadAt(long at, Span<byte> dst);
}

/// <summary>Empfänger der Ereignisse eines Fensters (das Gerät). Aufrufe kommen aus dem Fenster-Thread, nie aus einem Interrupt.</summary>
internal interface IZehosWindowSink
{
    /// <summary>Ein Ereignis wie <c>poll_event</c> (Typen 1-10, PAKETE_ERSTELLEN.md).</summary>
    void Event(int type, int code, int x, int y);

    /// <summary>Der Benutzer hat das Fenster geschlossen; danach kommen keine Ereignisse mehr.</summary>
    void Closed();

    /// <summary>SDL-K: <see cref="IZehosWindow.CanPresent"/> ist eben true geworden (Fenster gezeichnet und aktiv); weckt poll auf POLLOUT.</summary>
    void PresentReady();
}

/// <summary>Ein Fenster des Desktops für ein natives Programm (Umsetzung in Cosmos-Code, Hosttests mit Ersatz).</summary>
internal interface IZehosWindow
{
    /// <summary>
    /// Zeigt ein Bild (0x00RRGGBB, dicht). Mit <paramref name="wait"/> blockiert es, solange das Fenster
    /// verdeckt oder inaktiv ist; ohne liefert es dann -EAGAIN und übernimmt das Bild nicht. Das erste Bild macht das Fenster in beiden
    /// Fällen sichtbar. 0, -EAGAIN, -EINTR beim Abbruch des Aufrufers, -EPIPE nach dem Schließen.
    /// </summary>
    long Present(uint[] pixels, int width, int height, bool wait, ILinuxAbort? abort);

    /// <summary>
    /// SDL-K: true, wenn <see cref="Present"/> jetzt nicht warten würde (gezeigt, aktiv, kürzlich gezeichnet). Das Gerät fragt es unter seiner
    /// Sperre ab; das Fenster nimmt darin nur seine eigene (Reihenfolge Gerät vor Fenster).
    /// </summary>
    bool CanPresent { get; }

    /// <summary>Zeigerfang ein/aus; false ohne Fokus (dann -EAGAIN).</summary>
    bool SetPointerCapture(bool on);

    /// <summary>#831 Paket 6: true, solange das Fenster gezeigt, aktiv und der Desktop sichtbar ist (Zwischenablage nur dann, sonst -EAGAIN).</summary>
    bool HasFocus { get; }

    /// <summary>
    /// #831 Paket 6: Vollbild anfordern (asynchron, der Desktop übernimmt es in seiner Schleife und meldet <c>ZEHOS_EV_FULLSCREEN</c>).
    /// Einschalten false ohne Fokus oder vor dem ersten Bild (dann -EAGAIN); Ausschalten gelingt immer.
    /// </summary>
    bool SetFullscreen(bool on);

    /// <summary>Das Programm gibt das Fenster frei (letztes close des Geräts); ein zweiter Aufruf ändert nichts.</summary>
    void Dispose();
}

/// <summary>Legt Fenster an; null, wenn es keinen Desktop gibt (dann -ENODEV).</summary>
internal interface IZehosWindowHost
{
    IZehosWindow? Open(string title, int width, int height, IZehosWindowSink sink);
}

/// <summary>
/// N3-F: Gerätezustand eines Laufs (ein <c>run</c> mit allen seinen Prozessen): Fensterhost, Fenster je Prozess (höchstens
/// <see cref="ZehosDeviceProtocol.MaxWindowsPerProcess"/>) und der Haken für das Schließen durch den Benutzer, an dem der Lauf
/// die Frist bis SIGTERM und SIGKILL aufhängt (Vertrag, <see cref="WindowClosed"/>).
/// Sperre: <see cref="_gate"/> ist eine Blattsperre; <see cref="WindowClosed"/> läuft außerhalb.
/// </summary>
internal sealed class ZehosDeviceHub
{
    private readonly object _gate = new();
    private readonly Dictionary<int, int> _open = new();

    public ZehosDeviceHub(IZehosWindowHost? host) => Host = host;

    public IZehosWindowHost? Host { get; }

    private volatile bool _windowCreated;

    /// <summary>
    /// true, sobald ein Prozess des Laufs ein Fenster angelegt hat (CREATE erfolgreich); bleibt danach true. Die Startfrist eines
    /// Menülaufs (<see cref="ProjektZeh.Processes.LinuxStartDeadline"/>) endet daran.
    /// </summary>
    public bool WindowCreated => _windowCreated;

    internal void OnWindowCreated() => _windowCreated = true;

    /// <summary>Wird mit dem Gerät gerufen, wenn der Benutzer dessen Fenster schließt (einmal je Fenster); die Frist prüft daran die Halter.</summary>
    public Action<LinuxZehosDevice>? WindowClosed { get; set; }

    /// <summary>Offene Geräte des Prozesses <paramref name="pid"/> (Hosttests).</summary>
    public int OpenCount(int pid)
    {
        lock (_gate)
        {
            return _open.TryGetValue(pid, out int n) ? n : 0;
        }
    }

    /// <summary>open von <c>/dev/zehos</c>: neues Gerät oder -EMFILE über der Grenze je Prozess, -ENODEV ohne Desktop.</summary>
    public long Open(int pid, bool nonBlocking, out LinuxZehosDevice? device)
    {
        device = null;
        if (Host is null)
        {
            return -19; // ENODEV
        }

        lock (_gate)
        {
            int n = _open.TryGetValue(pid, out int c) ? c : 0;
            long quota = ZehosDeviceProtocol.CheckWindowQuota(n);
            if (quota != 0)
            {
                return quota;
            }

            _open[pid] = n + 1;
        }

        device = new LinuxZehosDevice(this, pid, nonBlocking);
        return 0;
    }

    internal void Release(int pid)
    {
        lock (_gate)
        {
            if (_open.TryGetValue(pid, out int n))
            {
                if (n <= 1)
                {
                    _open.Remove(pid);
                }
                else
                {
                    _open[pid] = n - 1;
                }
            }
        }
    }

    internal void OnClosedByUser(LinuxZehosDevice device) => WindowClosed?.Invoke(device);
}

/// <summary>
/// N3-F: ein geöffnetes <c>/dev/zehos</c> (Vertrag „libzehos“ im N5-Plan). Je open ein Fenster, angelegt mit <c>ZEHOS_IOC_CREATE</c> und
/// sichtbar ab dem ersten Bild (<c>ZEHOS_IOC_PRESENT</c>); read liefert ganze <c>zehos_event</c>, nach dem Schließen durch den Benutzer
/// 0 (Ende), poll dann POLLHUP und PRESENT -EPIPE (libzehos erkennt daran <c>zehos_should_exit</c>).
/// <para>
/// Gehört der Deskriptortabelle wie eventfd (<see cref="ILinuxAnonFile"/>): dup, fork und SCM_RIGHTS teilen das Gerät, erst die letzte Nummer
/// schließt das Fenster. Die Fenstergrenze zählt beim Öffner.
/// </para>
/// <para>
/// Sperre: <see cref="_gate"/> wie bei <see cref="LinuxEventFd"/>; darunter nimmt nur das Fenster seine eigene Sperre (Anlegen, Freigeben,
/// <see cref="IZehosWindow.CanPresent"/> für POLLOUT), nie umgekehrt. PRESENT wartet außerhalb davon im Fenster, damit Ereignisse und Schließen
/// das Gerät weiter erreichen.
/// </para>
/// <para>
/// SDL-K: <c>ZEHOS_IOC_PRESENT_NOWAIT</c> liefert -EAGAIN statt zu warten; POLLOUT meldet, wann ein Bild ohne Warten übernommen würde.
/// </para>
/// </summary>
internal sealed class LinuxZehosDevice : ILinuxPollable, ILinuxStatusFlags, ILinuxInput, ILinuxAnonFile, ILinuxEdgeSource, ILinuxPollNotify, IZehosWindowSink
{
    /// <summary>Höchstens so viele ungelesene Ereignisse; darüber fällt das älteste weg (ein Programm, das nicht liest, hält den Desktop nicht auf),
    /// eine Bildbestätigung aber nur, wenn direkt eine neuere folgt.</summary>
    public const int MaxQueuedEvents = 1024;

    private const long EAGAIN = 11, EINVAL = 22, EINTR = 4, EBUSY = 16, ENODEV = 19, EPIPE = 32, EBADF = 9, EFAULT = 14, ENOTTY = 25;

    private readonly object _gate = new();
    private readonly ZehosDeviceHub _hub;
    private readonly Queue<(int Type, int Code, int X, int Y)> _events = new();
    private IZehosWindow? _window;
    private bool _created, _presented, _hangup;
    // SDL-K: _presenting, solange ein PRESENT _presentGate hält (kein POLLOUT); _outWanted, wenn ein NOWAIT seither -EAGAIN bekam
    // (das Ende des PRESENT erhöht dann _seq für epoll mit EPOLLET). _windowShown, sobald ein PRESENT das Fenster erreicht hat.
    private bool _presenting, _outWanted, _windowShown;
    private int _closed;
    private long _seq;
    private readonly LinuxPollWaiterList _pollWaiters = new(); // #1173, unter _gate

    // Puffer für PRESENT, wächst mit dem größten Bild; ein PRESENT gleichzeitig (_presentGate), damit zwei Threads nicht denselben Puffer füllen.
    private readonly object _presentGate = new();
    private byte[] _row = Array.Empty<byte>();
    private uint[] _pixels = Array.Empty<uint>();

    internal LinuxZehosDevice(ZehosDeviceHub hub, int ownerPid, bool nonBlocking)
    {
        _hub = hub;
        OwnerPid = ownerPid;
        NonBlocking = nonBlocking;
    }

    /// <summary>PID des Prozesses, der das Gerät geöffnet hat (Fenstergrenze, Frist nach dem Schließen).</summary>
    public int OwnerPid { get; }

    public bool NonBlocking { get; set; }

    /// <summary>
    /// true, solange irgendeine Deskriptornummer das Gerät noch hält (erst das letzte close ruft <see cref="Close"/>). Mit fork, dup oder
    /// SCM_RIGHTS kann das ein anderer Prozess als der Öffner sein; die Frist nach dem Schließen gilt für alle Halter.
    /// </summary>
    public bool Held => Volatile.Read(ref _closed) == 0;

    /// <summary>O_RDWR wie das open in libzehos, dazu O_NONBLOCK.</summary>
    public int StatusFlags => 2 | (NonBlocking ? LinuxPipeEnd.ONonblock : 0);

    public long EdgeSeq
    {
        get
        {
            lock (_gate)
            {
                return _seq;
            }
        }
    }

    /// <summary>true nach dem Schließen durch den Benutzer (Hosttests).</summary>
    public bool HungUp
    {
        get
        {
            lock (_gate)
            {
                return _hangup;
            }
        }
    }

    /// <summary>Bekannte ioctl-Nummern; alle anderen -ENOTTY, bevor der Aufrufer ein Argument liest (Linux prüft die Nummer zuerst).</summary>
    public static bool KnownRequest(ulong request) =>
        request is ZehosDeviceProtocol.IocCreate or ZehosDeviceProtocol.IocPresent or ZehosDeviceProtocol.IocPresentNoWait
            or ZehosDeviceProtocol.IocPointerCapture or ZehosDeviceProtocol.IocClipSet or ZehosDeviceProtocol.IocClipGet
            or ZehosDeviceProtocol.IocFullscreen;

    /// <summary>
    /// ioctl auf dem Gerät. <paramref name="arg"/> enthält die Bytes des Arguments (Größe aus der ioctl-Nummer), <paramref name="resolveMemFd"/>
    /// löst den fd aus <c>struct zehos_frame</c> im Aufrufer auf (null: -EBADF). Unbekannte Nummern -ENOTTY wie Linux.
    /// <paramref name="memory"/> ist der Speicher des Aufrufers für den Text der Zwischenablage (null: -EFAULT, sobald Bytes zu kopieren sind).
    /// </summary>
    public long Ioctl(uint request, ReadOnlySpan<byte> arg, Func<int, IZehosPixelSource?> resolveMemFd, ILinuxAbort? abort, IUserMemory? memory = null)
    {
        switch (request)
        {
            case ZehosDeviceProtocol.IocCreate:
                return Create(arg);
            case ZehosDeviceProtocol.IocPresent:
            case ZehosDeviceProtocol.IocPresentNoWait:
            {
                long r = ZehosDeviceProtocol.ReadFrame(arg, out ZehosFrame frame);
                if (r != 0)
                {
                    return r;
                }

                IZehosPixelSource? source = resolveMemFd(frame.MemFd);
                return source is null ? -EBADF : Present(frame, source, request == ZehosDeviceProtocol.IocPresent, abort);
            }

            case ZehosDeviceProtocol.IocPointerCapture:
                return arg.Length < ZehosDeviceProtocol.CaptureSize ? -EFAULT : PointerCapture(BitConverter.ToUInt32(arg[..4]) != 0);
            case ZehosDeviceProtocol.IocClipSet:
                return ClipboardSet(arg, memory);
            case ZehosDeviceProtocol.IocClipGet:
                return ClipboardGet(arg, memory);
            case ZehosDeviceProtocol.IocFullscreen:
                return arg.Length < ZehosDeviceProtocol.FullscreenSize ? -EFAULT : Fullscreen(BitConverter.ToUInt32(arg[..4]) != 0);
            default:
                return -ENOTTY;
        }
    }

    private long Create(ReadOnlySpan<byte> arg)
    {
        long r = ZehosDeviceProtocol.ParseCreate(arg, out ZehosCreate create);
        if (r != 0)
        {
            return r;
        }

        lock (_gate)
        {
            // Vertrag: genau einmal und vor dem ersten Bild, sonst -EBUSY.
            if (_created || _presented)
            {
                return -EBUSY;
            }

            _created = true;
        }

        // Fenster außerhalb der Gerätesperre anlegen: der Host nimmt eigene Sperren (Fensterliste des Desktops).
        IZehosWindow? window = _hub.Host?.Open(create.Title, create.Width, create.Height, this);
        lock (_gate)
        {
            if (window is null)
            {
                _created = false;
                return -ENODEV;
            }

            if (_closed != 0)
            {
                // Das letzte close kam während des Anlegens: Fenster sofort wieder freigeben.
                window.Dispose();
                return -EBADF;
            }

            _window = window;
        }

        _hub.OnWindowCreated();
        return 0;
    }

    private long Present(in ZehosFrame frame, IZehosPixelSource source, bool wait, ILinuxAbort? abort)
    {
        IZehosWindow? window;
        lock (_gate)
        {
            if (_hangup)
            {
                return -EPIPE;
            }

            // PRESENT ohne CREATE: kein Fenster, dessen Titel und Größe feststünden (libzehos ruft CREATE immer in zehos_open).
            if (_window is null)
            {
                return -EINVAL;
            }

            window = _window;
            _presented = true;
        }

        if (!wait)
        {
            return PresentNoWait(frame, source, window, abort);
        }

        // Ein zweiter PRESENT wartet auf den ersten, der im Fenster blockieren kann (verdeckt). In Scheiben warten, damit Signal, Abbruch und
        // Schließen auch diesen Wartenden lösen, nicht erst das Ende des Halters.
        while (!Monitor.TryEnter(_presentGate, (int)LinuxPipe.SliceMs))
        {
            if (LinuxInterrupt.Check(abort))
            {
                return -EINTR;
            }

            lock (_gate)
            {
                if (_hangup || _closed != 0)
                {
                    return -EPIPE;
                }
            }
        }

        return PresentHeld(frame, source, window, true, abort);
    }

    // ZEHOS_IOC_PRESENT_NOWAIT: weder auf _presentGate noch im Fenster warten. Ist das Fenster schon gezeigt und nicht bereit, entfällt auch das
    // Umrechnen; das erste Bild geht dagegen bis ins Fenster, damit es sichtbar wird (Vertrag: dann -EAGAIN, Bild nicht übernommen).
    private long PresentNoWait(in ZehosFrame frame, IZehosPixelSource source, IZehosWindow window, ILinuxAbort? abort)
    {
        bool busy = !Monitor.TryEnter(_presentGate);
        lock (_gate)
        {
            if (busy || (_windowShown && !window.CanPresent))
            {
                _outWanted = true;
                if (!busy)
                {
                    Monitor.Exit(_presentGate);
                }

                return -EAGAIN;
            }
        }

        return PresentHeld(frame, source, window, false, abort);
    }

    // Läuft mit gehaltenem _presentGate und gibt ihn frei.
    private long PresentHeld(in ZehosFrame frame, IZehosPixelSource source, IZehosWindow window, bool wait, ILinuxAbort? abort)
    {
        try
        {
            lock (_gate)
            {
                // Der Puffer kann in derselben TryEnter-Scheibe frei werden, in der das Fenster geschlossen wurde (Halter kehrt danach zurück).
                if (_hangup || _closed != 0)
                {
                    return -EPIPE;
                }

                _presenting = true;
            }

            long r = ZehosDeviceProtocol.CheckFrame(frame, source.Length);
            if (r != 0)
            {
                return r;
            }

            long vpV = ProjektZeh.Graphics.VideoProbe.Now; r = Convert(frame, source); ProjektZeh.Graphics.VideoProbe.Time(ProjektZeh.Graphics.VideoProbe.Convert, vpV);
            if (r != 0)
            {
                return r;
            }

            // Wartet mit wait bei verdecktem oder inaktivem Fenster; ohne Gerätesperre.
            r = window.Present(_pixels, frame.Width, frame.Height, wait, abort);
            lock (_gate)
            {
                _windowShown = true;
                if (r == -EAGAIN)
                {
                    _outWanted = true;
                }
            }

            return r;
        }
        finally
        {
            lock (_gate)
            {
                _presenting = false;
                if (_outWanted)
                {
                    // Ein NOWAIT wurde abgewiesen, während dieses PRESENT lief: POLLOUT kann jetzt gelten, Flanke für epoll.
                    _outWanted = false;
                    _seq++;
                    Monitor.PulseAll(_gate);
                    _pollWaiters.SignalAll();
                }
            }

            Monitor.Exit(_presentGate);
        }
    }

    // Kopiert das Bild aus dem memfd nach _pixels (dicht, 0x00RRGGBB). Kürzer gelesen (memfd inzwischen verkleinert): -EFAULT.
    private long Convert(in ZehosFrame frame, IZehosPixelSource source)
    {
        int w = frame.Width, h = frame.Height;
        int need = w * h;
        if (_pixels.Length < need)
        {
            _pixels = new uint[need];
        }

        bool indexed = frame.Format == ZehosDeviceProtocol.FormatIndexed8;
        int bpp = indexed ? 1 : 4;
        int rowBytes = w * bpp;
        if (_row.Length < Math.Max(rowBytes, ZehosDeviceProtocol.PaletteBytes))
        {
            _row = new byte[Math.Max(rowBytes, ZehosDeviceProtocol.PaletteBytes)];
        }

        Span<uint> palette = stackalloc uint[indexed ? 256 : 0];
        if (indexed)
        {
            Span<byte> pal = _row.AsSpan(0, ZehosDeviceProtocol.PaletteBytes);
            if (source.ReadAt(frame.PaletteOffset, pal) != pal.Length)
            {
                return -EFAULT;
            }

            for (int i = 0; i < 256; i++)
            {
                palette[i] = BitConverter.ToUInt32(pal.Slice(i * 4, 4)) & 0x00FF_FFFF;
            }
        }

        for (int y = 0; y < h; y++)
        {
            long at = (long)frame.Offset + (long)y * frame.StridePx * bpp;
            Span<byte> row = _row.AsSpan(0, rowBytes);
            if (source.ReadAt(at, row) != rowBytes)
            {
                return -EFAULT;
            }

            Span<uint> dst = _pixels.AsSpan(y * w, w);
            if (indexed)
            {
                for (int x = 0; x < w; x++)
                {
                    dst[x] = palette[row[x]];
                }
            }
            else
            {
                for (int x = 0; x < w; x++)
                {
                    // Oberstes Byte ist laut Vertrag ungenutzt; der Desktop soll keine Transparenz daraus lesen.
                    dst[x] = BitConverter.ToUInt32(row.Slice(x * 4, 4)) & 0x00FF_FFFF;
                }
            }
        }

        return 0;
    }

    private long PointerCapture(bool on)
    {
        IZehosWindow? window;
        lock (_gate)
        {
            if (_hangup)
            {
                return -EPIPE;
            }

            window = _window;
        }

        if (window is null)
        {
            return -EINVAL;
        }

        // Ausschalten gelingt immer; Einschalten nur mit Fokus (Vertrag: -EAGAIN).
        return window.SetPointerCapture(on) || !on ? 0 : -EAGAIN;
    }

    // Fenster für Zwischenablage und Vollbild: -EPIPE nach dem Schließen, -EINVAL ohne CREATE.
    private long CurrentWindow(out IZehosWindow? window)
    {
        lock (_gate)
        {
            window = _window;
            if (_hangup)
            {
                return -EPIPE;
            }
        }

        return window is null ? -EINVAL : 0;
    }

    // #831 Paket 6: Text aus dem Programm in die gemeinsame Ablage. Nur das aktive Fenster (-EAGAIN), damit ein Programm im Hintergrund die
    // Ablage weder liest noch überschreibt. Der Text wird außerhalb jeder Sperre gelesen; DesktopClipboard nimmt nur seine Blattsperre.
    private long ClipboardSet(ReadOnlySpan<byte> arg, IUserMemory? memory)
    {
        long r = ZehosDeviceProtocol.ReadClip(arg, true, out ulong data, out uint length);
        if (r != 0 || (r = CurrentWindow(out IZehosWindow? window)) != 0)
        {
            return r;
        }

        if (!window!.HasFocus)
        {
            return -EAGAIN;
        }

        var bytes = new byte[length];
        if (length > 0 && (memory is null || !memory.TryRead(data, bytes)))
        {
            return -EFAULT;
        }

        // Ungültiges UTF-8 wird ersetzt wie beim Titel (Anzeige- und Eingabetext, kein Binärinhalt).
        ProjektZeh.Apps.DesktopClipboard.Text = System.Text.Encoding.UTF8.GetString(bytes);
        return 0;
    }

    // Schreibt höchstens length Bytes und liefert die volle Länge; libzehos ruft mit größerem Puffer erneut, wenn sie größer ist.
    private long ClipboardGet(ReadOnlySpan<byte> arg, IUserMemory? memory)
    {
        long r = ZehosDeviceProtocol.ReadClip(arg, false, out ulong data, out uint length);
        if (r != 0 || (r = CurrentWindow(out IZehosWindow? window)) != 0)
        {
            return r;
        }

        if (!window!.HasFocus)
        {
            return -EAGAIN;
        }

        byte[] text = System.Text.Encoding.UTF8.GetBytes(ProjektZeh.Apps.DesktopClipboard.Text);
        int n = (int)Math.Min(length, (uint)text.Length);
        if (n > 0 && (memory is null || !memory.TryWrite(data, text.AsSpan(0, n))))
        {
            return -EFAULT;
        }

        return text.Length;
    }

    private long Fullscreen(bool on)
    {
        long r = CurrentWindow(out IZehosWindow? window);
        if (r != 0)
        {
            return r;
        }

        // Wie Zeigerfang: Ausschalten gelingt immer, Einschalten nur mit Fokus nach dem ersten Bild.
        return window!.SetFullscreen(on) || !on ? 0 : -EAGAIN;
    }

    /// <summary>Vom Fenster: neues Ereignis anhängen und Leser wecken.</summary>
    public void Event(int type, int code, int x, int y)
    {
        lock (_gate)
        {
            if (_hangup || _closed != 0)
            {
                return;
            }

            if (_events.Count >= MaxQueuedEvents)
            {
                DropOldest();
            }

            _events.Enqueue((type, code, x, y));
            _seq++;
            Monitor.PulseAll(_gate);
            _pollWaiters.SignalAll();
        }
    }

    // Volles Fach: das älteste Ereignis fällt weg, aber nie eine Bildbestätigung, auf die noch Zeigerereignisse folgen. Ohne sie ordnete das
    // Programm die folgenden Klicks dem vorher gezeigten Bild zu. Stattdessen fällt das nächstälteste Ereignis weg und die Bestätigung bleibt
    // vorn; sie gilt damit für alle übrigen Ereignisse wie vorher. Folgt direkt eine neuere Bestätigung, ersetzt diese sie. Nur unter _gate;
    // das Umsortieren ist O(n), kommt aber nur bei einem Programm vor, das 1024 Ereignisse nicht liest, und allokiert nicht (Kapazität bleibt).
    private void DropOldest()
    {
        (int Type, int Code, int X, int Y) oldest = _events.Dequeue();
        if (oldest.Type != ZehosDeviceProtocol.EventFrameShown || _events.Count == 0
            || _events.Peek().Type == ZehosDeviceProtocol.EventFrameShown)
        {
            return;
        }

        _events.Dequeue();
        _events.Enqueue(oldest);
        for (int i = _events.Count - 1; i > 0; i--)
        {
            _events.Enqueue(_events.Dequeue());
        }
    }

    /// <summary>Vom Fenster: der Benutzer hat geschlossen. Leser sehen danach die restlichen Ereignisse, dann das Ende.</summary>
    public void Closed()
    {
        lock (_gate)
        {
            if (_hangup)
            {
                return;
            }

            _hangup = true;
            _seq++;
            Monitor.PulseAll(_gate);
            _pollWaiters.SignalAll();
        }

        if (Volatile.Read(ref _closed) == 0)
        {
            _hub.OnClosedByUser(this);
        }
    }

    /// <summary>Vom Fenster: es ist eben bereit geworden (gezeichnet und aktiv); poll und epoll auf POLLOUT wecken.</summary>
    public void PresentReady()
    {
        lock (_gate)
        {
            if (_hangup || _closed != 0)
            {
                return;
            }

            // Hält ein PRESENT den Puffer, gilt POLLOUT erst an seinem Ende: _outWanted bleibt, damit dessen finally die Flanke für epoll liefert.
            if (!_presenting)
            {
                _outWanted = false;
            }

            _seq++;
            Monitor.PulseAll(_gate);
            _pollWaiters.SignalAll();
        }
    }

    /// <summary>Kein Schreiben auf dem Gerät (Bilder kommen per ioctl): -EINVAL wie ein Zeichengerät ohne write.</summary>
    public long Write(ReadOnlySpan<byte> data) => -EINVAL;

    public long WriteAs(ReadOnlySpan<byte> data, ILinuxAbort? abort) => -EINVAL;

    /// <summary>Ganze Ereignisse, so viele passen (mindestens eins, sonst -EINVAL); 0 nach dem Schließen ohne Rest.</summary>
    public long ReadAs(Span<byte> dst, ILinuxAbort? abort)
    {
        long fit = ZehosDeviceProtocol.EventsFor(dst.Length);
        if (fit < 0)
        {
            return fit;
        }

        lock (_gate)
        {
            while (_events.Count == 0)
            {
                if (_hangup || _closed != 0)
                {
                    return 0;
                }

                if (NonBlocking)
                {
                    return -EAGAIN;
                }

                if (abort?.IsAborted == true || (abort as ILinuxSignalWake)?.SignalWaiting == true)
                {
                    return -EINTR;
                }

                Monitor.Wait(_gate, LinuxPipe.SliceMs);
            }

            int n = 0;
            while (_events.Count > 0 && fit-- > 0)
            {
                (int type, int code, int x, int y) = _events.Dequeue();
                ZehosDeviceProtocol.WriteEvent(dst.Slice(n, ZehosDeviceProtocol.EventSize), type, code, x, y);
                n += ZehosDeviceProtocol.EventSize;
            }

            return n;
        }
    }

    public long ReadInput(Span<byte> dst) => ReadAs(dst, null);

    public bool InputReady => PollEvents(LinuxPipe.PollIn) != 0;

    public bool WaitInput(long timeoutMs) => WaitPoll(LinuxPipe.PollIn, timeoutMs, null);

    public bool AddPollWaiter(LinuxPollWaiter waiter)
    {
        lock (_gate)
        {
            _pollWaiters.Add(waiter);
        }

        return true;
    }

    public void RemovePollWaiter(LinuxPollWaiter waiter)
    {
        lock (_gate)
        {
            _pollWaiters.Remove(waiter);
        }
    }

    public short PollEvents(short events)
    {
        lock (_gate)
        {
            return Ready(events);
        }
    }

    public bool WaitPoll(short events, long timeoutMs, ILinuxAbort? abort)
    {
        // Frist nach der Uhr wie LinuxPipe.WaitPoll (Stopwatch ist im Gast belegt, PulseAll weckt vorzeitig).
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_gate)
        {
            while (Ready(events) == 0)
            {
                long left = timeoutMs < 0 ? LinuxPipe.SliceMs : timeoutMs - LinuxPipe.ElapsedMs(start);
                if (left <= 0 || LinuxInterrupt.Check(abort)) // Lars-Review #862 P9: auch ein anstehendes Signal beendet poll
                {
                    return false;
                }

                Monitor.Wait(_gate, (int)Math.Min(left, LinuxPipe.SliceMs));
            }

            return true;
        }
    }

    // POLLIN bei wartendem Ereignis, POLLHUP nach dem Schließen immer (wie Linux, auch ungefragt; Vertrag). Ein Leser bekommt nach POLLHUP
    // noch die restlichen Ereignisse und dann 0; POLLIN bleibt deshalb nach dem Schließen gesetzt, damit read das Ende abholt.
    // POLLOUT (SDL-K), wenn ein PRESENT jetzt nicht warten würde: Fenster angelegt, bereit (CanPresent, unter der Fenstersperre) und kein
    // anderes PRESENT im Gang; vor dem ersten Bild nie (erst NOWAIT macht das Fenster sichtbar), nach dem Schließen nie (POLLHUP genügt).
    private short Ready(short events)
    {
        short r = 0;
        if (_events.Count > 0 || _hangup)
        {
            r |= (short)(events & LinuxPipe.PollIn);
        }

        if ((events & LinuxPipe.PollOut) != 0 && !_hangup && _closed == 0 && !_presenting && _window is { CanPresent: true })
        {
            r |= LinuxPipe.PollOut;
        }

        if (_hangup)
        {
            r |= LinuxPipe.PollHup;
        }

        return r;
    }

    /// <summary>Letztes close: Fenster freigeben, Fenstergrenze des Öffners zurückgeben, Wartende wecken.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        IZehosWindow? window;
        lock (_gate)
        {
            window = _window;
            _window = null;
            _events.Clear();
            Monitor.PulseAll(_gate);
            _pollWaiters.SignalAll();
        }

        window?.Dispose();
        _hub.Release(OwnerPid);
    }
}
