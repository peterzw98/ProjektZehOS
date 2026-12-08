using System;
using ProjektZeh.Network;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Alles, was ein Widget des Anmeldebildschirms zeigen darf; ohne Anmeldung, also ohne Benutzerdaten.</summary>
internal readonly record struct LoginWidgetContext(DateTime UtcNow, long Milliseconds, NetworkStatus? Network, string Greeting);

/// <summary>
/// Karte in der Widget-Spalte oben rechts des Anmeldebildschirms (Entscheidung E5). Widgets sind zustandslos und werden je Bild
/// neu gemessen; die fuenf Instanzen in <see cref="All"/> teilen sich deshalb alle Bildschirme und CPUs ohne Sperre.
/// </summary>
internal abstract class LoginWidget
{
    public const int Width = 320;
    private const int Gap = 12;
    public abstract string Id { get; }
    /// <summary>Anzeige in den Einstellungen.</summary>
    public abstract string Title { get; }
    /// <summary>0 = nichts anzuzeigen; dann bleibt auch kein Abstand.</summary>
    public abstract int Height(UiPainter painter, in LoginWidgetContext context);
    public abstract void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context);

    /// <summary>Feste Reihenfolge der fuenf Widgets, auch die der Einstellungsseite.</summary>
    public static readonly LoginWidget[] All = [new ClockWidget(), new DateWidget(), new NetworkWidget(), new SystemWidget(), new GreetingWidget()];

    /// <summary>Zeichnet die gewaehlten Widgets untereinander (Abstand 12 px) und hoert auf, sobald eines nicht mehr passt.</summary>
    public static void DrawColumn(PixelSurface surface, UiPainter painter, UiRect area, string[] ids, in LoginWidgetContext context) =>
        DrawColumn(surface, painter, area, ids, context, All);

    /// <summary>Wie oben mit eigener Auswahl an Widgets, fuer Tests mit Widgets fester Hoehe.</summary>
    internal static void DrawColumn(PixelSurface surface, UiPainter painter, UiRect area, string[] ids, in LoginWidgetContext context,
        LoginWidget[] catalog)
    {
        int y = area.Y, bottom = area.Y + area.Height, width = Math.Min(Width, area.Width);
        foreach (string id in ids)
        {
            var widget = Find(catalog, id);
            if (widget == null) continue;
            int height = widget.Height(painter, context);
            if (height <= 0) continue;
            // Kein Abschneiden: Ein halbes Widget waere schlechter lesbar als keins, und die folgenden passen erst recht nicht.
            if (y + height > bottom) return;
            widget.Draw(surface, painter, new UiRect(area.X, y, width, height), context);
            y += height + Gap;
        }
    }

    private static LoginWidget? Find(LoginWidget[] catalog, string id)
    {
        foreach (var widget in catalog)
            if (string.Equals(widget.Id, id, StringComparison.Ordinal)) return widget;
        return null;
    }
}
