using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "network" des Anmeldebildschirms. Huelle aus Paket V; Inhalt folgt in Paket W3.</summary>
internal sealed class NetworkWidget : LoginWidget
{
    public override string Id => "network";
    public override string Title => "Netzwerk";
    public override int Height(UiPainter painter, in LoginWidgetContext context) => 0;
    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context) { }
}
