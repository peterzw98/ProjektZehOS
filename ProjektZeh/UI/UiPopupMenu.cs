using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>
/// Kontextmenue, das sein Besitzer ueber allem anderen zeichnet (Bedienbarkeit G2, aus dem Desktop herausgeloest).
/// Der Besitzer leitet Eingaben zuerst hierher und zeichnet nach Open, Close und Handle neu.
/// </summary>
internal sealed class UiPopupMenu(UiPainter painter)
{
    private const int MinimumWidth = 200;
    private const int Padding = 4;
    private (string Label, Action Run)[] items = [];
    private int selected;

    public bool IsOpen { get; private set; }
    public UiRect Bounds { get; private set; }

    private int RowHeight => painter.GlyphHeight + 20;

    /// <summary>Oeffnet bei (x, y), in area hineingeschoben. Breite max(200, laengste Beschriftung * GlyphWidth + 40), Zeile GlyphHeight + 20, Rand 4.</summary>
    public void Open((string Label, Action Run)[] items, int x, int y, UiRect area)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Length == 0) throw new ArgumentException("Ein Menue braucht mindestens einen Eintrag.", nameof(items));
        var (width, height) = Measure(items);
        // Ragt das Menue ueber area hinaus, gewinnt die linke bzw. obere Kante.
        Bounds = new(Math.Clamp(x, area.X, Math.Max(area.X, area.X + area.Width - width)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - height)), width, height);
        this.items = items;
        selected = 0;
        IsOpen = true;
    }

    /// <summary>Groesse, die Open fuer diese Eintraege verwendet (zum Ausrichten ueber einem Knopf).</summary>
    public (int Width, int Height) Measure((string Label, Action Run)[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int longest = 0;
        foreach (var item in items) longest = Math.Max(longest, item.Label.Length);
        return (Math.Max(MinimumWidth, longest * painter.GlyphWidth + 40), items.Length * RowHeight + 2 * Padding);
    }

    /// <summary>true, wenn das Menue offen war.</summary>
    public bool Close()
    {
        if (!IsOpen) return false;
        IsOpen = false;
        items = [];
        return true;
    }

    /// <summary>Hoch/Runter waehlt, Enter (ohne Wiederholung) fuehrt aus, Linksklick auf eine Zeile fuehrt aus, jeder andere Klick
    /// (auch ein Rechtsklick innerhalb) schliesst, Esc schliesst. Solange IsOpen gilt, liefert Handle fuer jedes Ereignis true
    /// (auch Text, PointerMove, KeyUp). Der Besitzer zeichnet nach Open, Close und Handle neu.</summary>
    public bool Handle(InputEvent value)
    {
        if (!IsOpen) return false;
        if (value.Type == InputEventType.KeyDown)
        {
            if (value.KeyCode == (byte)PhysicalKey.Up) selected = (selected + items.Length - 1) % items.Length;
            else if (value.KeyCode == (byte)PhysicalKey.Down) selected = (selected + 1) % items.Length;
            // Nur Enter: Leertaste liefert danach noch ein Textzeichen, das etwa nach dem Abmelden im Anmeldefeld landen wuerde.
            else if (value.KeyCode == (byte)PhysicalKey.Enter && !value.IsRepeat) Run(selected);
            else if (value.KeyCode == (byte)PhysicalKey.Escape) Close();
            return true;
        }
        if (value.Type != InputEventType.PointerDown) return true;
        if (value.Button == PointerButtons.Left && Bounds.Contains(value.X, value.Y))
        {
            // Der 4-px-Rand oben gehoert zu keiner Zeile; ohne Pruefung rundete die Division ihn auf Zeile 0.
            int offset = value.Y - Bounds.Y - Padding;
            if (offset >= 0 && offset / RowHeight < items.Length) Run(offset / RowHeight);
            return true;
        }
        Close();
        return true;
    }

    public void Draw(PixelSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (!IsOpen) return;
        var b = Bounds;
        UiPainter.RoundRect(surface, b.X + 3, b.Y + 6, b.Width, b.Height, 10, unchecked((int)0xff0c0f14));
        UiPainter.RoundFrame(surface, b.X, b.Y, b.Width, b.Height, 10, 1, UiPainter.Border, UiPainter.Background);
        for (int index = 0; index < items.Length; index++)
        {
            int rowTop = b.Y + Padding + index * RowHeight;
            if (index == selected) UiPainter.RoundRect(surface, b.X + 4, rowTop, b.Width - 8, RowHeight, 6, UiPainter.Selection);
            painter.Text(surface, items[index].Label, b.X + 16, rowTop + (RowHeight - painter.GlyphHeight) / 2, b.Width - 32);
        }
    }

    // Erst schliessen, dann ausfuehren: Die Aktion darf ein neues Menue oeffnen oder den Besitzer umbauen.
    private void Run(int index)
    {
        var action = items[index].Run;
        Close();
        action();
    }
}
