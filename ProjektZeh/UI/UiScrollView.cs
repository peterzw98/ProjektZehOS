using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>
/// Verschiebt eine Gruppe von Steuerelementen senkrecht. Die Seite legt deren Bounds in Inhaltskoordinaten fest: Y ab 0 an der Oberkante
/// der Ansicht, X wie die Ansicht selbst im Fensterinhalt. Kinder kommen ueber UiPanel.Add(item, view) hinzu; Fokus, Tab und Klicks
/// verteilt das Panel, die Ansicht zeichnet sie (der Besitzer ruft view.Draw) und rollt mit dem Mausrad, auch ueber einem Kind.
/// Grenzen: nur senkrecht; der Balken zeigt die Lage, ist aber weder anklickbar noch ziehbar; die Ansicht fuellt keinen Hintergrund.
/// </summary>
internal sealed class UiScrollView : UiControl
{
    private readonly List<UiControl> children = [];
    private int offset;
    // Zeilenhoehe wie UiList (Schrifthoehe + 4); vor dem ersten Zeichnen die der Standardschrift.
    private int lineHeight = 20;

    /// <summary>Gesamthoehe des Inhalts in Pixeln; setzt die Seite beim Layout.</summary>
    public int ContentHeight { get; set; }

    /// <summary>0 .. max(0, ContentHeight - Bounds.Height). Beim Lesen geklemmt, damit nach einem Layout mit kleinerem Inhalt
    /// oder groesserer Ansicht kein Versatz ueber das Ende hinaus bleibt.</summary>
    public int Offset => Math.Clamp(offset, 0, MaximumOffset);

    private int MaximumOffset => Math.Max(0, ContentHeight - Math.Max(0, Bounds.Height));

    /// <summary>Die ueber UiPanel.Add(item, view) angemeldeten Kinder in Anmeldereihenfolge.</summary>
    internal IReadOnlyList<UiControl> Children => children;

    /// <summary>Nur fuer UiPanel.Add(item, view); ein zweites Anmelden desselben Kindes zeichnet es nicht doppelt.</summary>
    internal void Attach(UiControl item)
    {
        if (!children.Contains(item)) children.Add(item);
    }

    /// <summary>Eine deaktivierte Ansicht oder eine ohne aktives Kind (verborgene Seite) rollt nicht und verteilt keine Klicks.</summary>
    internal bool Accepts => Enabled && children.Exists(item => item.Enabled);

    /// <summary>Zeigerposition im Fensterinhalt in Inhaltskoordinaten; nur Y verschiebt sich.</summary>
    internal int ContentY(int y) => (int)Math.Clamp((long)y + Offset - Bounds.Y, int.MinValue, int.MaxValue);

    /// <summary>Aktives Kind unter dem Zeiger; nur innerhalb der sichtbaren Flaeche, damit verdeckte Kinder keine Klicks bekommen.</summary>
    internal UiControl? HitTest(int x, int y)
    {
        if (!Accepts || !Bounds.Contains(x, y)) return null;
        int contentY = ContentY(y);
        foreach (var item in children)
            if (item.Enabled && item.Bounds.Contains(x, contentY)) return item;
        return null;
    }

    /// <summary>Bringt item ganz ins Bild; ist es hoeher als die Ansicht, steht seine Oberkante oben.</summary>
    public void ScrollTo(UiControl item)
    {
        ArgumentNullException.ThrowIfNull(item);
        long top = item.Bounds.Y, bottom = (long)item.Bounds.Y + item.Bounds.Height;
        long current = Offset;
        if (bottom > current + Bounds.Height) current = bottom - Bounds.Height;
        if (top < current) current = top;
        offset = (int)Math.Clamp(current, 0, MaximumOffset);
    }

    public override void Handle(InputEvent value)
    {
        if (value.Type != InputEventType.PointerScroll) return;
        // Wie UiList: ein positives Raster rollt nach oben, je Raster drei Zeilen.
        long next = Offset - (long)value.ScrollDelta * 3 * lineHeight;
        offset = (int)Math.Clamp(next, 0, MaximumOffset);
    }

    protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        lineHeight = painter.GlyphHeight + 4;
        int shown = Offset;
        // UiControl.Draw hat schon auf Bounds beschnitten; jedes Kind beschneidet zusaetzlich auf seine eigenen Bounds.
        int top = y + Bounds.Y - shown;
        foreach (var item in children)
        {
            if ((long)item.Bounds.Y + item.Bounds.Height <= shown || item.Bounds.Y >= (long)shown + Bounds.Height) continue;
            item.Draw(surface, painter, x, top, active);
        }
        // Balken wie im Kachelraster; Spur und Griff in Pixeln statt Zeilen.
        var (thumbTop, thumbHeight) = UiTileGrid.Thumb(Bounds.Height - 8, ContentHeight, Bounds.Height, shown);
        if (thumbHeight <= 0) return;
        int barLeft = x + Bounds.X + Bounds.Width - UiTileGrid.ScrollbarWidth + 2, barTop = y + Bounds.Y + 4;
        UiPainter.RoundRect(surface, barLeft, barTop, 4, Bounds.Height - 8, 2, UiPainter.Muted);
        UiPainter.RoundRect(surface, barLeft, barTop + thumbTop, 4, thumbHeight, 2, UiPainter.Accent);
    }
}
