using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

internal sealed class UiPanel
{
    private readonly List<UiControl> controls = [];
    // Gleich lang wie controls: die Ansicht eines Kindes aus Add(item, view), sonst null.
    private readonly List<UiScrollView?> views = [];
    private UiControl? captured;
    private bool leftShift;
    private bool rightShift;
    private bool control;
    public UiControl? Focused { get; private set; }

    public void Add(UiControl item) => AddControl(item, null);

    /// <summary>Das Kind nimmt an Tab und Fokus des Panels teil; Zeichnen und Zeiger laufen ueber die Ansicht
    /// (Trefferpruefung mit Y + view.Offset - view.Bounds.Y, auch fuer das gefangene Steuerelement bei PointerMove/Up).
    /// Draw zeichnet solche Kinder nicht selbst, das tut view.Draw beim Besitzer; das Mausrad ueber der Ansicht rollt die Ansicht.
    /// Nach einem Fokuswechsel ruft das Panel view.ScrollTo(kind).</summary>
    public void Add(UiControl item, UiScrollView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        AddControl(item, view);
    }

    private void AddControl(UiControl item, UiScrollView? view)
    {
        ArgumentNullException.ThrowIfNull(item);
        view?.Attach(item);
        controls.Add(item);
        views.Add(view);
        if (Focused == null && item.Enabled) Focus(item);
    }

    private UiScrollView? ViewOf(UiControl item)
    {
        int index = controls.IndexOf(item);
        return index < 0 ? null : views[index];
    }

    public void Focus(UiControl? item)
    {
        if (Focused == item) return;
        if (Focused != null) { Focused.Handle(new(InputEventType.Reset)); Focused.Focused = false; }
        Focused = item;
        if (item != null) item.Focused = true;
        if (item != null) ViewOf(item)?.ScrollTo(item);
        // Gehaltenes Umschalt gilt auch im neuen Feld (Umschalt+Tab, Klick mit Umschalt), sonst erweitert erst ein erneutes Druecken.
        if (item is UiTextBox box) box.SetShift(leftShift, rightShift);
    }

    public void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset)
        {
            captured = null;
            leftShift = rightShift = control = false;
            foreach (var item in controls) item.Handle(value);
            return;
        }
        if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp)
        {
            bool down = value.Type == InputEventType.KeyDown;
            if (value.KeyCode == (byte)PhysicalKey.LeftShift) leftShift = down;
            if (value.KeyCode == (byte)PhysicalKey.RightShift) rightShift = down;
            if (value.KeyCode == (byte)PhysicalKey.Control) control = down;
            if (down && value.KeyCode == (byte)PhysicalKey.Tab)
            {
                int index = Focused == null ? -1 : controls.IndexOf(Focused);
                int direction = leftShift || rightShift ? -1 : 1;
                for (int i = 0; i < controls.Count; i++)
                {
                    index = (index + direction + controls.Count) % controls.Count;
                    if (controls[index].Enabled) { Focus(controls[index]); break; }
                }
                return;
            }
            // Strg+Buchstabe liefert nur KeyDown ohne Textzeichen (Befund G7); Scancodes A=30, C=46, X=45, V=47,
            // Z=21 und Y=44 nach der Beschriftung der deutschen Tastatur (F8, FE7).
            if (control && down && Focused is UiTextBox box && value.KeyCode is 21 or 30 or 44 or 45 or 46 or 47)
            {
                switch (value.KeyCode)
                {
                    case 30: box.SelectAll(); break;
                    case 46: box.Copy(); break;
                    case 45: box.Cut(); break;
                    case 21: box.Undo(); break;
                    case 44: box.Redo(); break;
                    default: box.Paste(); break;
                }
                return;
            }
        }
        if (value.Type == InputEventType.PointerScroll)
        {
            for (int index = 0; index < controls.Count; index++)
            {
                var item = controls[index];
                if (views[index] is { } view)
                {
                    if (view.Accepts && view.Bounds.Contains(value.X, value.Y)) { view.Handle(value); return; }
                    continue;
                }
                if (item.Enabled && item.Bounds.Contains(value.X, value.Y)) { item.Handle(value); return; }
            }
            return;
        }
        if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Left)
        {
            captured = null;
            for (int index = 0; index < controls.Count; index++)
            {
                var item = controls[index];
                var view = views[index];
                if (view == null ? !item.Enabled || !item.Bounds.Contains(value.X, value.Y) : view.HitTest(value.X, value.Y) != item) continue;
                // Verschieben vor dem Fokuswechsel: Der Klick trifft die Stelle, die der Benutzer gesehen hat, auch wenn ScrollTo danach rollt.
                var shifted = view == null ? value : value with { Y = view.ContentY(value.Y) };
                Focus(item);
                captured = item;
                item.Handle(shifted);
                return;
            }
            Focus(null);
            return;
        }
        if (value.Type is InputEventType.PointerMove or InputEventType.PointerUp)
        {
            if (captured?.Enabled == true)
                captured.Handle(ViewOf(captured) is { } view ? value with { Y = view.ContentY(value.Y) } : value);
            if (value.Type == InputEventType.PointerUp && value.Button == PointerButtons.Left) captured = null;
            return;
        }
        if (Focused?.Enabled == true) Focused.Handle(value);
    }

    public void Draw(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        for (int index = 0; index < controls.Count; index++)
            if (views[index] == null) controls[index].Draw(surface, painter, x, y, active);
    }
}
