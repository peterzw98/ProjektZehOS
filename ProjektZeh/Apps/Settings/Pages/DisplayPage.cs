using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Anzeige“: Aufloesung waehlen, uebernehmen und innerhalb der Frist bestaetigen oder zuruecknehmen.</summary>
internal sealed class DisplayPage : SettingsPage
{
    private readonly DesktopPreferences preferences;
    private readonly DisplaySettings? display;
    private readonly Func<long> clock;
    private readonly UiList modes = new();
    private readonly UiButton apply;
    private readonly UiButton keep;
    private readonly UiButton revert;
    private readonly UiControl[] controls;
    private string displayError = "";
    private DisplayMode? shownMode;

    public DisplayPage(DesktopPreferences preferences, DisplaySettings? display, Func<long> clock)
    {
        this.preferences = preferences;
        this.display = display;
        this.clock = clock;
        apply = new("Übernehmen", ApplyMode) { Primary = true };
        keep = new("Beibehalten", KeepMode) { Primary = true };
        revert = new("Zurücknehmen", () => display?.Revert());
        if (display != null)
        {
            var labels = new string[display.Modes.Length];
            for (int index = 0; index < labels.Length; index++) labels[index] = display.Modes[index].ToString();
            modes.SetItems(labels);
            modes.Select(Array.IndexOf(display.Modes, display.Current));
            shownMode = display.Current;
        }
        controls = [modes, apply, keep, revert];
    }

    public override string Id => "anzeige";
    public override string Title => "Anzeige";
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => preferences.Status;
    public override bool StatusIsError => preferences.StatusIsError;

    private void ApplyMode()
    {
        if (display == null || modes.SelectedIndex < 0) return;
        var result = display.Apply(display.Modes[modes.SelectedIndex], clock());
        displayError = result.IsOK() ? "" : result.Message;
    }

    private void KeepMode()
    {
        if (display is not { Pending: true }) return;
        display.Confirm();
        preferences.Apply(preferences.Settings with { Width = display.Current.Width, Height = display.Current.Height, DisplayConfirmed = true });
    }

    public override void Refresh(bool active)
    {
        // Auch verborgen: Die Liste folgt einem Wechsel, den der Desktop zuruecknimmt.
        if (display != null && shownMode != display.Current)
        {
            modes.Select(Array.IndexOf(display.Modes, display.Current));
            shownMode = display.Current;
        }
        bool pending = display?.Pending == true;
        modes.Enabled = active && display?.CanSwitch == true && !pending;
        apply.Enabled = modes.Enabled;
        keep.Enabled = revert.Enabled = active && pending;
    }

    public override void Layout(UiRect area, UiPainter painter)
    {
        int line = painter.GlyphHeight + 8;
        int control = painter.GlyphHeight + 16;
        int left = area.X, inner = area.Width;
        int top = area.Y + 16 + line;
        modes.Bounds = new(left, top, Math.Min(inner, 420), 4 * (painter.GlyphHeight + 4) + 8);
        apply.Bounds = new(left, modes.Bounds.Y + modes.Bounds.Height + 12, Math.Min(inner, 260), control);
        int pendingTop = apply.Bounds.Y + apply.Bounds.Height + 20 + line;
        int half = Math.Min(260, (inner - 12) / 2);
        keep.Bounds = new(left, pendingTop, half, control);
        revert.Bounds = new(left + half + 12, pendingTop, half, control);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = x + area.X, inner = area.Width;
        int line = painter.GlyphHeight + 8;
        if (display == null)
        {
            painter.Paragraph(surface, "Anzeigeinformationen sind in dieser Umgebung nicht verfügbar.", left, y + modes.Bounds.Y, inner, UiPainter.Secondary);
            return;
        }
        painter.Text(surface, "Auflösung", left, y + modes.Bounds.Y - line, inner, UiPainter.Secondary);
        if (display.CanSwitch)
        {
            modes.Draw(surface, painter, x, y, active);
            apply.Draw(surface, painter, x, y, active);
        }
        else
        {
            painter.Text(surface, display.Current.ToString(), left, y + modes.Bounds.Y, inner);
            painter.Paragraph(surface, "Der Anzeigetreiber meldet nur diese Auflösung und kann sie nicht zur Laufzeit wechseln.",
                left, y + modes.Bounds.Y + line, inner, UiPainter.Secondary);
        }
        int top = y + apply.Bounds.Y + apply.Bounds.Height + 20;
        if (!display.Pending && display.Native is { } native && native != display.Current)
            painter.Paragraph(surface, $"Der Bildschirm meldet {native} als eigene Auflösung. Bei größerer Auflösung skaliert er das Bild; Standard ist {display.Current}, weil die Zeichnung sonst zu langsam und die Schrift zu klein wird.",
                left, top + 3 * line, inner, UiPainter.Secondary);
        painter.Text(surface, display.Pending ? "Aktiv: " + display.Current + " - Bestätigung ausstehend" : "Aktiv: " + display.Current,
            left, top, inner, display.Pending ? UiPainter.Warning : UiPainter.Foreground);
        if (display.Pending)
        {
            keep.Draw(surface, painter, x, y, active);
            revert.Draw(surface, painter, x, y, active);
            painter.Text(surface, $"Ohne Bestätigung Rückkehr in {display.SecondsLeft(clock())} s", left,
                y + keep.Bounds.Y + keep.Bounds.Height + 12, inner, UiPainter.Secondary);
        }
        else if (displayError.Length > 0 || display.Status.Length > 0)
            painter.Paragraph(surface, displayError.Length > 0 ? displayError : display.Status, left, top + line, inner,
                displayError.Length > 0 ? UiPainter.Danger : UiPainter.Secondary);
    }
}
