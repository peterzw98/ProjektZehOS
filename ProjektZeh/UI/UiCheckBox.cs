using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>Kontrollkaestchen (Bedienbarkeit G4, aus dem Einrichtungsassistenten herausgeloest).</summary>
internal sealed class UiCheckBox(string label) : UiControl
{
    private bool pressed;
    public string Label { get; set; } = label;
    public bool Checked { get; set; }
    /// <summary>Laeuft nach jedem Umschalten durch den Benutzer, nicht beim Setzen von <see cref="Checked"/>.</summary>
    public Action? Changed { get; set; }
    /// <summary>Sichtbar, aber gedaempft und ohne Umschalten; deaktiviert bleibt das Kaestchen dagegen ausgeblendet.</summary>
    public bool ReadOnly { get; set; }

    public override void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset) { pressed = false; return; }
        if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Left)
            pressed = Bounds.Contains(value.X, value.Y);
        if (value.Type == InputEventType.PointerUp && value.Button == PointerButtons.Left)
        {
            bool toggle = pressed && Bounds.Contains(value.X, value.Y);
            pressed = false;
            if (toggle) Toggle();
        }
        if (value.Type == InputEventType.KeyDown && !value.IsRepeat && value.KeyCode == (byte)PhysicalKey.Space) Toggle();
    }

    private void Toggle()
    {
        if (ReadOnly) return;
        Checked = !Checked;
        Changed?.Invoke();
    }

    protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        // Ein deaktiviertes Kaestchen ist ausgeblendet; UiPanel ueberspringt es schon fuer Fokus und Zeiger.
        if (!Enabled) return;
        var box = new UiRect(Bounds.X + 2, Bounds.Y + (Bounds.Height - 24) / 2, 24, 24);
        // Secondary statt Border als Rahmen: ein leeres Kaestchen muss sich deutlich vom Hintergrund abheben.
        surface.FillRectangle(x + box.X, y + box.Y, 24, 24, UiPainter.Secondary);
        surface.FillRectangle(x + box.X + 1, y + box.Y + 1, 22, 22, UiPainter.Background);
        if (Checked)
        {
            // Schreibgeschuetzt ohne Akzent, damit das Kaestchen nicht bedienbar wirkt.
            surface.FillRectangle(x + box.X + 1, y + box.Y + 1, 22, 22, ReadOnly ? UiPainter.Secondary : UiPainter.Accent);
            CheckMark(surface, x + box.X + 1, y + box.Y, ReadOnly ? UiPainter.Background : UiPainter.AccentText);
        }
        int textX = x + Bounds.X + 40;
        painter.Text(surface, Label, textX, y + Bounds.Y + (Bounds.Height - painter.GlyphHeight) / 2, Bounds.Width - 44,
            ReadOnly ? UiPainter.Secondary : UiPainter.Foreground);
        if (active && Focused)
        {
            // Fokus markiert die Beschriftung, weil ein Akzentrahmen am angekreuzten Kaestchen nicht auffiele.
            int textWidth = Math.Min(Bounds.Width - 40, Label.Length * painter.GlyphWidth + 8);
            surface.FillRectangle(textX - 4, y + Bounds.Y + Bounds.Height - 2, textWidth, 2, UiPainter.Accent);
        }
    }

    /// <summary>Haekchen in einem 24x24-Feld ab (x, y); der Einrichtungsassistent nutzt es auch fuer erledigte Schritte.</summary>
    internal static void CheckMark(PixelSurface surface, int x, int y, int color)
    {
        for (int offset = 0; offset < 3; offset++)
        {
            surface.DrawLine(x + 2, y + 12 + offset, x + 8, y + 18 + offset, color);
            surface.DrawLine(x + 8, y + 18 + offset, x + 20, y + 4 + offset, color);
        }
    }
}
