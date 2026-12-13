using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Native;

/// <summary>
/// N3-F: Fensterhost des Desktops für <c>/dev/zehos</c>. Fenster entstehen auf dem Programmthread (ioctl CREATE) und bleiben
/// unsichtbar bis zum ersten Bild; dann stellt sie die Hauptschleife des Desktops über <see cref="TakePending"/> auf. Der Host hält nur
/// diese Warteliste unter seiner Sperre (Blattsperre).
/// </summary>
internal sealed class NativeWindowHost : IZehosWindowHost
{
    private readonly object gate = new();
    private readonly List<NativeWindowApp> pending = new();

    public IZehosWindow? Open(string title, int width, int height, IZehosWindowSink sink) => new NativeWindowApp(this, title, width, height, sink);

    internal void RequestShow(NativeWindowApp app)
    {
        lock (gate) pending.Add(app);
    }

    /// <summary>Fenster, die seit dem letzten Aufruf ihr erstes Bild gezeigt haben (Hauptschleife des Desktops).</summary>
    public NativeWindowApp[] TakePending()
    {
        lock (gate)
        {
            if (pending.Count == 0) return [];
            var taken = pending.ToArray();
            pending.Clear();
            return taken;
        }
    }
}

/// <summary>
/// N3-F: ein Fenster eines nativen Programms. Das Programm liefert Bilder über <see cref="Present"/> (blockiert wie <c>present</c>
/// der Wasm-Spiele, solange das Fenster verdeckt oder inaktiv ist, oder liefert dann -EAGAIN, SDL-K) und liest Eingaben über das Gerät
/// (<see cref="IZehosWindowSink"/>).
/// <para>
/// Sperren: <see cref="gate"/> schützt Bild und Eingabe. Das Gerät ruft <see cref="Dispose"/> auch unter seiner eigenen Sperre;
/// deshalb ruft dieses Fenster den <see cref="sink"/> nie unter <see cref="gate"/> (Reihenfolge Gerät vor Fenster).
/// </para>
/// </summary>
internal sealed class NativeWindowApp : IApplication, IZehosWindow
{
    // Ohne Zeichnen in dieser Zeit ist das Fenster nicht sichtbar (Textshell, minimiert): Present wartet dann.
    private const long VisibleTimeoutMilliseconds = 250;
    private const long KeepAliveMilliseconds = 100;
    private const int WaitSliceMilliseconds = 50;

    /// <summary>
    /// Ereignistyp „Bild gezeigt“ (<c>ZEHOS_EV_FRAME</c>, nur native Fenster): <c>code</c> = Folgenummer des gezeigten PRESENT (1, 2, … je Fenster,
    /// nur erfolgreiche zählen), <c>x/y</c> = dessen Breite/Höhe. Kommt beim ersten gezeigten Bild und immer, wenn sich die Größe des gezeigten Bildes
    /// ändert; alle Zeigerereignisse danach haben Koordinaten in diesem Bild, alle davor in dem vorher gezeigten (Fund B4).
    /// </summary>
    internal const int FrameShownEvent = ZehosDeviceProtocol.EventFrameShown;
    private readonly NativeWindowHost host;
    private readonly IZehosWindowSink sink;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Func<long> elapsedMilliseconds;
    private readonly object gate = new();
    private readonly AppInputBuffer input = new();
    private readonly List<AppInputEvent> drained = new();
    // #1034: frame ist das zuletzt abgegebene Bild (Draw liest es unter gate). spare ist der zweite Puffer, in den Present außerhalb von gate
    // kopiert; unter gate werden nur die Verweise getauscht. null, solange ein Present ihn zum Kopieren hält.
    private uint[] frame = [];
    private uint[]? spare = [];
    private readonly Action<uint[], uint[], int> copyPixels;
    private int frameWidth, frameHeight, frameRevision, drawnRevision = -1;
    private int[] scaled = [];
    private int[] sourceColumns = [], sourceRows = [];
    private int scaledFrameWidth, scaledFrameHeight;
    private long lastDrawMilliseconds = long.MinValue / 2;
    // Größe des Bildes, auf das die Eingabe zuletzt abgebildet wurde (gemeldet mit FrameShownEvent); nur unter gate.
    private int shownFrameWidth, shownFrameHeight;
    private bool active, shown, presentWaiting, released;
    // #831 Paket 6: Vollbildwunsch des Programms (Syscall-Thread), vom Desktopthread in WindowManager.Update übernommen; nur unter gate.
    private bool fullscreenRequested, fullscreenPending;
    private int userClosed;

