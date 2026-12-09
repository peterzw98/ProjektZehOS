using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit G6: UiScrollView und UiPanel.Add(item, view).</summary>
[TestClass]
[DoNotParallelize]
public sealed class UiScrollViewTests
{
    private static readonly UiPainter Painter = new(new byte[4096], 8, 16);

    // Ansicht 200x100 bei y = 50 im Fensterinhalt; ein Mausraster rollt 3 Zeilen zu 20 px.
    private static UiScrollView View(int contentHeight) => new() { Bounds = new(10, 50, 200, 100), ContentHeight = contentHeight };

    private static InputEvent Scroll(int delta, int x = 50, int y = 60) => new(InputEventType.PointerScroll, X: x, Y: y, ScrollDelta: delta);

    private static InputEvent Click(int x, int y) => new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left);

    [TestMethod]
    public void Scroll_ClampsAtEnds()
    {
        var view = View(300);
        view.Handle(Scroll(1));
        Assert.AreEqual(0, view.Offset, "nach oben ueber den Anfang");
        view.Handle(Scroll(-1));
        Assert.AreEqual(60, view.Offset, "drei Zeilen zu 20 px");
        view.Handle(Scroll(-100));
        Assert.AreEqual(200, view.Offset, "ContentHeight - Bounds.Height");
        view.Handle(Scroll(int.MinValue));
        Assert.AreEqual(200, view.Offset, "kein Ueberlauf");
        view.Handle(Scroll(int.MaxValue));
        Assert.AreEqual(0, view.Offset);
        // Ein kuerzerer Inhalt nach neuem Layout klemmt den Versatz sofort.
        view.Handle(Scroll(-100));
        view.ContentHeight = 150;
        Assert.AreEqual(50, view.Offset);
    }

    [TestMethod]
    public void ContentFits_NoScrollbar_OffsetStaysZero()
    {
        var view = View(100);
        view.Handle(Scroll(-5));
        Assert.AreEqual(0, view.Offset);
        var pixels = new int[300 * 200];
        view.Draw(new PixelSurface(300, 200, pixels), Painter, 0, 0, true);
        Assert.IsTrue(Array.TrueForAll(pixels, pixel => pixel == 0), "ohne Kinder und ohne Balken bleibt die Flaeche unberuehrt");

        var scrolling = View(300);
        scrolling.Draw(new PixelSurface(300, 200, pixels), Painter, 0, 0, true);
        // Balken 10 px am rechten Rand: Spur ab x = 10 + 200 - 10 + 2.
        Assert.AreEqual(UiPainter.Accent, pixels[60 * 300 + 203], "Griff oben im Balken");
        Assert.AreEqual(0, pixels[60 * 300 + 150], "links vom Balken nichts");
    }

    [TestMethod]
    public void Click_HitsChildAtScrolledPosition()
    {
        var panel = new UiPanel();
        var view = View(400);
        int pressed = 0;
        var top = new UiButton("Oben", () => { }) { Bounds = new(20, 0, 100, 30) };
        var lower = new UiButton("Unten", () => pressed++) { Bounds = new(20, 200, 100, 30) };
        panel.Add(top, view);
        panel.Add(lower, view);
        view.Handle(Scroll(-3));                       // 180 px
        Assert.AreEqual(180, view.Offset);
        // lower liegt jetzt bei 50 + 200 - 180 = 70 im Fensterinhalt.
        panel.Handle(Click(40, 75));
        panel.Handle(new(InputEventType.PointerUp, X: 40, Y: 75, Button: PointerButtons.Left));
        Assert.AreSame(lower, panel.Focused);
        Assert.AreEqual(1, pressed);
        // Dieselbe Fensterstelle ohne Versatz (y 0..30 im Inhalt) traefe top; unverschoben darf dort nichts reagieren.
        panel.Handle(Click(40, 15));
        Assert.IsNull(panel.Focused);
    }

    [TestMethod]
    public void Click_OnHiddenChild_Ignored()
    {
        var panel = new UiPanel();
        var view = View(400);
        int pressed = 0;
        var hidden = new UiButton("Verdeckt", () => pressed++) { Bounds = new(20, 150, 100, 30) };
        var other = new UiButton("Sichtbar", () => { }) { Bounds = new(20, 0, 100, 30) };
        panel.Add(other, view);
        panel.Add(hidden, view);
        // Ohne Versatz liegt hidden bei y 200..230, unterhalb der Ansicht (50..150); seine Inhaltskoordinaten treffen sonst niemanden.
        panel.Handle(Click(40, 210));
        panel.Handle(new(InputEventType.PointerUp, X: 40, Y: 210, Button: PointerButtons.Left));
        Assert.AreEqual(0, pressed);
        Assert.IsNull(panel.Focused);
        // Auch ein Klick, der nach Inhaltskoordinaten (ohne Ansicht) traefe, geht ins Leere.
        panel.Handle(Click(40, 160));
        Assert.AreEqual(0, pressed);
        Assert.AreEqual(0, view.Offset);
        // Deaktiviert (verborgene Seite): weder Klick noch Rollen.
        panel.Handle(Click(40, 60));
        Assert.AreSame(other, panel.Focused);
        other.Enabled = hidden.Enabled = false;
        panel.Handle(Click(40, 60));
        Assert.IsNull(panel.Focused);
        panel.Handle(Scroll(-1));
        Assert.AreEqual(0, view.Offset);
    }

    [TestMethod]
    public void ScrollTo_BringsChildIntoView()
    {
        var view = View(500);
        var low = new UiButton("Tief", () => { }) { Bounds = new(20, 300, 100, 30) };
        var high = new UiButton("Hoch", () => { }) { Bounds = new(20, 40, 100, 30) };
        var tall = new UiButton("Gross", () => { }) { Bounds = new(20, 350, 100, 140) };
        view.ScrollTo(low);
        Assert.AreEqual(230, view.Offset, "Unterkante buendig");
        view.ScrollTo(low);
        Assert.AreEqual(230, view.Offset, "schon sichtbar: keine Bewegung");
        view.ScrollTo(high);
        Assert.AreEqual(40, view.Offset, "Oberkante buendig");
        view.ScrollTo(tall);
        Assert.AreEqual(350, view.Offset, "hoeher als die Ansicht: Oberkante oben");
        view.ScrollTo(new UiButton("Ende", () => { }) { Bounds = new(20, 480, 100, 100) });
        Assert.AreEqual(400, view.Offset, "geklemmt auf ContentHeight - Bounds.Height");
        Assert.ThrowsException<ArgumentNullException>(() => view.ScrollTo(null!));
    }

    [TestMethod]
    public void Draw_ClipsChildrenToBounds()
    {
        var panel = new UiPanel();
        var view = new UiScrollView { Bounds = new(0, 50, 100, 60), ContentHeight = 400 };
        // Zeichnet die ganze Flaeche ihrer Bounds; ragt oben und unten ueber die Ansicht hinaus.
        var child = new Fill { Bounds = new(0, 0, 80, 400) };
        panel.Add(child, view);
        view.Handle(Scroll(-1));
        Assert.AreEqual(60, view.Offset);
        var pixels = new int[120 * 200];
        Array.Fill(pixels, 7);
        view.Draw(new PixelSurface(120, 200, pixels), Painter, 0, 0, true);
        for (int row = 0; row < 200; row++)
        {
            bool inside = row >= 50 && row < 110;
            Assert.AreEqual(inside ? Fill.Color : 7, pixels[row * 120 + 40], "Zeile " + row);
        }
        Assert.AreEqual(7, pixels[80 * 120 + 85], "rechts vom Kind, links vom Balken");
        // Mit Fensterursprung: verschoben um x/y, weiterhin beschnitten.
        Array.Fill(pixels, 7);
        view.Draw(new PixelSurface(120, 200, pixels), Painter, 5, 20, true);
        Assert.AreEqual(7, pixels[69 * 120 + 40]);
        Assert.AreEqual(Fill.Color, pixels[70 * 120 + 40]);
        Assert.AreEqual(Fill.Color, pixels[129 * 120 + 40]);
        Assert.AreEqual(7, pixels[130 * 120 + 40]);
    }

    [TestMethod]
    public void Panel_DoesNotDrawScrolledChildTwice()
    {
        var panel = new UiPanel();
        var view = View(300);
        var scrolled = new Fill { Bounds = new(20, 0, 50, 20) };
        var plain = new Fill { Bounds = new(100, 0, 50, 20) };
        panel.Add(scrolled, view);
        panel.Add(plain);
        // Doppelt anmelden zeichnet trotzdem nur einmal.
        panel.Add(scrolled, view);
        var surface = new PixelSurface(300, 200, new int[300 * 200]);
        panel.Draw(surface, Painter, 0, 0, true);
        Assert.AreEqual(0, scrolled.Draws, "das Panel zeichnet Kinder der Ansicht nicht");
        Assert.AreEqual(1, plain.Draws);
        view.Draw(surface, Painter, 0, 0, true);
        Assert.AreEqual(1, scrolled.Draws);
        Assert.AreEqual(1, plain.Draws, "die Ansicht zeichnet nur ihre Kinder");
        // Ganz verdeckte Kinder zeichnet die Ansicht nicht.
        view.Handle(Scroll(-1));
        view.Draw(surface, Painter, 0, 0, true);
        Assert.AreEqual(1, scrolled.Draws);
    }

    [TestMethod]
    public void Panel_Tab_IntoHiddenChild_ScrollsItIntoView()
    {
        var panel = new UiPanel();
        var view = View(400);
        var first = new UiTextBox(10) { Bounds = new(20, 0, 100, 30) };
        var second = new UiTextBox(10) { Bounds = new(20, 250, 100, 30) };
        panel.Add(first, view);
        panel.Add(second, view);
        Assert.AreEqual(0, view.Offset);
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.AreSame(second, panel.Focused);
        Assert.AreEqual(180, view.Offset);
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.AreSame(first, panel.Focused);
        Assert.AreEqual(0, view.Offset);
        // Fokus durch den Besitzer rollt ebenso.
        panel.Focus(second);
        Assert.AreEqual(180, view.Offset);
    }

    [TestMethod]
    public void Panel_DragInsideScrolledTextBox_UsesShiftedCoordinates()
    {
        var panel = new UiPanel();
        var view = View(400);
        var box = new UiTextBox(40) { Bounds = new(20, 200, 180, 30) };
        panel.Add(new UiButton("Oben", () => { }) { Bounds = new(20, 0, 100, 30) }, view);
        panel.Add(box, view);
        box.SetText("hallo welt");
        view.Handle(Scroll(-3));
        Assert.AreEqual(180, view.Offset);
        // Das Feld liegt bei y 70..100 im Fensterinhalt; Text beginnt bei x 20 + 6.
        panel.Handle(Click(26 + 2 * 8, 80));
        Assert.AreSame(box, panel.Focused);
        Assert.AreEqual(180, view.Offset, "sichtbares Feld: kein Rollen beim Klick");
        panel.Handle(new(InputEventType.PointerMove, X: 26 + 7 * 8, Y: 80));
        panel.Handle(new(InputEventType.PointerUp, X: 26 + 7 * 8, Y: 80, Button: PointerButtons.Left));
        Assert.AreEqual("llo w", box.SelectedText);
        Assert.AreEqual(7, box.Cursor);
    }

    [TestMethod]
    public void Panel_DragInsideScrolledMultilineBox_FollowsRows()
    {
        var panel = new UiPanel();
        var view = View(400);
        var box = new UiTextBox(100, multiline: true) { Bounds = new(20, 200, 180, 80) };
        panel.Add(box, view);
        box.SetText("eins\nzwei\ndrei");
        // Das erste Kind bekommt beim Hinzufuegen den Fokus, und der Fokus rollt es ganz ins Bild (Unterkante 280 - 100).
        Assert.AreSame(box, panel.Focused);
        Assert.AreEqual(180, view.Offset);
        // Mehrzeilige Felder ordnen ihre Zeilen beim Zeichnen; das uebernimmt hier die Ansicht.
        view.Draw(new PixelSurface(300, 200, new int[300 * 200]), Painter, 0, 0, true);
        // Zeile 0 bei Fenster-y 50 + 200 - 180 + 6 = 76, Zeile 1 bei 92.
        panel.Handle(Click(26, 78));
        panel.Handle(new(InputEventType.PointerMove, X: 26 + 2 * 8, Y: 94));
        Assert.AreEqual("eins\nzw", box.SelectedText, "Zeile aus der verschobenen Y-Koordinate");
    }

    [TestMethod]
    public void Panel_Add_WithoutView_AsBefore()
    {
        var panel = new UiPanel();
        var view = View(400);
        int pressed = 0;
        var plain = new UiButton("Normal", () => pressed++) { Bounds = new(20, 160, 100, 30) };
        var scrolled = new Fill { Bounds = new(20, 0, 100, 30) };
        panel.Add(scrolled, view);
        panel.Add(plain);
        view.Handle(Scroll(-1));
        // Ohne Ansicht: Bounds im Fensterinhalt, unabhaengig vom Versatz der Ansicht.
        panel.Handle(Click(40, 170));
        panel.Handle(new(InputEventType.PointerUp, X: 40, Y: 170, Button: PointerButtons.Left));
        Assert.AreSame(plain, panel.Focused);
        Assert.AreEqual(1, pressed);
        Assert.AreEqual(60, view.Offset, "Fokus ohne Ansicht rollt nichts");
        var surface = new PixelSurface(300, 250, new int[300 * 250]);
        panel.Draw(surface, Painter, 0, 0, true);
        Assert.AreEqual(0, scrolled.Draws);
        // Mausrad ueber einem gewoehnlichen Steuerelement erreicht es weiter direkt.
        var list = new UiList { Bounds = new(20, 200, 100, 40) };
        panel.Add(list);
        list.SetItems(["a", "b", "c", "d", "e", "f", "g", "h"]);
        panel.Handle(Scroll(-1, 40, 210));
        Assert.AreEqual(60, view.Offset);
    }

    /// <summary>Fuellt seine Bounds und zaehlt die Zeichenaufrufe.</summary>
    private sealed class Fill : UiControl
    {
        public const int Color = 0x123456;
        public int Draws { get; private set; }
        public override void Handle(InputEvent value) { }
        protected override void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active)
        {
            Draws++;
            surface.FillRectangle(x + Bounds.X, y + Bounds.Y, Bounds.Width, Bounds.Height, Color);
        }
    }
}
