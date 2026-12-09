using System;
using System.Collections.Generic;
using ProjektZeh.Apps.Native;
using ProjektZeh.Input;

namespace ProjektZeh.Graphics;

internal sealed class WindowManager
{
    private readonly List<Window> windows = [];
    private readonly List<Window> zOrder = [];
    private int width;
    private int height;
    // Volle Bildschirmhöhe einschließlich der Taskleiste; nur das Vollbild nutzt sie.
    private int screenHeight;
    private Window? moving;
    private Window? pointerCapture;
    private Window? nativeAltOwner;
    private PointerButtons capturedButtons;
    private int edges;
    private int startX;
    private int startY;
    private (int X, int Y, int Width, int Height) initial;
    // Von ToggleShowDesktop minimierte Fenster in Z-Reihenfolge; verfaellt beim Oeffnen, Aktivieren, Schliessen und Arbeitsflaechenwechsel.
    private List<Window>? shownBeforeDesktop;

    public const int WorkspaceCount = 4;
    public Window? ActiveWindow { get; private set; }
    public int Count => windows.Count;
    /// <summary>Sichtbarer virtueller Desktop; Fenster anderer Desktops bleiben geoeffnet, werden aber nicht gezeichnet.</summary>
    public int CurrentWorkspace { get; private set; }
    public bool HasPointerCapture => moving != null || pointerCapture != null || AppCapture != null;
    public bool HasAppPointerCapture => AppCapture != null;
    public bool HasNativeAlt => nativeAltOwner != null && nativeAltOwner == ActiveWindow;
    /// <summary>
    /// #831 Paket 6: Fenster im Vollbild (höchstens eines). Es ist immer das aktive, sichtbare Fenster; jeder Wechsel des aktiven Fensters,
    /// Schließen, Minimieren und ein Auflösungswechsel beenden das Vollbild.
    /// </summary>
    public Window? FullscreenWindow { get; private set; }

    // Eine App mit eingefangenem Zeiger bekommt jede Bewegung und jeden Klick, auch ausserhalb ihres Inhalts.
    private Window? AppCapture => ActiveWindow is { } window && IsShown(window) && window.Application.CapturesPointer ? window : null;
    public Window GetWindow(int index) => windows[index];

    public void RequestClose(Window window)
    {
        if (!windows.Contains(window)) return;
        Reset();
        window.IsMinimized = false;
        Activate(window);
        if (window.Application.RequestClose()) CloseWindow(window);
        // Nur eine offene Rueckfrage erfordert den Wechsel zum Desktop des betroffenen Fensters.
        else CurrentWorkspace = window.Workspace;
    }

    /// <summary>
    /// Sucht vom vordersten Fenster nach hinten das erste mit HasUnsavedWork und ruft dafür RequestClose(Window)
    /// (holt nach vorn, stellt wieder her, wechselt die Arbeitsfläche, zeigt die Rückfrage der App); dann false.
    /// Gibt es keines: true, und kein Fenster wird gefragt oder geschlossen. Andere Fenster werden nie gefragt, weil
    /// RequestClose bei nativen Programmen das Schließen schon meldet (Bedienbarkeit GE6).
    /// </summary>
    public bool RequestCloseAll()
    {
        // Vom vordersten Fenster nach hinten, über alle Arbeitsflächen, auch minimierte Fenster.
        for (int index = zOrder.Count - 1; index >= 0; index--)
        {
            Window window = zOrder[index];
            if (!window.Application.HasUnsavedWork) continue;
            RequestClose(window);
            return false;
        }
        return true;
    }

