using System;

namespace ProjektZeh.UI;

internal static class UiLayout
{
    public const int Gap = 8;
    public const int ToolbarHeight = 44;

    public static void Row(int x, int y, int width, params ReadOnlySpan<UiControl> controls)
    {
        int cell = Math.Max(1, (width - (controls.Length - 1) * Gap) / Math.Max(1, controls.Length));
        for (int index = 0; index < controls.Length; index++)
            controls[index].Bounds = new(x + index * (cell + Gap), y, cell, ToolbarHeight);
    }

    /// <summary>Knopfbreite nach Beschriftung mit 16 px Rand je Seite, hoechstens limit.</summary>
    public static int ButtonWidth(UiButton button, UiPainter painter, int limit) =>
        Math.Max(1, Math.Min(limit, button.Label.Length * painter.GlyphWidth + 32));

    /// <summary>
    /// Knopfreihe gleicher Breite (hoechstens maximum). Passt die laengste Beschriftung nicht hinein, teilt sich die Breite nach
    /// Beschriftung auf; reicht auch das nicht (weniger als 8 px Rand je Seite), bleiben die Knoepfe gleich breit.
    /// </summary>
    public static void ButtonRow(UiRect area, int gap, int maximum, UiPainter painter, params ReadOnlySpan<UiButton> buttons)
    {
        int space = area.Width - (buttons.Length - 1) * gap, longest = 0, text = 0;
        foreach (var button in buttons)
        {
            int label = button.Label.Length * painter.GlyphWidth;
            longest = Math.Max(longest, label);
            text += label;
        }
        int cell = Math.Max(1, Math.Min(maximum, space / buttons.Length));
        int padding = (space - text) / buttons.Length;
        bool byLabel = longest + 16 > cell && padding >= 16;
        int left = area.X;
        foreach (var button in buttons)
        {
            int width = byLabel ? Math.Min(Math.Max(maximum, longest + 16), button.Label.Length * painter.GlyphWidth + padding) : cell;
            button.Bounds = new(left, area.Y, width, area.Height);
            left += width + gap;
        }
    }
}
