using System;
using ProjektZeh.SystemServices;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "date": Wochentag und Datum deutsch in Ortszeit; passt die Zeile nicht, steht der Wochentag allein darueber.</summary>
internal sealed class DateWidget : LoginWidget
{
    private const int Padding = 12;
    // Eigene Namen statt CultureInfo: Der Kernel hat keine Kulturdaten.
    private static readonly string[] Weekdays = ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"];
    private static readonly string[] Months = ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];
    public override string Id => "date";
    public override string Title => "Datum";

    internal static string[] Lines(UiPainter painter, in LoginWidgetContext context)
    {
        string text = LongDate(LocalTime.FromUtc(context.UtcNow).Time);
        int comma = text.IndexOf(',', StringComparison.Ordinal);
        return text.Length * painter.GlyphWidth <= Width - 2 * Padding ? [text] : [text[..(comma + 1)], text[(comma + 2)..]];
    }

    /// <summary>Langes deutsches Datum, etwa „Freitag, 2. Januar 2026“; auch fuer den Tooltip der Uhr (Bedienbarkeit D0).</summary>
    internal static string LongDate(DateTime local) => $"{Weekdays[(int)local.DayOfWeek]}, {local.Day}. {Months[local.Month - 1]} {local.Year}";

    public override int Height(UiPainter painter, in LoginWidgetContext context) =>
        Lines(painter, context).Length * (painter.GlyphHeight + 4) - 4 + 2 * Padding;

    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context)
    {
        UiPainter.RoundFrame(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 12, 1, UiPainter.Border, UiPainter.Panel);
        string[] lines = Lines(painter, context);
        for (int index = 0; index < lines.Length; index++)
            painter.Text(surface, lines[index], bounds.X + Padding, bounds.Y + Padding + index * (painter.GlyphHeight + 4), bounds.Width - 2 * Padding);
    }
}