    public void Resize(int width, int height, int screenHeight = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 800);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 544);
        if (screenHeight == 0) screenHeight = height;
        ArgumentOutOfRangeException.ThrowIfLessThan(screenHeight, height);
        // Das Vollbild endet vor der neuen Größe; sonst bekäme die App zweimal hintereinander eine Größe.
        ExitFullscreen();
        Reset();
        this.width = width;
        this.height = height;
        this.screenHeight = screenHeight;
        foreach (Window window in windows)
        {
            // Zuerst die gemerkte Groesse anpassen: ein angedocktes Fenster, dessen Mindestbreite nicht mehr in die Haelfte passt, kehrt dorthin zurueck.
            var saved = window.RestoreBounds;
            int savedWidth = Math.Min(saved.Width, width), savedHeight = Math.Min(saved.Height, height);
            window.RestoreBounds = (Math.Clamp(saved.X, 0, width - savedWidth), Math.Clamp(saved.Y, 0, height - savedHeight), savedWidth, savedHeight);
            if (window.IsMaximized)
                (window.X, window.Y, window.Width, window.Height) = (0, 0, width, height);
            else if (window.Snap != SnapZone.None && !PlaceSnapped(window, window.Snap))
            {
                (window.X, window.Y, window.Width, window.Height) = window.RestoreBounds;
                window.Snap = SnapZone.None;
            }
            else if (window.Snap == SnapZone.None)
            {
                window.Width = Math.Min(window.Width, width);
                window.Height = Math.Min(window.Height, height);
                window.X = Math.Clamp(window.X, 0, width - window.Width);
                window.Y = Math.Clamp(window.Y, 0, height - window.Height);
            }
            window.Application.Resize(window.ContentWidth, window.ContentHeight);
        }
    }

    /// <param name="screenHeight">Volle Bildschirmhöhe für das Vollbild; 0 heißt gleich <paramref name="height"/> (keine Taskleiste).</param>
    public WindowManager(int width, int height, int screenHeight = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 96);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 64);
        if (screenHeight == 0) screenHeight = height;
        ArgumentOutOfRangeException.ThrowIfLessThan(screenHeight, height);
        this.width = width;
        this.height = height;
        this.screenHeight = screenHeight;
    }

    /// <summary>
    /// Schaltet das Vollbild für das aktive, sichtbare Fenster ein. Liefert <see langword="false"/>, wenn das Fenster dafür nicht in Frage kommt.
    /// </summary>
    public bool EnterFullscreen(Window window)
    {
        if (window != ActiveWindow || !IsShown(window)) return false;
        if (FullscreenWindow == window) return true;
        Reset();
        window.FullscreenSize = (width, screenHeight);
        FullscreenWindow = window;
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
        if (window.Application is NativeWindowApp native) native.FullscreenChanged(true);
        return true;
    }

    /// <summary>Beendet das Vollbild; das Fenster steht danach wieder in seinem alten Rahmen.</summary>
    public void ExitFullscreen()
    {
        if (FullscreenWindow is not { } window) return;
        FullscreenWindow = null;
        window.FullscreenSize = null;
        // Laufende Ziehvorgänge beziehen sich auf die Vollbildkoordinaten.
        Reset();
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
        if (window.Application is NativeWindowApp native) native.FullscreenChanged(false);
    }

    public void Add(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (windows.Contains(window)) throw new ArgumentException("Fenster ist bereits geoeffnet.", nameof(window));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(window.Width, width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(window.Height, height);
        window.X = Math.Clamp(window.X, 0, width - window.Width);
        window.Y = Math.Clamp(window.Y, 0, height - window.Height);
        window.Application.Start();
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
        window.Workspace = CurrentWorkspace;
        windows.Add(window);
        Activate(window);
    }

    public void ToggleTask(Window window)
    {
        if (!windows.Contains(window)) return;
        Reset();
        // Ein Fenster eines anderen Desktops wird wie unter Windows durch Wechsel dorthin aktiviert.
        if (window.Workspace != CurrentWorkspace) CurrentWorkspace = window.Workspace;
        else if (window == ActiveWindow) { Minimize(window); return; }
        window.IsMinimized = false;
        Activate(window);
    }

    public int CountOn(int workspace)
    {
        int count = 0;
        foreach (Window window in windows) if (window.Workspace == workspace) count++;
        return count;
    }

    public void SwitchWorkspace(int workspace)
    {
        if (workspace is < 0 or >= WorkspaceCount || workspace == CurrentWorkspace) return;
        Reset();
        shownBeforeDesktop = null;
        CurrentWorkspace = workspace;
        Activate(TopVisible());
    }

    /// <summary>Verschiebt das aktive Fenster auf einen anderen Desktop und folgt ihm dorthin.</summary>
    public void MoveActiveToWorkspace(int workspace)
    {
        if (ActiveWindow is not { } window || workspace is < 0 or >= WorkspaceCount || workspace == CurrentWorkspace) return;
        Reset();
        window.Workspace = workspace;
        CurrentWorkspace = workspace;
        Activate(window);
    }

    private bool IsShown(Window window) => !window.IsMinimized && window.Workspace == CurrentWorkspace;

    /// <summary>Alt+Tab: wechselt nur zwischen Fenstern des aktuellen Desktops.</summary>
    public void Cycle(bool backwards = false)
    {
        var current = new List<Window>();
        foreach (Window window in windows) if (window.Workspace == CurrentWorkspace) current.Add(window);
        if (current.Count == 0) return;
        int index = current.IndexOf(ActiveWindow!);
        if (index < 0) index = backwards ? 0 : -1;
        index = (index + (backwards ? current.Count - 1 : 1)) % current.Count;
        Reset();
        current[index].IsMinimized = false;
        Activate(current[index]);
    }

    public void HandleNativeAlt(InputEvent value)
    {
        if (value.Type == InputEventType.KeyUp)
        {
            if (nativeAltOwner is { } owner)
            {
                nativeAltOwner = null;
                owner.Application.Handle(value);
            }
        }
        else if (!value.IsRepeat && ActiveWindow is { Application: NativeWindowApp } window)
        {
            nativeAltOwner = window;
            window.Application.Handle(value);
        }
    }

    private void ResetInput(Window window)
    {
        window.Application.Handle(new(InputEventType.Reset));
        if (nativeAltOwner == window)
        {
            nativeAltOwner = null;
            // Ein Fensterwechsel kann vor dem physischen Loslassen kommen.
            window.Application.Handle(new(InputEventType.KeyUp, (byte)PhysicalKey.Alt));
        }
    }

    public void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset) { Reset(); return; }
        if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp or InputEventType.Text)
        {
            ActiveWindow?.Application.Handle(value);
            return;
        }
        if (FullscreenWindow is { } full)
        {
            // Ohne Titel und Rand: jeder Zeiger geht an den Inhalt, der bei (0, 0) beginnt.
            Deliver(full, value);
            return;
        }
        if (moving != null)
        {
            // Angedockt wird erst beim ersten echten Ziehen geloest; ein Klick auf die Titelleiste aendert nichts.
            if (value.Type is InputEventType.PointerMove or InputEventType.PointerUp && edges == 0 && moving.Snap != SnapZone.None &&
                (value.X != startX || value.Y != startY))
            {
                Unsnap(moving, startX);
                initial = (moving.X, moving.Y, moving.Width, moving.Height);
            }
            if (value.Type is InputEventType.PointerMove or InputEventType.PointerUp) Move(value.X, value.Y);
            if (value.Type == InputEventType.PointerUp && value.Button == PointerButtons.Left)
            {
                Window dropped = moving;
                bool moved = edges == 0;
                moving = null;
                // Andocken entscheidet der Zeiger, nicht das Fenster: Move klemmt das Fenster in den Bereich, der Zeiger erreicht den Rand.
                if (moved && value.X <= 0) SnapWindow(dropped, SnapZone.Left);
                else if (moved && value.X >= width - 1) SnapWindow(dropped, SnapZone.Right);
                else if (moved && value.Y <= 0 && !dropped.IsMaximized) ToggleMaximize(dropped);
            }
            return;
        }
        if (pointerCapture != null)
        {
            Deliver(pointerCapture, value);
            if (value.Type == InputEventType.PointerDown) capturedButtons |= value.Button;
            if (value.Type == InputEventType.PointerUp)
            {
                capturedButtons &= ~value.Button;
                if (capturedButtons == PointerButtons.None) pointerCapture = null;
            }
            return;
        }
        if (AppCapture is { } grab)
        {
            Deliver(grab, value);
            return;
        }
        Window? hit = HitTest(value.X, value.Y);
        if (value.Type == InputEventType.PointerDown)
        {
            Activate(hit);
            if (hit == null) return;
            if (value.Button == PointerButtons.Left)
            {
                if (hit.ContainsClose(value.X, value.Y))
                {
                    Reset();
                    if (hit.Application.RequestClose()) CloseWindow(hit);
                    return;
                }
                if (hit.ContainsMinimize(value.X, value.Y)) { Minimize(hit); return; }
                if (hit.ContainsMaximize(value.X, value.Y)) { ToggleMaximize(hit); return; }
                edges = hit.IsMaximized ? 0 :
                    (value.X < hit.X + 5 ? 1 : 0) | (value.X >= hit.X + hit.Width - 5 ? 2 : 0) |
                    (value.Y < hit.Y + 4 ? 4 : 0) | (value.Y >= hit.Y + hit.Height - 5 ? 8 : 0);
                if (edges != 0 || (!hit.IsMaximized && value.Y < hit.ContentY))
                {
                    moving = hit;
                    startX = value.X;
                    startY = value.Y;
                    initial = (hit.X, hit.Y, hit.Width, hit.Height);
                    ResetInput(hit);
                    return;
                }
            }
            if (hit.ContainsContent(value.X, value.Y))
            {
                pointerCapture = hit;
                capturedButtons = value.Button;
            }
        }
        if (hit?.ContainsContent(value.X, value.Y) == true) Deliver(hit, value);
    }

    private void Move(int x, int y)
    {
        Window window = moving!;
        long dx = (long)x - startX;
        long dy = (long)y - startY;
        if (edges == 0)
        {
            window.X = (int)Math.Clamp(initial.X + dx, 0, width - window.Width);
            window.Y = (int)Math.Clamp(initial.Y + dy, 0, height - window.Height);
            return;
        }
        int right = initial.X + initial.Width;
        int bottom = initial.Y + initial.Height;
        int left = initial.X;
        int top = initial.Y;
        if ((edges & 1) != 0) left = (int)Math.Clamp(initial.X + dx, 0, right - window.MinimumWidth);
        if ((edges & 2) != 0) right = (int)Math.Clamp(right + dx, left + window.MinimumWidth, width);
        if ((edges & 4) != 0) top = (int)Math.Clamp(initial.Y + dy, 0, bottom - window.MinimumHeight);
        if ((edges & 8) != 0) bottom = (int)Math.Clamp(bottom + dy, top + window.MinimumHeight, height);
        // Die Haelfte ist nach einer Groessenaenderung von Hand nicht mehr die Haelfte; RestoreBounds bleibt die Groesse vor dem Andocken.
        window.Snap = SnapZone.None;
        window.X = left;
        window.Y = top;
        window.Width = right - left;
        window.Height = bottom - top;
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
    }

    public void Minimize(Window window)
    {
        Reset();
        window.IsMinimized = true;
        Activate(TopVisible());
    }

    /// <summary>
    /// Legt das Fenster auf die linke oder rechte Haelfte des Bereichs; None stellt RestoreBounds wieder her. Merkt RestoreBounds nur,
    /// wenn das Fenster weder angedockt noch maximiert ist. Kein Andocken im Vollbild oder wenn die halbe Breite unter MinimumWidth liegt
    /// (dann false).
    /// </summary>
    public bool SnapWindow(Window window, SnapZone zone)
    {
        if (!windows.Contains(window) || window.IsFullscreen) return false;
        if (zone == SnapZone.None)
        {
            if (window.Snap == SnapZone.None) return false;
            Reset();
            (window.X, window.Y, window.Width, window.Height) = window.RestoreBounds;
            window.Snap = SnapZone.None;
        }
        else
        {
            var bounds = (window.X, window.Y, window.Width, window.Height);
            if (!PlaceSnapped(window, zone)) return false;
            Reset();
            if (window.Snap == SnapZone.None && !window.IsMaximized) window.RestoreBounds = bounds;
            window.IsMaximized = false;
            window.Snap = zone;
        }
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
        return true;
    }

    // Setzt nur den Rahmen; false (unveraendert), wenn die Mindestbreite nicht in die Haelfte passt (Bedienbarkeit DE9).
    private bool PlaceSnapped(Window window, SnapZone zone)
    {
        int half = width / 2;
        if (half < window.MinimumWidth || height < window.MinimumHeight) return false;
        (window.X, window.Y, window.Width, window.Height) = (zone == SnapZone.Left ? 0 : width - half, 0, half, height);
        return true;
    }

    // Greifen an der Titelleiste: Groesse vor dem Andocken, der Zeiger bleibt an derselben relativen Stelle der Titelleiste.
    private void Unsnap(Window window, int pointerX)
    {
        var saved = window.RestoreBounds;
        long offset = (long)(pointerX - window.X) * saved.Width / window.Width;
        (window.X, window.Width, window.Height) = ((int)Math.Clamp(pointerX - offset, 0, width - saved.Width), saved.Width, saved.Height);
        window.Snap = SnapZone.None;
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
    }

    /// <summary>
    /// Minimiert alle sichtbaren Fenster der aktuellen Arbeitsflaeche und merkt sie; ein zweiter Aufruf stellt genau diese wieder her,
    /// solange seither kein Fenster geoeffnet, aktiviert oder geschlossen wurde.
    /// </summary>
    public void ToggleShowDesktop()
    {
        Reset();
        if (shownBeforeDesktop is { } shown)
        {
            shownBeforeDesktop = null;
            // In alter Z-Reihenfolge aktivieren: das zuvor oberste Fenster ist danach wieder oben und aktiv.
            foreach (Window window in shown)
            {
                window.IsMinimized = false;
                Activate(window);
            }
            return;
        }
        var visible = new List<Window>();
        foreach (Window window in zOrder) if (IsShown(window)) visible.Add(window);
        if (visible.Count == 0) return;
        foreach (Window window in visible) window.IsMinimized = true;
        Activate(null);
        shownBeforeDesktop = visible;
    }

    public void ToggleMaximize(Window window)
    {
        Reset();
        if (window.IsMaximized)
            (window.X, window.Y, window.Width, window.Height) = window.RestoreBounds;
        else
        {
            // Ein angedocktes Fenster hat seine Groesse vor dem Andocken schon gemerkt.
            if (window.Snap == SnapZone.None) window.RestoreBounds = (window.X, window.Y, window.Width, window.Height);
            window.Snap = SnapZone.None;
            (window.X, window.Y, window.Width, window.Height) = (0, 0, width, height);
        }
        window.IsMaximized = !window.IsMaximized;
        window.Application.Resize(window.ContentWidth, window.ContentHeight);
    }

    public void Update(long milliseconds)
    {
        for (int index = windows.Count - 1; index >= 0; index--)
        {
            Window window = windows[index];
            window.Application.Update(milliseconds);
            if (window.Application.IsCloseRequested) { CloseWindow(window); continue; }
            if (window.Application is NativeWindowApp native && native.TakeFullscreenRequest(out bool on))
            {
                if (!on) { if (FullscreenWindow == window) ExitFullscreen(); }
                // Abgelehnt (Fenster inzwischen nicht mehr aktiv): das Programm erfährt, dass es nicht im Vollbild ist.
                else if (!EnterFullscreen(window)) native.FullscreenChanged(false);
            }
        }
    }

    private void CloseWindow(Window window)
    {
        if (moving == window) moving = null;
        if (pointerCapture == window) { pointerCapture = null; capturedButtons = PointerButtons.None; }
        if (FullscreenWindow == window)
        {
            // Ohne Ereignis und Größenwechsel: die App wird gleich geschlossen.
            FullscreenWindow = null;
            window.FullscreenSize = null;
        }
        shownBeforeDesktop = null;
        ResetInput(window);
        window.Application.Close();
        windows.Remove(window);
        zOrder.Remove(window);
        if (ActiveWindow == window) Activate(TopVisible());
    }

    public void CloseAll()
    {
        while (windows.Count > 0) CloseWindow(windows[^1]);
        // Eine neue Sitzung beginnt wieder auf dem ersten Desktop.
        CurrentWorkspace = 0;
    }

    public void Reset()
    {
        moving = null;
        pointerCapture = null;
        capturedButtons = PointerButtons.None;
        foreach (Window window in windows) ResetInput(window);
    }

    public void Render(PixelSurface surface, byte[] font, int glyphWidth, int glyphHeight, bool applicationsActive = true)
    {
        if (FullscreenWindow is { } full)
        {
            // Deckt den ganzen Bildschirm; andere Fenster würden nur überzeichnet.
            full.Render(surface, font, glyphWidth, glyphHeight, applicationsActive);
            return;
        }
        foreach (Window window in zOrder)
            if (IsShown(window)) window.Render(surface, font, glyphWidth, glyphHeight, applicationsActive && window == ActiveWindow);
    }

    private void Activate(Window? window)
    {
        if (FullscreenWindow != null && FullscreenWindow != window) ExitFullscreen();
        if (ActiveWindow is { } previous && previous != window) ResetInput(previous);
        ActiveWindow = window;
        if (window == null) return;
        shownBeforeDesktop = null;
        zOrder.Remove(window);
        zOrder.Add(window);
    }

    private Window? TopVisible()
    {
        for (int index = zOrder.Count - 1; index >= 0; index--)
            if (IsShown(zOrder[index])) return zOrder[index];
        return null;
    }

    /// <summary>Oberstes sichtbares Fenster an einer Position, <see langword="null"/> fuer freie Desktopflaeche.</summary>
    public Window? HitTest(int x, int y)
    {
        for (int index = zOrder.Count - 1; index >= 0; index--)
            if (IsShown(zOrder[index]) && zOrder[index].Contains(x, y)) return zOrder[index];
        return null;
    }

    private static void Deliver(Window window, InputEvent value) =>
        window.Application.Handle(value with { X = value.X - window.ContentX, Y = value.Y - window.ContentY });
}
