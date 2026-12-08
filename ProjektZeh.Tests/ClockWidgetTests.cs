using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Network;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket W1: Widget Uhr.</summary>
[TestClass]
public sealed class ClockWidgetTests
{
    [TestMethod]
    public void Clock_ShowsHoursAndMinutes()
    {
        var painter = Golden.Painter();
        // 13:32 UTC im Dezember ist 14:32 MEZ, wie in der Taskleiste.
        var context = WidgetProbe.Context(new DateTime(2026, 12, 8, 13, 32, 0, DateTimeKind.Utc));
        Assert.AreEqual("14:32", ClockWidget.Text(context));
        int[] pixels = WidgetProbe.Draw(new ClockWidget(), painter, context);
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, "14:32", WidgetProbe.Left + 12, WidgetProbe.Top + 12, 2), "doppelt grosse Glyphen");
        Assert.IsFalse(WidgetProbe.Shows(pixels, painter, "14:32", WidgetProbe.Left + 12, WidgetProbe.Top + 12, 1));
        // Sommerzeit: 12:05 UTC ist 14:05 MESZ.
        Assert.AreEqual("14:05", ClockWidget.Text(WidgetProbe.Context(new DateTime(2026, 7, 1, 12, 5, 0, DateTimeKind.Utc))));
    }

    [TestMethod]
    public void Clock_HeightIsTwoLinesPlusPadding()
    {
        var painter = Golden.Painter();
        Assert.AreEqual(2 * painter.GlyphHeight + 24, new ClockWidget().Height(painter, WidgetProbe.Context()));
        var small = new UiPainter(new byte[4096], 8, 16);
        Assert.AreEqual(2 * 16 + 24, new ClockWidget().Height(small, WidgetProbe.Context()));
    }
}

/// <summary>Gemeinsame Hilfen der Widget-Tests W1 bis W5: zeichnen und gezeichneten Text am Pixelbild erkennen.</summary>
internal static class WidgetProbe
{
    public const int Left = 20, Top = 30, SurfaceWidth = 400, SurfaceHeight = 300;

    public static LoginWidgetContext Context(DateTime? utc = null, long milliseconds = 0, NetworkStatus? network = null, string greeting = "") =>
        new(utc ?? new DateTime(2026, 12, 8, 13, 32, 0, DateTimeKind.Utc), milliseconds, network, greeting);

    public static int[] Draw(LoginWidget widget, UiPainter painter, in LoginWidgetContext context)
    {
        int[] pixels = new int[SurfaceWidth * SurfaceHeight];
        int height = widget.Height(painter, context);
        widget.Draw(new PixelSurface(SurfaceWidth, SurfaceHeight, pixels), painter, new UiRect(Left, Top, LoginWidget.Width, height), context);
        return pixels;
    }

    /// <summary>Oberkante der Zeile <paramref name="line"/> in einer Karte mit 12 px Rand.</summary>
    public static int Line(UiPainter painter, int line) => Top + 12 + line * (painter.GlyphHeight + 4);

    /// <summary>
    /// Wahr, wenn ab (x, y) genau dieser Text steht: alle Glyphpixel (je scale x scale) in einer Farbe, alle anderen Pixel der Zeichenzellen anders.
    /// Unabhaengig vom Farbschema, das andere Tests nebenher umstellen koennen.
    /// </summary>
    public static bool Shows(int[] pixels, UiPainter painter, string text, int x, int y, int scale = 1)
    {
        int width = text.Length * painter.GlyphWidth, height = painter.GlyphHeight;
        int[] expected = new int[width * height];
        painter.Text(new PixelSurface(width, height, expected), text, 0, 0, width, 1);
        int? ink = null;
        for (int pass = 0; pass < 2; pass++)
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                {
                    bool glyph = expected[row * width + column] != 0;
                    for (int dy = 0; dy < scale; dy++)
                        for (int dx = 0; dx < scale; dx++)
                        {
                            int pixel = pixels[(y + row * scale + dy) * SurfaceWidth + x + column * scale + dx];
                            if (pass == 0 && glyph && (ink ??= pixel) != pixel) return false;
                            if (pass == 1 && !glyph && pixel == ink) return false;
                        }
                }
        return ink != null;
    }
}
