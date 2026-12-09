using System;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Tooltip der Taskleiste (Bedienbarkeit D3).</summary>
internal sealed class DesktopTooltip
{
    public const int DelayMilliseconds = 600;
    private const int MaximumLength = 60, PaddingX = 8, PaddingY = 6, Gap = 8;
    private readonly UiPainter painter;
    private string? label;
    private long since;
    private bool shown, suppressed;
    private int anchorX, anchorY;

    public DesktopTooltip(UiPainter painter)
    {
        ArgumentNullException.ThrowIfNull(painter);
        this.painter = painter;
    }

    /// <summary>
    /// true, wenn sich die Anzeige geaendert hat (dann neu zeichnen). Zeigt nach 600 ms Ruhe ueber demselben Text;
    /// verschwindet bei anderem Text, bei null und bei Hide.
    /// </summary>
    public bool Update(long milliseconds, int x, int y, Func<int, int, string?> labelAt)
    {
        ArgumentNullException.ThrowIfNull(labelAt);
        var text = labelAt(x, y);
        if (string.IsNullOrEmpty(text)) text = null;
        if (text != label)
        {
            bool wasShown = shown;
            label = text;
            since = milliseconds;
            shown = suppressed = false;
            return wasShown;
        }
        if (label == null || shown || suppressed || milliseconds - since < DelayMilliseconds) return false;
        shown = true;
        anchorX = x;
        anchorY = y;
        return true;
    }

    /// <summary>Bei jeder Taste und jedem Klick (aus Handle) und bei Reset; true, wenn ein Tooltip sichtbar war.</summary>
    public bool Hide()
    {
        HideCount++;
        bool wasShown = shown;
        shown = false;
        suppressed = true; // bleibt weg, bis der Zeiger ueber einen anderen Text wandert
        return wasShown;
    }

    /// <summary>Fuer Tests: Zahl der Hide-Aufrufe (D0 prueft damit den Einhaengepunkt in Desktop.Handle).</summary>
    internal int HideCount { get; private set; }

    /// <summary>Fuer Tests: ob der Tooltip gerade gezeichnet wird.</summary>
    internal bool IsShown => shown;

    /// <summary>Ueber dem Zeiger, in den Bildschirm geschoben.</summary>
    public void Draw(PixelSurface surface, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (!shown || label == null) return;
        var text = label.Length > MaximumLength ? label[..MaximumLength] : label;
        int boxWidth = text.Length * painter.GlyphWidth + 2 * PaddingX, boxHeight = painter.GlyphHeight + 2 * PaddingY;
        int left = Math.Clamp(anchorX - boxWidth / 2, 0, Math.Max(0, width - boxWidth));
        int top = Math.Clamp(anchorY - boxHeight - Gap, 0, Math.Max(0, height - boxHeight));
        UiPainter.RoundFrame(surface, left, top, boxWidth, boxHeight, 6, 1, UiPainter.Border, UiPainter.Background);
        painter.Text(surface, text, left + PaddingX, top + PaddingY, boxWidth - 2 * PaddingX);
    }
}
