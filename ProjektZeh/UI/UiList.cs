using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

internal sealed class UiList : UiControl
{
    private string[] items = [];
    private int first;
    private int visible = 1;
    private int rowHeight = 20;
    private int clicked = -1;
    private long clickedAt;
    private bool followSelection = true;
    public bool DoubleClick { get; set; }
    /// <summary>Optionales Symbol je Eintrag, parallel zu den Eintraegen.</summary>
    public AppIcon[]? Icons { get; set; }
    public int RowPadding { get; set; } = 4;
    /// <summary>Ohne Rahmen, etwa als Seitenleiste; der Fokus bleibt an der Auswahl sichtbar.</summary>
    public bool Framed { get; set; } = true;
    public Func<long> GetMilliseconds { get; set; } = () => Environment.TickCount64;
    public int SelectedIndex { get; private set; } = -1;
    public Action? Activated { get; set; }
    public int Count => items.Length;

    public void SetItems(string[] values)
    {
        items = values;
        first = 0;
        SelectedIndex = items.Length == 0 ? -1 : 0;
        clicked = -1;
        followSelection = true;
    }

    public void Select(int index)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(index, -1);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, items.Length);
        SelectedIndex = index;
        clicked = -1;
        followSelection = true;
    }

    /// <summary>Eintrag an einer Position (relativ zum Fensterinhalt wie Bounds), -1 ausserhalb der Eintraege; beruecksichtigt den Bildlauf.</summary>
    public int IndexAt(int x, int y)
    {
        if (!Bounds.Contains(x, y) || y < Bounds.Y + 4) return -1;
        int row = (y - Bounds.Y - 4) / rowHeight;
        return row < visible && first + row < items.Length ? first + row : -1;
    }

    public override void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset) { clicked = -1; return; }
        if (items.Length == 0) return;
        if (value.Type == InputEventType.PointerScroll)
        {
            first = (int)Math.Clamp(first - (long)value.ScrollDelta * 3, 0, Math.Max(0, items.Length - visible));
            clicked = -1;
            followSelection = false;
            return;
        }
        if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Left)
        {
            int hit = IndexAt(value.X, value.Y);
            if (hit >= 0)
            {
                SelectedIndex = hit;
                followSelection = true;
                long now = GetMilliseconds();
                bool activate = DoubleClick && clicked == SelectedIndex && now >= clickedAt && now - clickedAt <= 450;
                clicked = activate ? -1 : SelectedIndex;
                clickedAt = now;
                if (activate) Activated?.Invoke();
            }
            else clicked = -1;
        }
        if (value.Type != InputEventType.KeyDown || value.IsTextKey) return;
        int delta = (PhysicalKey)value.KeyCode switch
        {
            PhysicalKey.Up => -1, PhysicalKey.Down => 1,
            PhysicalKey.PageUp => -visible, PhysicalKey.PageDown => visible,
            PhysicalKey.Home => -items.Length, PhysicalKey.End => items.Length,
            _ => 0
        };
        if (delta != 0) { SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, items.Length - 1); clicked = -1; followSelection = true; }
        if (value.KeyCode == (byte)PhysicalKey.Enter && !value.IsRepeat) Activated?.Invoke();
    }

    protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        if (Framed) UiPainter.Frame(surface, Bounds, x, y, Focused && active);
        rowHeight = painter.GlyphHeight + RowPadding;
        visible = Math.Max(1, (Bounds.Height - 8) / rowHeight);
        if (followSelection && SelectedIndex >= 0) first = Math.Clamp(first, Math.Max(0, SelectedIndex - visible + 1), SelectedIndex);
        first = Math.Clamp(first, 0, Math.Max(0, items.Length - visible));
        int indent = Icons == null ? 12 : 44;
        for (int row = 0; row < Math.Min(visible, items.Length - first); row++)
        {
            int top = y + Bounds.Y + 4 + row * rowHeight;
            bool selected = first + row == SelectedIndex;
            if (selected)
            {
                surface.FillRectangle(x + Bounds.X + 4, top, Bounds.Width - 8, rowHeight, UiPainter.Selection);
                if (!Framed && Focused && active) surface.FillRectangle(x + Bounds.X + 4, top, 3, rowHeight, UiPainter.Accent);
            }
            if (Icons != null && first + row < Icons.Length)
                AppIcons.Draw(surface, Icons[first + row], x + Bounds.X + 14, top + (rowHeight - AppIcons.Size) / 2, UiPainter.Accent);
            painter.Text(surface, items[first + row], x + Bounds.X + indent, top + RowPadding / 2, Bounds.Width - indent - 8,
                selected ? UiPainter.Foreground : null);
        }
    }
}
