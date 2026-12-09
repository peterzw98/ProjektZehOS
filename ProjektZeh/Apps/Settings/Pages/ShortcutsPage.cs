using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Tastenkuerzel“ (Bedienbarkeit S11): feste Liste aus ShortcutList in einem schreibgeschuetzten mehrzeiligen Textfeld.</summary>
internal sealed class ShortcutsPage : SettingsPage
{
    internal readonly UiTextBox list;
    private readonly UiControl[] controls;

    public ShortcutsPage(UiPainter painter)
    {
        list = new UiTextBox(8192, multiline: true, readOnly: true, painter: painter);
        list.SetText(ShortcutList.Text());
        controls = [list];
    }

    public override string Id => "kuerzel";
    public override string Title => "Tastenkuerzel";
    public override IReadOnlyList<UiControl> Controls => controls;
    public override void Layout(UiRect area, UiPainter painter) => list.Bounds = area;
    public override void Refresh(bool active) => list.Enabled = active;
    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active) => list.Draw(surface, painter, x, y, active);
}
