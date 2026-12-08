using System.Text;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "greeting": Begruessungstext des Administrators, hoechstens zwei Zeilen; leerer Text zeigt nichts.</summary>
internal sealed class GreetingWidget : LoginWidget
{
    private const int Padding = 12;
    public override string Id => "greeting";
    public override string Title => "Begruessung";

    internal static string[] Lines(UiPainter painter, in LoginWidgetContext context)
    {
        string text = Clean(context.Greeting);
        if (text.Length == 0) return [];
        var (first, rest) = UiTileGrid.Wrap(text, (Width - 2 * Padding) / painter.GlyphWidth);
        return rest.Length == 0 ? [first] : [first, rest];
    }

    /// <summary>
    /// Steuerzeichen werden Leerzeichen (der Text kommt aus einer Datei), jedes Surrogatpaar und jedes einzelne Surrogat ein '?':
    /// Die Schrift zeigt ausserhalb von Latin-1 ohnehin '?', und so kann das Kuerzen in Wrap kein Paar trennen und jede Spalte ist ein Zeichen.
    /// </summary>
    internal static string Clean(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])) { result.Append('?'); index++; }
            else if (char.IsSurrogate(character)) result.Append('?');
            else result.Append(char.IsControl(character) ? ' ' : character);
        }
        return result.ToString().Trim();
    }

    public override int Height(UiPainter painter, in LoginWidgetContext context) =>
        Lines(painter, context) is { Length: > 0 } lines ? lines.Length * (painter.GlyphHeight + 4) - 4 + 2 * Padding : 0;

    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context)
    {
        string[] lines = Lines(painter, context);
        if (lines.Length == 0) return;
        UiPainter.RoundFrame(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 12, 1, UiPainter.Border, UiPainter.Panel);
        for (int index = 0; index < lines.Length; index++)
            painter.Text(surface, lines[index], bounds.X + Padding, bounds.Y + Padding + index * (painter.GlyphHeight + 4), bounds.Width - 2 * Padding);
    }
}
