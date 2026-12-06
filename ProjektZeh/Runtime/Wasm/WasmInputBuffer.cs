using System;
using System.Collections.Generic;
using ProjektZeh.Input;

namespace ProjektZeh.Runtime.Wasm;

internal enum WasmInputEventType { KeyDown = 1, KeyUp, Text, PointerMove, PointerDown, PointerUp, Scroll, Reset, RelativeMove, Resize }
internal readonly record struct WasmInputEvent(WasmInputEventType Type, int Code = 0, int X = 0, int Y = 0);

/// <summary>Eingabe im Framekoordinatensystem; die Sitzung synchronisiert alle Zugriffe mit ihrer Sperre.</summary>
internal sealed class WasmInputBuffer
{
    private const int Capacity = 128;
    private const int LegacyCapacity = 64;
    private readonly WasmInputEvent[] events = new WasmInputEvent[Capacity];
    private readonly Queue<int> keys = new();
    private readonly HashSet<byte> held = new();
    private int head;
    private int count;
    private char highSurrogate;
    private const int MaximumImageWidth = 1920;
    private const int MaximumImageHeight = 1200;
    private int frameWidth;
    private int frameHeight;
    private int viewportWidth;
    private int viewportHeight;
    // Getrennt von der Warteschlange: Reset und Ueberlauf verwerfen die Groesse nie, mehrere Aenderungen ergeben eine Meldung.
    private bool resizePending;
    private int targetWidth;
    private int targetHeight;
    private long left;
    private long top;
    private bool captured;
    private bool hasPointer;
    private int lastX;
    private int lastY;

    /// <summary>Meldehook (Kernel setzt ihn auf die serielle Schnittstelle): Zeile, wenn ein Ueberlauf Tasten oder Text verwirft.</summary>
    internal static Action<string>? Report { get; set; }

    /// <summary>Eingefangener Zeiger: Bewegungen kommen nur noch relativ; Fokusverlust und Esc geben ihn frei.</summary>
    public bool IsCaptured => captured;

    public void SetCapture(bool enabled)
    {
        captured = enabled;
        hasPointer = false;
    }

    public void SetViewport(int width, int height, int imageWidth, int imageHeight)
    {
        // Groesser kann present nicht zeichnen; die App bleibt dann bei der Einpassung. Verglichen wird die begrenzte
        // Groesse, damit Aenderungen jenseits der Grenze keine gleichlautende Meldung ausloesen.
        int reportedWidth = Math.Min(width, MaximumImageWidth), reportedHeight = Math.Min(height, MaximumImageHeight);
        if (width > 0 && height > 0 && (reportedWidth != viewportWidth || reportedHeight != viewportHeight))
            (viewportWidth, viewportHeight, resizePending) = (reportedWidth, reportedHeight, true);
        if (imageWidth != frameWidth || imageHeight != frameHeight) Report?.Invoke("DBG frame " + imageWidth + "x" + imageHeight + " view " + width + "x" + height);
        frameWidth = imageWidth;
        frameHeight = imageHeight;
        (targetWidth, targetHeight) = WasmImageFit.Fit(width, height, imageWidth, imageHeight);
        left = ((long)width - targetWidth) / 2;
        top = ((long)height - targetHeight) / 2;
    }

    public void Handle(InputEvent value)
    {
        switch (value.Type)
        {
            case InputEventType.Reset:
                Reset();
                return;
            case InputEventType.KeyDown:
                // Esc bleibt fuer die App eine Taste, beendet aber immer das Einfangen.
                if (value.KeyCode == (byte)PhysicalKey.Escape) captured = false;
                // Nur gemeldete Druecke gelten als gehalten; ihr Loslassen wird nie verworfen, damit keine
                // Taste haengen bleibt. Die Warteschlange bleibt durch maximal 256 Tastencodes begrenzt.
                if (!value.IsRepeat && keys.Count < LegacyCapacity && held.Add(value.KeyCode))
                    keys.Enqueue(0x100 | value.KeyCode);
                Enqueue(new(WasmInputEventType.KeyDown, value.KeyCode));
                return;
            case InputEventType.KeyUp:
                if (!value.IsRepeat && held.Remove(value.KeyCode))
                    keys.Enqueue(value.KeyCode);
                Enqueue(new(WasmInputEventType.KeyUp, value.KeyCode));
                return;
            case InputEventType.Text:
                Text(value.Character);
                return;
        }

        if (captured && value.Type == InputEventType.PointerMove)
        {
            // PS/2-Deltas bleiben auch am Bildschirmrand erhalten; absolute Tablets verwenden Positionsdifferenzen.
            if (value.HasRawMotion)
            {
                int dx = (int)Math.Clamp((long)value.DeltaX + (hasPointer ? value.TabletDeltaX : 0), int.MinValue, int.MaxValue);
                int dy = (int)Math.Clamp((long)value.DeltaY + (hasPointer ? value.TabletDeltaY : 0), int.MinValue, int.MaxValue);
                if (dx != 0 || dy != 0) Enqueue(new(WasmInputEventType.RelativeMove, 0, dx, dy));
            }
            else if (hasPointer && (value.X != lastX || value.Y != lastY))
                Enqueue(new(WasmInputEventType.RelativeMove, 0, value.X - lastX, value.Y - lastY));
            (lastX, lastY, hasPointer) = (value.X, value.Y, true);
            return;
        }
        if (targetWidth == 0) return;
        long x = (long)value.X - left;
        long y = (long)value.Y - top;
        bool inside = x >= 0 && y >= 0 && x < targetWidth && y < targetHeight;
        // Erst begrenzen, dann abbilden: Positionen weit ausserhalb duerfen im long-Produkt nicht ueberlaufen.
        int pixelX = WasmImageFit.SourceIndex(Math.Clamp(x, 0, targetWidth - 1L), targetWidth, frameWidth);
        int pixelY = WasmImageFit.SourceIndex(Math.Clamp(y, 0, targetHeight - 1L), targetHeight, frameHeight);
        switch (value.Type)
        {
            case InputEventType.PointerMove:
                Enqueue(new(WasmInputEventType.PointerMove, 0, pixelX, pixelY));
                break;
            // Eingefangen zaehlt jeder Klick; der Zeiger steht nach dem Drehen oft im schwarzen Rand.
            case InputEventType.PointerDown when inside || captured:
                Enqueue(new(WasmInputEventType.PointerDown, (int)value.Button, pixelX, pixelY));
                break;
            case InputEventType.PointerUp:
                // Ein Loslassen ausserhalb des Bildes beendet weiterhin einen begonnenen Ziehvorgang.
                Enqueue(new(WasmInputEventType.PointerUp, (int)value.Button, pixelX, pixelY));
                break;
            case InputEventType.PointerScroll when inside:
                Enqueue(new(WasmInputEventType.Scroll, value.ScrollDelta, pixelX, pixelY));
                break;
        }
    }

