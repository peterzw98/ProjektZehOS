using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "date" des Anmeldebildschirms. Huelle aus Paket V; Inhalt folgt in Paket W2.</summary>
internal sealed class DateWidget : LoginWidget
{
    public override string Id => "date";
    public override string Title => "Datum";
    public override int Height(UiPainter painter, in LoginWidgetContext context) => 0;
    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context) { }
}
