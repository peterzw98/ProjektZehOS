using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "greeting" des Anmeldebildschirms. Huelle aus Paket V; Inhalt folgt in Paket W5.</summary>
internal sealed class GreetingWidget : LoginWidget
{
    public override string Id => "greeting";
    public override string Title => "Begruessung";
    public override int Height(UiPainter painter, in LoginWidgetContext context) => 0;
    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context) { }
}
