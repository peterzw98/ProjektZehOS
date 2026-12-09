using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Desktop & Taskleiste“ (Bedienbarkeit S10): je Programm und installierter Paket-App ein Kaestchen „in der Taskleiste“.
/// Die Wahl steht in <see cref="DesktopSettings.Pins"/>; neu Angeheftetes kommt ans Ende. Gespeicherte, aber nicht installierte
/// Apps erscheinen als eigenes Kaestchen, damit man sie loesen kann; sie zaehlen zur Grenze <see cref="DesktopSettings.MaximumPins"/>.
/// </summary>
internal sealed class TaskbarPage : SettingsPageShell
{
    private readonly DesktopPreferences preferences;
    private readonly string[] names;
    internal readonly UiCheckBox[] boxes;

    public TaskbarPage(SettingsServices services, DesktopPreferences preferences) : base(services)
    {
        this.preferences = preferences;
        var known = services.TaskbarApps?.Invoke() ?? [];
        var list = new List<string>(known);
        var labels = new List<string>(known);
        foreach (string name in Current)
            if (!list.Exists(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(name);
                labels.Add(name + " (nicht installiert)");
            }
        names = [.. list];
        boxes = new UiCheckBox[names.Length];
        for (int index = 0; index < boxes.Length; index++)
        {
            int item = index;
            boxes[index] = new(labels[index]) { Changed = () => Toggle(item) };
        }
    }

    public override string Id => "desktop";
    // Kurz wie im Planbild: "Desktop & Taskleiste" passte nicht in die 320 px breite Seitenleiste.
    public override string Title => "Desktop & Leiste";
    // Ohne Desktop (kein TaskbarApps) gibt es keine Leiste, die die Wahl zeigen koennte.
    public override bool Visible => Services.TaskbarApps != null;
    public override IReadOnlyList<UiControl> Controls => boxes;
    public override string Status => preferences.Status;
    public override bool StatusIsError => preferences.StatusIsError;

    // Fest, damit das Zeichnen je Bild keinen Text anlegt.
    private static readonly string Heading = $"In der Taskleiste (höchstens {DesktopSettings.MaximumPins})";
    private static readonly string NarrowNote = $"Unter {Desktop.NarrowPinsWidth} px Breite: die ersten {Desktop.NarrowPins}.";

    private string[] Current => preferences.Settings.Pins ?? Desktop.DefaultPins;

    private static int IndexIn(string[] pins, string name) =>
        Array.FindIndex(pins, item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase));

    private void Toggle(int index)
    {
        var pins = new List<string>(Current);
        int found = IndexIn(Current, names[index]);
        if (found >= 0) pins.RemoveAt(found);
        // Das Trennzeichen der Einstellungsdatei darf nicht im Namen stehen (wie bei den Desktopsymbolen).
        else if (pins.Count < DesktopSettings.MaximumPins && !names[index].Contains('|', StringComparison.Ordinal)) pins.Add(names[index]);
        // Apply speichert sofort; ohne Laufwerk gilt die Wahl nur fuer die Sitzung, die Statuszeile nennt den Grund.
        preferences.Apply(preferences.Settings with { Pins = [.. pins] });
    }

    public override void Refresh(bool active)
    {
        var pins = Current;
        bool full = pins.Length >= DesktopSettings.MaximumPins;
        for (int index = 0; index < boxes.Length; index++)
        {
            boxes[index].Enabled = active;
            boxes[index].Checked = IndexIn(pins, names[index]) >= 0;
            boxes[index].ReadOnly = full && !boxes[index].Checked || names[index].Contains('|', StringComparison.Ordinal);
        }
    }

    public override void Layout(UiRect area, UiPainter painter)
    {
        int line = painter.GlyphHeight + 8;
        int row = Math.Max(32, painter.GlyphHeight + 12);
        int top = area.Y + 16 + 2 * line;
        // Reicht die Hoehe nicht, verteilen sich die Kaestchen auf Spalten (eine rollende Ansicht folgt mit G6).
        int perColumn = Math.Max(1, (area.Y + area.Height - top) / (row + 4));
        int columns = Math.Max(1, (boxes.Length + perColumn - 1) / perColumn);
        int columnWidth = Math.Max(80, Math.Min(360, (area.Width - (columns - 1) * 16) / columns));
        for (int index = 0; index < boxes.Length; index++)
            boxes[index].Bounds = new(area.X + index / perColumn * (columnWidth + 16), top + index % perColumn * (row + 4), columnWidth, row);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int line = painter.GlyphHeight + 8;
        painter.Text(surface, Heading, x + area.X, y + area.Y + 16, area.Width, UiPainter.Secondary);
        painter.Text(surface, NarrowNote, x + area.X, y + area.Y + 16 + line, area.Width, UiPainter.Secondary);
        foreach (var box in boxes) box.Draw(surface, painter, x, y, active);
    }
}
