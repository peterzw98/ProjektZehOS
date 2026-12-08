using System;
using ProjektZeh.SystemServices;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "clock": Ortszeit HH:mm in doppelt so grossen Glyphen, umgerechnet wie die Uhr der Taskleiste.</summary>
internal sealed class ClockWidget : LoginWidget
{
    private const int Padding = 12;
    public override string Id => "clock";
    public override string Title => "Uhr";

    internal static string Text(in LoginWidgetContext context)
    {
        DateTime local = LocalTime.FromUtc(context.UtcNow).Time;
        return $"{local.Hour:00}:{local.Minute:00}";
    }

    public override int Height(UiPainter painter, in LoginWidgetContext context) => 2 * painter.GlyphHeight + 2 * Padding;

    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context)
    {
        UiPainter.RoundFrame(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 12, 1, UiPainter.Border, UiPainter.Panel);
        DrawDoubled(surface, painter, Text(context), bounds.X + Padding, bounds.Y + Padding, bounds.Width - 2 * Padding, UiPainter.Foreground);
    }

    // UiPainter kennt nur eine Schriftgroesse: Text einfach in eine kleine Flaeche zeichnen und jedes gesetzte Pixel als 2x2 uebertragen.
    private static void DrawDoubled(PixelSurface surface, UiPainter painter, string text, int x, int y, int width, int color)
    {
        int columns = Math.Min(text.Length, width / (2 * painter.GlyphWidth));
        int scratchWidth = columns * painter.GlyphWidth, scratchHeight = painter.GlyphHeight;
        if (scratchWidth <= 0) return;
        int[] scratch = new int[scratchWidth * scratchHeight];
        // Markierung 1 statt der Textfarbe: eine Farbe 0 waere sonst von leeren Pixeln nicht zu unterscheiden.
        painter.Text(new PixelSurface(scratchWidth, scratchHeight, scratch), text, 0, 0, scratchWidth, 1);
        for (int row = 0; row < scratchHeight; row++)
            for (int column = 0; column < scratchWidth; column++)
                if (scratch[row * scratchWidth + column] != 0) surface.FillRectangle(x + 2 * column, y + 2 * row, 2, 2, color);
    }
}
