using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „System“ (Bedienbarkeit S1): Version, Laufzeit und die Systemzeilen; ein Knopf kopiert alles in die Zwischenablage.</summary>
internal sealed class SystemPage : SettingsPage
{
    private readonly SettingsServices services;
    private readonly Func<long> clock;
    internal readonly UiButton copy;
    private readonly UiControl[] controls;

    public SystemPage(SettingsServices services, Func<long>? clock = null)
    {
        this.services = services;
        this.clock = clock ?? (() => 0);
        copy = new("In Zwischenablage kopieren", () => DesktopClipboard.Text = string.Join("\n", Lines()));
        controls = [copy];
    }

    public override string Id => "system";
    public override string Title => "System";
    // Ohne Version (Tests, S0-Huelle) bleibt die Seite aus der Leiste.
    public override bool Visible => services.Version.Length > 0;
    public override IReadOnlyList<UiControl> Controls => controls;

    /// <summary>Version (enthaelt schon „ZehOS“), Laufzeit, dann die Zeilen des Kernels.</summary>
    internal string[] Lines()
    {
        long minutes = Math.Max(0, clock()) / 60000;
        var lines = new List<string> { services.Version, $"Laufzeit: {minutes / 60}:{minutes % 60:D2} h" };
        if (services.SystemLines != null) lines.AddRange(services.SystemLines());
        return [.. lines];
    }

    public override void Layout(UiRect area, UiPainter painter) =>
        copy.Bounds = new(area.X, area.Y + 16, Math.Min(area.Width, copy.Label.Length * painter.GlyphWidth + 24), painter.GlyphHeight + 16);

    public override void Refresh(bool active) => copy.Enabled = active;

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        copy.Draw(surface, painter, x, y, active);
        int line = painter.GlyphHeight + 8;
        int top = y + copy.Bounds.Y + copy.Bounds.Height + 16;
        foreach (string text in Wrap(Lines(), Math.Max(1, area.Width / painter.GlyphWidth)))
        {
            if (top + line > y + area.Y + area.Height) break; // shortcut: keine Rollleiste, S1 zeigt nur, was passt
            painter.Text(surface, text, x + area.X, top, area.Width, UiPainter.Foreground);
            top += line;
        }
    }

    /// <summary>Bricht Zeilen auf hoechstens <paramref name="chars"/> Zeichen, bevorzugt an Leerzeichen.</summary>
    internal static List<string> Wrap(IEnumerable<string> lines, int chars)
    {
        var result = new List<string>();
        foreach (string text in lines)
        {
            string rest = text;
            while (rest.Length > chars)
            {
                int cut = rest.LastIndexOf(' ', chars);
                if (cut <= 0) cut = chars;
                result.Add(rest[..cut]);
                rest = rest[cut..].TrimStart();
            }
            result.Add(rest);
        }
        return result;
    }
}
