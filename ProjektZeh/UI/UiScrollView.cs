using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>
/// Verschiebt eine Gruppe von Steuerelementen senkrecht. Die Seite legt deren Bounds in Inhaltskoordinaten (ab 0) fest.
/// Handle: PointerScroll 3 Zeilen je Raster. DrawContent: Kinder mit y - Offset, auf Bounds beschnitten; Balken 10 px rechts wie UiTileGrid.
/// Vertrag Bedienbarkeit G0, Verhalten in G6. Huelle: scrollt und zeichnet noch nicht, Offset bleibt 0.
/// </summary>
internal sealed class UiScrollView : UiControl
{
    public int ContentHeight { get; set; }
    /// <summary>0 .. max(0, ContentHeight - Bounds.Height).</summary>
    public int Offset { get; private set; }

    // Huellen ohne Instanzzugriff: Sie bleiben Instanzmitglieder, weil der Vertrag sie so festlegt; G6 fuellt sie und entfernt die Unterdrueckung (CA1822).
#pragma warning disable CA1822
    /// <summary>Bringt item ganz ins Bild.</summary>
    public void ScrollTo(UiControl item) => ArgumentNullException.ThrowIfNull(item);
#pragma warning restore CA1822

    public override void Handle(InputEvent value) { }

    protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active) { }
}
