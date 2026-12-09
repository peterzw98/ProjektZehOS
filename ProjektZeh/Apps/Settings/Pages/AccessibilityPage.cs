using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Bedienhilfen“ (Bedienbarkeit S9): hoher Kontrast. Die Wahl gilt sofort und steht in der Desktopdatei des Benutzers;
/// der Anmeldebildschirm bleibt bei seinen eigenen Einstellungen.
/// </summary>
internal sealed class AccessibilityPage : SettingsPage
{
    private const string Note = "Schwarz, Weiss und reine Signalfarben fuer Fenster, Menues und Taskleiste. Farbschema und Akzentfarbe " +
        "wirken dann nicht. Nicht erfasst: Schatten, Desktopsymbole, Mauszeiger, Terminalprofile und Paket-Apps.";
    private readonly DesktopPreferences preferences;
    internal readonly UiCheckBox highContrast = new("Hoher Kontrast");
    private readonly UiControl[] controls;

    public AccessibilityPage(DesktopPreferences preferences)
    {
        this.preferences = preferences;
        highContrast.Changed = () => preferences.Apply(preferences.Settings with { HighContrast = highContrast.Checked });
        controls = [highContrast];
    }

    public override string Id => "bedienhilfen";
    public override string Title => "Bedienhilfen";
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => preferences.Status;
    public override bool StatusIsError => preferences.StatusIsError;

    public override void Layout(UiRect area, UiPainter painter) =>
        highContrast.Bounds = new(area.X, area.Y, Math.Min(area.Width, 20 * painter.GlyphWidth + 44), Math.Max(painter.GlyphHeight + 8, 28));

    // Das Kaestchen spiegelt die gespeicherte Wahl; so stimmt es auch, wenn ein Speicherfehler gemeldet wurde (Apply gilt trotzdem).
    public override void Refresh(bool active)
    {
        highContrast.Checked = preferences.Settings.HighContrast;
        highContrast.Enabled = active;
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        highContrast.Draw(surface, painter, x, y, active);
        var box = highContrast.Bounds;
        painter.Paragraph(surface, Note, x + area.X, y + box.Y + box.Height + 12, area.Width, UiPainter.Secondary);
    }
}