    /// <param name="copyPixels">Kopiert ein Bild in den Puffer des Fensters (Quelle, Ziel, Pixel); null = <see cref="Array.Copy(Array, Array, int)"/>.
    /// Nur Tests setzen ihn, um eine Kopie mitten im Lauf anzuhalten.</param>
    /// <param name="milliseconds">Zeitquelle für Sichtbarkeit und Keep-alive (Millisekunden); null = Stoppuhr des Fensters.
    /// Nur Tests setzen sie, damit das 250-ms-Fenster von <see cref="Present"/> nicht von der Laufzeit des Tests abhängt.</param>
    internal NativeWindowApp(NativeWindowHost host, string title, int width, int height, IZehosWindowSink sink,
        Action<uint[], uint[], int>? copyPixels = null, Func<long>? milliseconds = null)
    {
        elapsedMilliseconds = milliseconds ?? (() => clock.ElapsedMilliseconds);
        this.host = host;
        this.sink = sink;
        this.copyPixels = copyPixels ?? ((source, target, count) => Array.Copy(source, target, count));
        Title = title.Length == 0 ? "Programm" : title;
        Width = width;
        Height = height;
    }

    public string Title { get; }

    /// <summary>Wunschgröße aus ZEHOS_IOC_CREATE (Inhalt ohne Titelleiste).</summary>
    public int Width { get; }

    public int Height { get; }

    /// <summary>true, sobald das Programm das Gerät geschlossen hat: der Desktop nimmt das Fenster dann weg.</summary>
    public bool IsCloseRequested
    {
        get { lock (gate) return released; }
    }

    public bool NeedsAnimation
    {
        get
        {
            lock (gate)
                return shown && active && !released && (presentWaiting || drawnRevision != frameRevision
                    || elapsedMilliseconds() - lastDrawMilliseconds >= KeepAliveMilliseconds);
        }
    }

    public bool CapturesPointer
    {
        get { lock (gate) return input.IsCaptured; }
    }

    public void Start() { }

    public bool CanPresent
    {
        get { lock (gate) return ReadyLocked(); }
    }

    // Present wartet nicht: gezeigt, aktiv und vor kurzem gezeichnet (sonst ist das Fenster verdeckt, minimiert oder die Textshell aktiv).
    // Nach dem Schließen ebenfalls false; Present liefert dann -EPIPE ohne zu warten, das Gerät meldet POLLHUP.
    private bool ReadyLocked() => Volatile.Read(ref userClosed) == 0 && !released && shown && active
        && elapsedMilliseconds() - lastDrawMilliseconds <= VisibleTimeoutMilliseconds;

    public long Present(uint[] pixels, int width, int height, bool wait, ILinuxAbort? abort)
    {
        bool show = false;
        uint[]? buffer;
        lock (gate)
        {
            if (Volatile.Read(ref userClosed) != 0 || released) return -32; // EPIPE
            if (!shown)
            {
                shown = true;
                show = true;
            }
        }

        // Erst nach dem ersten Bild sichtbar (Vertrag); außerhalb der Sperre, der Host nimmt seine eigene.
        if (show) host.RequestShow(this);
        lock (gate)
        {
            while (Volatile.Read(ref userClosed) == 0 && !released
                && (!active || elapsedMilliseconds() - lastDrawMilliseconds > VisibleTimeoutMilliseconds))
            {
                // SDL-K: ohne Warten fällt das Bild weg; das erste hat das Fenster oben schon zum Aufstellen angemeldet.
                if (!wait) return -11; // EAGAIN

                if (abort is not null && abort.IsAborted || abort is ILinuxSignalWake { SignalWaiting: true })
                {
                    presentWaiting = false;
                    return -4; // EINTR
                }

                presentWaiting = true;
                Monitor.Wait(gate, WaitSliceMilliseconds);
            }

            presentWaiting = false;
            if (Volatile.Read(ref userClosed) != 0 || released) return -32;
            buffer = spare;
            spare = null;
        }

        // #1034: Kopie (bei Full HD 8 MB) und Allokation außerhalb von gate. Hielt der Programmthread gate dabei und wurde mit einer
        // CPU mitten darin verdrängt, wartete der Desktop in Draw, bis der Klassenscheduler diesen Normal-Thread wieder an die Reihe
        // nahm, also hinter allen rechenbereiten Threads des Programms: Der Desktop stand dann Hunderte Millisekunden bis Sekunden.
        int count = width * height;
        if (buffer is null || buffer.Length < count) buffer = new uint[count];
        copyPixels(pixels, buffer, count);
        lock (gate)
        {
            // Nach dem Schließen gilt das Bild nicht mehr (wie vor der Kopie); der Puffer bleibt für nichts liegen.
            if (Volatile.Read(ref userClosed) != 0 || released)
            {
                spare = buffer;
                return -32;
            }

            spare = frame;
            frame = buffer;
            frameWidth = width;
            frameHeight = height;
            frameRevision++;
            return 0;
        }
    }

