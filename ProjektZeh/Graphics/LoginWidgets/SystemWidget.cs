using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Widget "system": ZehOS-Version und Laufzeit seit dem Start.</summary>
/// <remarks>
/// Die Version kommt aus derselben Quelle wie die Systemangaben der Einstellungen (Assemblyversion des Kernels, Kernel.VersionText),
/// aber nur Major.Minor.Build: Commit und Cosmos-Version passen nicht in die Karte.
/// </remarks>
internal sealed class SystemWidget(string? version) : LoginWidget
{
    private const int Padding = 12;

    public SystemWidget() : this(typeof(SystemWidget).Assembly.GetName().Version is { } value ? $"{value.Major}.{value.Minor}.{value.Build}" : null) { }

    public override string Id => "system";
    public override string Title => "System";

    internal string[] Lines(in LoginWidgetContext context)
    {
        long minutes = context.Milliseconds / 60000;
        string uptime = $"Läuft seit {minutes / 60}:{minutes % 60:00} h";
        return version == null ? [uptime] : ["ZehOS " + version, uptime];
    }

    public override int Height(UiPainter painter, in LoginWidgetContext context) =>
        Lines(context).Length * (painter.GlyphHeight + 4) - 4 + 2 * Padding;

    public override void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context)
    {
        UiPainter.RoundFrame(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 12, 1, UiPainter.Border, UiPainter.Panel);
        string[] lines = Lines(context);
        for (int index = 0; index < lines.Length; index++)
            painter.Text(surface, lines[index], bounds.X + Padding, bounds.Y + Padding + index * (painter.GlyphHeight + 4), bounds.Width - 2 * Padding);
    }
}
