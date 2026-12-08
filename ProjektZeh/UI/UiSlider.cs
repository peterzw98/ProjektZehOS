using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>Waagerechter Schieberegler 0..100 (etwa fuer Lautstaerken).</summary>
internal sealed class UiSlider : UiControl
{
    private bool dragging;
    private int value;
    /// <summary>Wird nur bei tatsaechlicher Aenderung mit dem neuen Wert gerufen.</summary>
    public Action<int>? Changed { get; set; }

    public int Value
    {
        get => value;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (value == this.value) return;
            this.value = value;
            Changed?.Invoke(value);
        }
    }

    public override void Handle(InputEvent input)
    {
        if (input.Type == InputEventType.Reset) { dragging = false; return; }
        if (!Enabled) return;
        switch (input.Type)
        {
            case InputEventType.PointerDown when input.Button == PointerButtons.Left && Bounds.Contains(input.X, input.Y):
                dragging = true;
                Value = FromX(input.X);
                break;
            case InputEventType.PointerMove when dragging:
                Value = FromX(input.X);
                break;
            case InputEventType.PointerUp when input.Button == PointerButtons.Left:
                if (dragging) Value = FromX(input.X);
                dragging = false;
                break;
            case InputEventType.KeyDown when Focused:
                if (input.KeyCode == (byte)PhysicalKey.Left) Value -= 5;
                else if (input.KeyCode == (byte)PhysicalKey.Right) Value += 5;
                else if (input.KeyCode == (byte)PhysicalKey.Home) Value = 0;
                else if (input.KeyCode == (byte)PhysicalKey.End) Value = 100;
                break;
        }
    }

    // Linker Rand 0, rechter Rand (letztes Pixel) 100; ausserhalb geklemmt.
    private int FromX(int x) => Bounds.Width <= 1 ? 0 : (int)(((long)x - Bounds.X) * 100 / (Bounds.Width - 1));

    protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        int left = x + Bounds.X, top = y + Bounds.Y;
        bool highlighted = active && Focused && Enabled;
        if (highlighted)
            UiPainter.RoundFrame(surface, left, top, Bounds.Width, Bounds.Height, 8, 2, UiPainter.Accent, UiPainter.Background);
        int track = top + Bounds.Height / 2 - 2;
        int filled = (Bounds.Width - 1) * value / 100;
        UiPainter.RoundRect(surface, left, track, Bounds.Width, 4, 2, UiPainter.Border);
        UiPainter.RoundRect(surface, left, track, filled + 1, 4, 2, Enabled ? UiPainter.Accent : UiPainter.Secondary);
        int knob = Math.Min(Bounds.Height, 16);
        // Knopf bei 0 und 100 ganz in der Flaeche halten, nicht zur Haelfte abschneiden.
        UiPainter.RoundFrame(surface, left + Math.Clamp(filled - knob / 2, 0, Math.Max(0, Bounds.Width - knob)), top + (Bounds.Height - knob) / 2, knob, knob, knob / 2, 2,
            Enabled ? UiPainter.Accent : UiPainter.Secondary, UiPainter.Background);
    }
}