    /// <summary>#831 Paket 6: Fokus für die Zwischenablage, wie <see cref="CanPresent"/> (gezeigt, aktiv, Desktop sichtbar).</summary>
    public bool HasFocus
    {
        get { lock (gate) return ReadyLocked(); }
    }

    /// <summary>
    /// #831 Paket 6: merkt den Wunsch nur vor; der Desktopthread übernimmt ihn über <see cref="TakeFullscreenRequest"/>, damit der Fensterzustand
    /// nie vom Syscall-Thread aus geändert wird. Einschalten nur mit Fokus nach dem ersten Bild.
    /// </summary>
    public bool SetFullscreen(bool on)
    {
        lock (gate)
        {
            if (on && !ReadyLocked()) return false;
            fullscreenRequested = on;
            fullscreenPending = true;
            return true;
        }
    }

    /// <summary>Desktopthread: liefert einen offenen Vollbildwunsch einmal.</summary>
    internal bool TakeFullscreenRequest(out bool on)
    {
        lock (gate)
        {
            on = fullscreenRequested;
            if (!fullscreenPending) return false;
            fullscreenPending = false;
            return true;
        }
    }

    /// <summary>Desktopthread: das Vollbild hat sich geändert (auch durch ZehOS); meldet <c>ZEHOS_EV_FULLSCREEN</c> an das Programm.</summary>
    internal void FullscreenChanged(bool on)
    {
        // Außerhalb von gate (Reihenfolge Gerät vor Fenster), wie Forward.
        if (Volatile.Read(ref userClosed) == 0) sink.Event(ZehosDeviceProtocol.EventFullscreen, on ? 1 : 0, 0, 0);
    }

    public bool SetPointerCapture(bool on)
    {
        lock (gate)
        {
            if (on && !active) return false;
            input.SetCapture(on);
            return true;
        }
    }

