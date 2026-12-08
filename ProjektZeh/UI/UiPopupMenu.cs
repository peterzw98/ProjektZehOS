using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>
/// Kontextmenue, das sein Besitzer ueber allem anderen zeichnet (Vertrag Bedienbarkeit G0, Verhalten in G2).
/// Huelle: Open oeffnet noch nichts, Handle verbraucht nichts und Draw zeichnet nichts; nur Measure rechnet schon,
/// weil die Masse im Vertrag festliegen und dem Popup des Desktops entsprechen.
/// </summary>
internal sealed class UiPopupMenu(UiPainter painter)
{
    private const int MinimumWidth = 200;
    private const int Padding = 4;

    public bool IsOpen { get; private set; }
    public UiRect Bounds { get; private set; }

    // Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; G2 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
    /// <summary>Oeffnet bei (x, y), in area hineingeschoben. Breite max(200, laengste Beschriftung * GlyphWidth + 40), Zeile GlyphHeight + 20, Rand 4.</summary>
    public void Open((string Label, Action Run)[] items, int x, int y, UiRect area) => ArgumentNullException.ThrowIfNull(items);
#pragma warning restore CA1822

    /// <summary>Groesse, die Open fuer diese Eintraege verwendet (zum Ausrichten ueber einem Knopf).</summary>
    public (int Width, int Height) Measure((string Label, Action Run)[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int longest = 0;
        foreach (var item in items) longest = Math.Max(longest, item.Label.Length);
        return (Math.Max(MinimumWidth, longest * painter.GlyphWidth + 40), items.Length * (painter.GlyphHeight + 20) + 2 * Padding);
    }

    /// <summary>true, wenn das Menue offen war.</summary>
    public bool Close()
    {
        bool wasOpen = IsOpen;
        IsOpen = false;
        return wasOpen;
    }

    /// <summary>Hoch/Runter waehlt, Enter (ohne Wiederholung) fuehrt aus, Linksklick auf eine Zeile fuehrt aus, jeder andere Klick
    /// (auch ein Rechtsklick innerhalb) schliesst, Esc schliesst. Solange IsOpen gilt, liefert Handle fuer jedes Ereignis true
    /// (auch Text, PointerMove, KeyUp). Der Besitzer zeichnet nach Open, Close und Handle neu.</summary>
    public bool Handle(InputEvent value) => IsOpen;

#pragma warning disable CA1822 // Huelle, siehe Open
    public void Draw(PixelSurface surface) => ArgumentNullException.ThrowIfNull(surface);
#pragma warning restore CA1822
}
