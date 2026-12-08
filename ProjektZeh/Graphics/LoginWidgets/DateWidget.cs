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
        DateTime local = LocalTime.FromUtc(context.UtcNow).Time;
        string weekday = Weekdays[(int)local.DayOfWeek] + ",";
        string date = $"{local.Day}. {Months[local.Month - 1]} {local.Year}";
        return (weekday.Length + 1 + date.Length) * painter.GlyphWidth <= Width - 2 * Padding ? [weekday + " " + date] : [weekday, date];
    }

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
