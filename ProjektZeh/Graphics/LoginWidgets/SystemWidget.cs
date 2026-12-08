using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "system" des Anmeldebildschirms. Huelle aus Paket V; Inhalt folgt in Paket W4.</summary>
internal sealed class SystemWidget : LoginWidget
{
    public override string Id => "system";
    public override string Title => "System";
    public override int Height(UiPainter painter, in LoginWidgetContext context) => 0;
    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context) { }
}