    /// <summary>Das Programm gibt das Fenster frei (letztes close des Geräts); der Desktop schließt es bei der nächsten Aktualisierung.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            released = true;
            Monitor.PulseAll(gate);
        }
    }

    /// <summary>Der Desktop konnte das Fenster nicht aufstellen (kein Platz): für das Programm wie ein Schließen durch den Benutzer.</summary>
    public void Refuse() => CloseByUser();

    public void Handle(InputEvent value)
    {
        lock (gate) input.Handle(value);
        Forward();
    }

    public void Update(long milliseconds) => Forward();

    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool isActive)
    {
        bool becameReady;
        lock (gate)
        {
            bool wasReady = ReadyLocked();
            // Reset und Deaktivierung unter derselben Sperre: sonst könnte pointer_capture dazwischen noch einfangen.
            if (active && !isActive) input.Reset();
            active = isActive;
            lastDrawMilliseconds = elapsedMilliseconds();
            becameReady = !wasReady && ReadyLocked();
            Monitor.PulseAll(gate);
        }

        // SDL-K: nur beim Wechsel nach bereit, außerhalb der Sperre (Reihenfolge Gerät vor Fenster); weckt poll auf POLLOUT.
        if (becameReady) sink.PresentReady();

        surface.FillRectangle(x, y, width, height, unchecked((int)0xff000000));
        lock (gate)
        {
            // Eingabe wechselt hier auf das neue Bild: Bestätigung in derselben Reihenfolge wie die Ereignisse, also hinter allem, was noch
            // nach dem alten Bild abgebildet wurde (das Programm hat das neue Bild schon bei PRESENT abgegeben und kann sonst nicht trennen).
            if (frameWidth > 0 && (frameWidth != shownFrameWidth || frameHeight != shownFrameHeight))
            {
                while (input.TryRead(out AppInputEvent value)) drained.Add(value);
                drained.Add(new((AppInputEventType)FrameShownEvent, frameRevision & int.MaxValue, frameWidth, frameHeight));
                shownFrameWidth = frameWidth;
                shownFrameHeight = frameHeight;
            }

            input.SetViewport(width, height, frameWidth, frameHeight);
            var (targetWidth, targetHeight) = ImageFit.Fit(width, height, frameWidth, frameHeight);
            if (targetWidth > 0)
            {
                if (sourceColumns.Length != targetWidth || sourceRows.Length != targetHeight
                    || scaledFrameWidth != frameWidth || scaledFrameHeight != frameHeight)
                {
                    if (scaled.Length < targetWidth * targetHeight) scaled = new int[targetWidth * targetHeight];
                    sourceColumns = new int[targetWidth];
                    sourceRows = new int[targetHeight];
                    ImageFit.FillSourceIndices(sourceColumns, frameWidth);
                    ImageFit.FillSourceIndices(sourceRows, frameHeight);
                    scaledFrameWidth = frameWidth;
                    scaledFrameHeight = frameHeight;
                    drawnRevision = -1;
                }

                if (drawnRevision != frameRevision) Scale(targetWidth);
                drawnRevision = frameRevision;
                surface.DrawPixels(scaled, x + (width - targetWidth) / 2, y + (height - targetHeight) / 2, targetWidth, targetHeight);
            }
        }

        Forward();
    }

    // Nächster Nachbar; wiederholte Quellzeilen als ganze Zeile kopiert.
    private void Scale(int targetWidth)
    {
        for (int row = 0; row < sourceRows.Length; row++)
        {
            int target = row * targetWidth;
            if (row > 0 && sourceRows[row] == sourceRows[row - 1])
            {
                Array.Copy(scaled, target - targetWidth, scaled, target, targetWidth);
                continue;
            }

            int source = sourceRows[row] * frameWidth;
            for (int column = 0; column < targetWidth; column++)
                scaled[target + column] = unchecked((int)(0xff000000 | frame[source + sourceColumns[column]]));
        }
    }

    // Eingaben unter der Sperre abholen, außerhalb an das Gerät geben (Sperrreihenfolge in der Klassenbeschreibung).
    private void Forward()
    {
        if (Volatile.Read(ref userClosed) != 0)
        {
            drained.Clear();
            return;
        }

        lock (gate)
        {
            while (input.TryRead(out AppInputEvent value)) drained.Add(value);
            if (drained.Count == 0) return;
        }

        // drained kann schon vor dem Sperrbereich eine Bildbestätigung aus Draw enthalten (dieselbe Reihenfolge wie die Abbildung).
        // Nur der Desktopthread ruft Forward; drained gehört ihm zwischen den beiden Sperrbereichen.
        foreach (AppInputEvent value in drained) sink.Event((int)value.Type, value.Code, value.X, value.Y);
        drained.Clear();
    }

    public bool RequestClose()
    {
        CloseByUser();
        return true;
    }

    /// <summary>Der Desktop nimmt das Fenster weg (Schließen, Abmelden); kam das nicht vom Programm, gilt es als Schließen durch den Benutzer.</summary>
    public void Close()
    {
        bool byProgram;
        lock (gate)
        {
            byProgram = released;
            input.Reset();
        }

        if (!byProgram) CloseByUser();
    }

    private void CloseByUser()
    {
        if (Interlocked.Exchange(ref userClosed, 1) != 0) return;
        lock (gate) Monitor.PulseAll(gate);
        sink.Closed();
    }
}
