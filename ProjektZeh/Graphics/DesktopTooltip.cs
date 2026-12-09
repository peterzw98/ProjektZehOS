using System;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

// Huellen aus Bedienbarkeit D0 greifen noch nicht auf Instanzdaten zu; das Paket, das sie fuellt, entfernt das Pragma.
#pragma warning disable CA1822

/// <summary>Tooltip der Taskleiste (Bedienbarkeit D3). Huelle aus D0.</summary>
internal sealed class DesktopTooltip
{
    public const int DelayMilliseconds = 600;

    public DesktopTooltip(UiPainter painter) => ArgumentNullException.ThrowIfNull(painter);

    /// <summary>
    /// true, wenn sich die Anzeige geaendert hat (dann neu zeichnen). Zeigt nach 600 ms Ruhe ueber demselben Text;
    /// verschwindet bei anderem Text, bei null und bei Hide.
    /// </summary>
    public bool Update(long milliseconds, int x, int y, Func<int, int, string?> labelAt) => false;

    /// <summary>Bei jeder Taste und jedem Klick (aus Handle) und bei Reset; true, wenn ein Tooltip sichtbar war.</summary>
    public bool Hide() { HideCount++; return false; }

    /// <summary>Fuer Tests: Zahl der Hide-Aufrufe (D0 prueft damit den Einhaengepunkt in Desktop.Handle).</summary>
    internal int HideCount { get; private set; }

    /// <summary>Ueber dem Zeiger, in den Bildschirm geschoben.</summary>
    public void Draw(PixelSurface surface, int width, int height) { }
}
