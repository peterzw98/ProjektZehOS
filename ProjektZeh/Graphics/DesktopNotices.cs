using System;
using System.Collections.Generic;
using ProjektZeh.SystemServices;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Eine Meldung zur Zeit unten rechts, Verlauf hinter der Uhr (Bedienbarkeit D7).</summary>
internal sealed class DesktopNotices
{
    public const int ShowMilliseconds = 5000, MaximumQueued = 8, MaximumHistory = 10, MaximumLength = 120;
    private const int BoxWidth = 360, Margin = 16, Pad = 12;
    private readonly UiPainter painter;
    private readonly Func<DateTime> getUtcNow;
    private readonly Queue<(string Text, bool Error)> queue = new();
    private readonly List<(string Time, string Text)> history = [];
    private (string Text, bool Error)? current;
    private long shownAt = -1;
    private bool changed, historyOpen;
    private string? last;

    public DesktopNotices(UiPainter painter, Func<DateTime> getUtcNow)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(getUtcNow);
        this.painter = painter;
        this.getUtcNow = getUtcNow;
    }

    /// <summary>Kuerzt auf MaximumLength; gleiche Meldung direkt hintereinander nur einmal.</summary>
    public void Add(string text, bool error)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaximumLength) text = text[..(MaximumLength - 3)] + "...";
        if (text.Length == 0 || text == last) return;
        last = text;
        var local = LocalTime.FromUtc(getUtcNow()).Time;
        history.Insert(0, ($"{local.Hour:00}:{local.Minute:00}", text));
        if (history.Count > MaximumHistory) history.RemoveAt(history.Count - 1);
        if (current == null) { current = (text, error); shownAt = -1; changed = true; return; }
        if (queue.Count >= MaximumQueued) queue.Dequeue();
        queue.Enqueue((text, error));
    }

    /// <summary>true bei Wechsel der Anzeige.</summary>
    public bool Update(long milliseconds)
    {
        bool result = changed;
        changed = false;
        if (current != null)
        {
            if (shownAt < 0) shownAt = milliseconds;
            else if (milliseconds - shownAt >= ShowMilliseconds) { current = null; last = null; result = true; } // Dedupe gilt nur, solange die Meldung steht
        }
        if (current == null && queue.Count > 0)
        {
            current = queue.Dequeue();
            shownAt = milliseconds;
            result = true;
        }
        return result;
    }

    public bool IsHistoryOpen => historyOpen;

    /// <summary>Fuer Tests: Text der angezeigten Meldung.</summary>
    internal string? Current => current?.Text;

    /// <summary>Fuer Tests: Verlauf, neueste zuerst.</summary>
    internal IReadOnlyList<(string Time, string Text)> History => history;

    public void ToggleHistory() => historyOpen = !historyOpen;

    public bool CloseHistory()
    {
        bool was = historyOpen;
        historyOpen = false;
        return was;
    }

    /// <summary>Bei Sitzungswechsel.</summary>
    public void Clear()
    {
        queue.Clear();
        history.Clear();
        current = null;
        last = null;
        historyOpen = false;
        shownAt = -1;
        changed = false;
    }

    /// <summary>Meldung 360 x (Zeilen + 24); Verlauf als Liste ueber der Uhr.</summary>
    public void Draw(PixelSurface surface, int width, int height, UiRect clock)
    {
        ArgumentNullException.ThrowIfNull(surface);
        int left = Math.Max(0, width - BoxWidth - Margin), bottom = clock.Y - 8, perLine = (BoxWidth - 2 * Pad) / painter.GlyphWidth;
        if (historyOpen)
        {
            int rowHeight = painter.GlyphHeight + 6, rows = Math.Max(1, history.Count), boxHeight = rows * rowHeight + 2 * Pad;
            int top = Math.Max(0, bottom - boxHeight);
            UiPainter.RoundFrame(surface, left, top, BoxWidth, boxHeight, 10, 1, UiPainter.Border, UiPainter.Background);
            if (history.Count == 0) painter.Text(surface, "Keine Meldungen", left + Pad, top + Pad, BoxWidth - 2 * Pad, UiPainter.Muted);
            for (int index = 0; index < history.Count; index++)
            {
                var (time, text) = history[index];
                int y = top + Pad + index * rowHeight;
                painter.Text(surface, time, left + Pad, y, 6 * painter.GlyphWidth, UiPainter.Muted);
                painter.Text(surface, text, left + Pad + 6 * painter.GlyphWidth, y, BoxWidth - 2 * Pad - 6 * painter.GlyphWidth);
            }
            bottom = top - 8;
        }
        if (current is not { } notice) return;
        var lines = Lines(notice.Text, perLine);
        int height2 = lines.Count * painter.GlyphHeight + 24;
        int noticeTop = Math.Max(0, bottom - height2);
        UiPainter.RoundFrame(surface, left, noticeTop, BoxWidth, height2, 10, 1, notice.Error ? UiPainter.Danger : UiPainter.Border, UiPainter.Background);
        for (int line = 0; line < lines.Count; line++)
            painter.Text(surface, lines[line], left + Pad, noticeTop + Pad + line * painter.GlyphHeight, BoxWidth - 2 * Pad);
    }

    /// <summary>Bricht an Leerzeichen um; ein Wort laenger als eine Zeile wird hart geteilt.</summary>
    internal static List<string> Lines(string text, int perLine)
    {
        perLine = Math.Max(1, perLine);
        var result = new List<string>();
        string rest = text;
        while (rest.Length > perLine)
        {
            int cut = rest.LastIndexOf(' ', perLine);
            if (cut <= 0) cut = perLine;
            result.Add(rest[..cut]);
            rest = rest[cut..].TrimStart();
        }
        result.Add(rest);
        return result;
    }
}
