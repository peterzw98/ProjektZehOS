using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>
/// Rueckfrage als Karte ueber dem Fensterinhalt; solange IsOpen gilt, bekommt nur sie Eingaben.
/// Der Besitzer meldet CapturesEscape, solange IsOpen gilt; sonst fuehrt Esc zur Textshell statt zum Abbrechen. F4 fuehrt immer zur Textshell.
/// Vertrag Bedienbarkeit G0, Verhalten in G5. Huelle: Ask oeffnet noch nichts, deshalb ruft sie confirmed nie.
/// </summary>
// Die Huelle zeichnet noch nichts und liest painter deshalb nicht; G5 verwendet ihn und entfernt die Unterdrueckung.
#pragma warning disable CS9113
internal sealed class UiConfirm(UiPainter painter)
#pragma warning restore CS9113
{
    public bool IsOpen { get; private set; }

    // Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; G5 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
    /// <summary>danger faerbt den bestaetigenden Knopf mit UiPainter.Danger. Fokus liegt anfangs auf "Abbrechen".</summary>
    public void Ask(string title, string message, string confirmLabel, Action confirmed, bool danger = false)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(confirmLabel);
        ArgumentNullException.ThrowIfNull(confirmed);
    }
#pragma warning restore CA1822

    public void Cancel() => IsOpen = false;

    /// <summary>Esc = Abbrechen, Tab wechselt, Enter loest den fokussierten Knopf aus.</summary>
    public bool Handle(InputEvent value) => IsOpen;

#pragma warning disable CA1822 // Huelle, siehe Ask
    /// <summary>Karte zentriert, Breite min(width - 32, max(420, 40 * GlyphWidth)), Hoehe Text + 96; die Flaeche dahinter deckend in UiPainter.Panel.</summary>
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active) => ArgumentNullException.ThrowIfNull(surface);
#pragma warning restore CA1822
}
