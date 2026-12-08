using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "clock" des Anmeldebildschirms. Huelle aus Paket V; Inhalt folgt in Paket W1.</summary>
internal sealed class ClockWidget : LoginWidget
{
    public override string Id => "clock";
    public override string Title => "Uhr";
    public override int Height(UiPainter painter, in LoginWidgetContext context) => 0;
    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context) { }
}