    public void Reset()
    {
        foreach (byte code in held)
            keys.Enqueue(code);
        held.Clear();
        head = count = 0;
        highSurrogate = '\0';
        captured = false;
        Enqueue(new(WasmInputEventType.Reset));
    }

    public int PollKey() => keys.Count > 0 ? keys.Dequeue() : -1;

    public bool TryRead(out WasmInputEvent value)
    {
        if (resizePending)
        {
            resizePending = false;
            value = new(WasmInputEventType.Resize, 0, viewportWidth, viewportHeight);
            Report?.Invoke("DBG resize " + viewportWidth + "x" + viewportHeight + " frame " + frameWidth + "x" + frameHeight);
            return true;
        }
        if (count == 0) { value = default; return false; }
        value = events[head];
        head = (head + 1) % Capacity;
        count--;
        return true;
    }

    private void Text(char character)
    {
        if (highSurrogate != '\0')
        {
            char previous = highSurrogate;
            highSurrogate = '\0';
            if (char.IsLowSurrogate(character))
            {
                Enqueue(new(WasmInputEventType.Text, 0x10000 + ((previous - 0xd800) << 10) + character - 0xdc00));
                return;
            }
            Enqueue(new(WasmInputEventType.Text, 0xfffd));
        }
        if (char.IsHighSurrogate(character)) highSurrogate = character;
        else Enqueue(new(WasmInputEventType.Text, char.IsLowSurrogate(character) ? 0xfffd : character));
    }

    private void Enqueue(WasmInputEvent value)
    {
        int last = (head + count - 1 + Capacity) % Capacity;
        if (count > 0 && value.Type == WasmInputEventType.PointerMove && events[last].Type == value.Type)
        {
            events[last] = value;
            return;
        }
        // Aufeinanderfolgende relative Bewegungen addieren, damit eine volle Warteschlange keine Drehung verliert.
        if (count > 0 && value.Type == WasmInputEventType.RelativeMove && events[last].Type == value.Type)
        {
            events[last] = value with
            {
                X = (int)Math.Clamp((long)events[last].X + value.X, int.MinValue, int.MaxValue),
                Y = (int)Math.Clamp((long)events[last].Y + value.Y, int.MinValue, int.MaxValue)
            };
            return;
        }
        // Beim Laden einer Seite pollt NetSurf nur einmal je Durchlauf; Mausbewegungen zwischen den Tasten fuellen die
        // Warteschlange. Zuerst die aeltesten Bewegungen opfern (die Position steht auch in jedem Klick), damit Tasten
        // und Text den Ueberlauf mit Reset nicht verlieren.
        if (count == Capacity) DropOldestPointerMove();
        if (count == Capacity)
        {
            // Echter Verlust (selten): nur dann eine Zeile, Mausbewegungen werden nicht gemeldet.
            int lost = CountKeysAndText();
            if (lost > 0) Report?.Invoke("WASM input overflow: " + lost + " key/text events discarded");
            // Nach verlorenen Ereignissen darf die App keine Taste oder Maustaste als gehalten behalten.
            head = count = 0;
            events[count++] = new(WasmInputEventType.Reset);
        }
        events[(head + count) % Capacity] = value;
        count++;
    }

    private int CountKeysAndText()
    {
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            var type = events[(head + i) % Capacity].Type;
            if (type == WasmInputEventType.KeyDown || type == WasmInputEventType.KeyUp || type == WasmInputEventType.Text) n++;
        }
        return n;
    }

    private void DropOldestPointerMove()
    {
        for (int index = 0; index < count; index++)
        {
            if (events[(head + index) % Capacity].Type != WasmInputEventType.PointerMove) continue;
            for (int next = index + 1; next < count; next++)
                events[(head + next - 1) % Capacity] = events[(head + next) % Capacity];
            count--;
            return;
        }
    }
}
