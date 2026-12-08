using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "network": Adresse oder Grund, warum es keine gibt; ohne bekannten Netzstatus bleibt es leer.</summary>
internal sealed class NetworkWidget : LoginWidget
{
    private const int Padding = 12;
    public override string Id => "network";
    public override string Title => "Netzwerk";

    internal static string[] Lines(UiPainter painter, in LoginWidgetContext context)
    {
        if (context.Network is not { } network) return [];
        string text = "Netz: " + (!network.Adapter ? "kein Adapter" : !network.Link ? "keine Verbindung" : network.Address ?? "wird gesucht");
        var (first, rest) = UiTileGrid.Wrap(text, (Width - 2 * Padding) / painter.GlyphWidth);
        return rest.Length == 0 ? [first] : [first, rest];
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
