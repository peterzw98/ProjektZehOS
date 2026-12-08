using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
[DoNotParallelize]
public sealed class UiTests
{
    [TestMethod]
    public void Panel_TabShiftTabAndDisabledControls_KeepOneFocus()
    {
        var panel = new UiPanel();
        var first = new UiTextBox(20);
        var disabled = new UiButton("Aus", () => Assert.Fail()) { Enabled = false };
        var last = new UiTextBox(20);
        panel.Add(first); panel.Add(disabled); panel.Add(last);
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.AreSame(last, panel.Focused);
        panel.Handle(new(InputEventType.Text, Character: 'z'));
        Assert.AreEqual("z", last.Text);
        Assert.AreEqual("", first.Text);
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.AreSame(first, panel.Focused);
        Assert.IsFalse(last.Focused);
        panel.Handle(new(InputEventType.Reset));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Tab));
        Assert.AreSame(last, panel.Focused);
    }

    [TestMethod]
    public void Button_CaptureReleaseOutsideAndReset_DoNotActivate()
    {
        int activated = 0;
        var button = new UiButton("Los", () => activated++) { Bounds = new(10, 10, 80, 40) };
        var panel = new UiPanel(); panel.Add(button);
        panel.Handle(new(InputEventType.PointerDown, X: 20, Y: 20, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.PointerUp, X: 200, Y: 20, Button: PointerButtons.Left));
        Assert.AreEqual(0, activated);
        panel.Handle(new(InputEventType.PointerDown, X: 20, Y: 20, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.Reset));
        panel.Handle(new(InputEventType.PointerUp, X: 20, Y: 20, Button: PointerButtons.Left));
        Assert.AreEqual(0, activated);
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter, IsRepeat: true));
        Assert.AreEqual(1, activated);
    }

    [TestMethod]
    public void TextBuffer_MultilineEditingAndLimit_PreserveCursorAndBoundaries()
    {
        var buffer = new TextBuffer(8, true);
        buffer.SetText("ab\nxyz");
        buffer.MoveTo(2);
        buffer.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        Assert.AreEqual(5, buffer.Cursor);
        buffer.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Up));
        Assert.AreEqual(2, buffer.Cursor);
        buffer.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        buffer.Handle(new(InputEventType.Text, Character: 'c'));
        Assert.AreEqual("ab\nc\nxyz", buffer.Text);
        Assert.IsFalse(buffer.Handle(new(InputEventType.Text, Character: 'd')));
        buffer.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Backspace));
        Assert.AreEqual("ab\n\nxyz", buffer.Text);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => buffer.SetText("123456789"));
        Assert.AreEqual("ab\n\nxyz", buffer.Text);
    }

    [TestMethod]
    public void TextBox_SelectAllReplaceAndNumLockText_DoNotApplyNavigationTwice()
    {
        var panel = new UiPanel(); var box = new UiTextBox(20); panel.Add(box);
        box.SetText("alt");
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: 30));
        panel.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
        panel.Handle(new(InputEventType.Text, Character: '9'));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Home, IsTextKey: true));
        panel.Handle(new(InputEventType.Text, Character: '7'));
        Assert.AreEqual("97", box.Text);
        Assert.AreEqual(2, box.Cursor);
    }

    [TestMethod]
    public void TextView_ReflowScrollAndReadOnly_PreserveTextAndClip()
    {
        var box = new UiTextBox(1000, true, true) { Bounds = new(4, 4, 60, 52) };
        box.SetText(string.Join('\n', new string[40]).Replace("\n", "abcdefgh\n", StringComparison.Ordinal));
        var painter = new UiPainter(new byte[4096], 8, 16);
        int[] pixels = new int[100 * 100];
        var surface = new PixelSurface(100, 100, pixels);
        string before = box.Text;
        box.Draw(surface, painter, 0, 0, true);
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.PageDown));
        box.Handle(new(InputEventType.Text, Character: 'x'));
        box.Draw(surface, painter, 0, 0, true);
        Assert.IsTrue(box.FirstRow > 0);
        Assert.AreEqual(before, box.Text);
        Assert.AreEqual(0, pixels[3 * 100 + 4]);
        box.SetText("kurz");
        box.Handle(new(InputEventType.PointerDown, X: 10, Y: 10, Button: PointerButtons.Left));
        box.Draw(surface, painter, 0, 0, true);
        Assert.AreEqual(0, box.FirstRow);
    }

    [TestMethod]
    public void TextBox_SelectionNavigationAndNestedClip_PreserveTextAndParentClip()
    {
        var box = new UiTextBox(20) { Bounds = new(0, 0, 4, 4) };
        box.SetText("alt"); box.SelectAll();
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Left));
        box.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.AreEqual("xalt", box.Text);
        int[] pixels = new int[100];
        var surface = new PixelSurface(10, 10, pixels);
        surface.SetClip(2, 2, 4, 4);
        box.Draw(surface, new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        Assert.AreEqual((2, 2, 4, 4), surface.Clip);
        Assert.AreEqual(0, pixels[1 * 10 + 2]);
        Assert.AreEqual(0, pixels[4 * 10 + 2]);
    }

    [TestMethod]
    public void TextBox_VerticalNavigation_FollowsVisibleWrappedRows()
    {
        var box = new UiTextBox(40, true) { Bounds = new(0, 0, 60, 80) };
        box.SetText("abcdefghij");
        box.Draw(new PixelSurface(60, 80, new int[4800]), new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        for (int index = 0; index < 7; index++) box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Up));
        Assert.AreEqual(1, box.Cursor);
        box.Handle(new(InputEventType.Text, Character: 'X'));
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Down));
        box.Handle(new(InputEventType.Text, Character: 'Y'));
        Assert.AreEqual("aXbcdefgYhij", box.Text);
    }

    [TestMethod]
    public void List_EmptyAndScrolledSelection_ActivateExactlyOneEntry()
    {
        var list = new UiList { Bounds = new(0, 0, 120, 60) };
        int activated = 0; list.Activated = () => activated++;
        list.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(0, activated);
        list.SetItems(["a", "b", "c", "d"]);
        list.Draw(new PixelSurface(120, 60, new int[7200]), new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        list.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.End));
        list.Draw(new PixelSurface(120, 60, new int[7200]), new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        list.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(3, list.SelectedIndex);
        Assert.AreEqual(1, activated);
    }

    [TestMethod]
    public void TextBox_EnterInSingleLine_SubmitsWithoutEditing()
    {
        int submitted = 0;
        var box = new UiTextBox(20) { Submitted = () => submitted++ };
        box.SetText("ab");
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(1, submitted);
        Assert.AreEqual("ab", box.Text);
    }

    [TestMethod]
    public void TextBox_EnterInMultiline_InsertsLineWithoutSubmitting()
    {
        int submitted = 0;
        var box = new UiTextBox(20, true) { Submitted = () => submitted++ };
        box.SetText("ab");
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(0, submitted);
        Assert.AreEqual("\nab", box.Text);
    }

    [TestMethod]
    public void TileGrid_EnterOnVisibleSelection_ActivatesOnce()
    {
        int activated = 0;
        var grid = new UiTileGrid { Bounds = new(0, 0, 400, 300), Activated = () => activated++ };
        grid.SetItems(["a", "b"]);
        grid.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        grid.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter, IsRepeat: true));
        Assert.AreEqual(1, activated);
    }

    [TestMethod]
    public void TileGrid_EnterOnSelectionOutsideColumnGrid_ActivatesNothing()
    {
        int activated = 0;
        // Ein Platz im spaltenweisen Raster: Eintrag 2 liegt ausserhalb und ist unsichtbar.
        var grid = new UiTileGrid { Bounds = new(0, 0, 104, 100), ColumnMajor = true, Activated = () => activated++ };
        grid.SetItems(["a", "b", "c"]);
        Assert.AreEqual(1, grid.Capacity);
        grid.Select(2);
        grid.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(0, activated);
    }

    [TestMethod]
    public void TileGrid_EnterWithoutSelection_ActivatesNothing()
    {
        int activated = 0;
        var grid = new UiTileGrid { Bounds = new(0, 0, 400, 300), ColumnMajor = true, Activated = () => activated++ };
        grid.SetItems(["a"]);
        grid.Select(-1);
        grid.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter));
        Assert.AreEqual(0, activated);
    }

    [TestMethod]
    public void TileGrid_Thumb_ShowsPositionOnlyWhenRowsOverflow()
    {
        Assert.AreEqual((0, 0), UiTileGrid.Thumb(300, 3, 3, 0));
        Assert.AreEqual((0, 200), UiTileGrid.Thumb(300, 9, 6, 0));
        Assert.AreEqual((100, 200), UiTileGrid.Thumb(300, 9, 6, 3));
        // Zu hoher Zeilenversatz bleibt am Ende der Spur; sehr lange Listen behalten einen greifbaren Griff.
        Assert.AreEqual((100, 200), UiTileGrid.Thumb(300, 9, 6, 99));
        Assert.AreEqual(16, UiTileGrid.Thumb(300, 1000, 3, 0).Height);
    }

    [TestMethod]
    public void TileGrid_ScrollingGrid_ReservesRoomForScrollbar()
    {
        // 2 Kacheln zu 104 Pixeln passen in 216 Pixel nur ohne Rollbalkenstreifen.
        var rows = new UiTileGrid { Bounds = new(0, 0, 216, 300) };
        var columns = new UiTileGrid { Bounds = new(0, 0, 216, 300), ColumnMajor = true };
        rows.SetItems(["a", "b", "c"]);
        columns.SetItems(["a", "b", "c"]);
        Assert.IsTrue(columns.Capacity > rows.Capacity);
    }

    [TestMethod]
    public void TileGrid_Wrap_ShowsWholePackageAppMessageOnTwoLines()
    {
        // Startmenue bei 1024 x 768 mit 16-px-Zeichen: 552 / 16 = 34 Zeichen je Zeile, nichts darf mit ~ gekuerzt werden.
        (string first, string second) = UiTileGrid.Wrap("Es laeuft bereits eine Paket-App; zuerst beenden.", 34);
        Assert.AreEqual("Es laeuft bereits eine Paket-App;", first);
        Assert.AreEqual("zuerst beenden.", second);
    }

    private static (UiPanel Panel, UiSlider Slider, List<int> Changes) Slider(int value = 0, bool enabled = true)
    {
        var slider = new UiSlider { Bounds = new(10, 10, 101, 20), Value = value, Enabled = enabled };
        var changes = new List<int>();
        slider.Changed = changes.Add;
        var panel = new UiPanel(); panel.Add(slider); panel.Focus(slider);
        return (panel, slider, changes);
    }

    [TestMethod]
    public void Slider_KnobAtZeroAndHundred_StaysInsideBounds()
    {
        foreach (int value in new[] { 0, 100 })
        {
            var (_, slider, _) = Slider(value);
            var pixels = new int[130 * 40];
            slider.Draw(new PixelSurface(130, 40, pixels), new UiPainter(new byte[4096], 8, 16), 0, 0, false);
            for (int y = 0; y < 40; y++)
                for (int x = 0; x < 130; x++)
                    if (pixels[y * 130 + x] != 0)
                        Assert.IsTrue(x >= 10 && x < 111, $"Wert {value}: Pixel bei x={x} liegt ausserhalb von 10..110.");
        }
    }

    private static InputEvent Key(PhysicalKey key) => new(InputEventType.KeyDown, KeyCode: (byte)key);

    [TestMethod]
    public void Slider_ClickMiddle_Sets50()
    {
        var (panel, slider, changes) = Slider();
        panel.Handle(new(InputEventType.PointerDown, X: 60, Y: 20, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.PointerUp, X: 60, Y: 20, Button: PointerButtons.Left));
        Assert.AreEqual(50, slider.Value);
        CollectionAssert.AreEqual(new[] { 50 }, changes);
    }

    [TestMethod]
    public void Slider_DragBeyondRight_Clamps100()
    {
        var (panel, slider, changes) = Slider();
        panel.Handle(new(InputEventType.PointerDown, X: 10, Y: 20, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.PointerMove, X: 35, Y: 50));
        Assert.AreEqual(25, slider.Value);
        panel.Handle(new(InputEventType.PointerMove, X: 500, Y: 50));
        panel.Handle(new(InputEventType.PointerUp, X: 500, Y: 50, Button: PointerButtons.Left));
        Assert.AreEqual(100, slider.Value);
        panel.Handle(new(InputEventType.PointerMove, X: 10, Y: 20));
        Assert.AreEqual(100, slider.Value);
        CollectionAssert.AreEqual(new[] { 25, 100 }, changes);
    }

    [TestMethod]
    public void Slider_ArrowRight_Adds5()
    {
        var (panel, slider, _) = Slider(40);
        panel.Handle(Key(PhysicalKey.Right));
        Assert.AreEqual(45, slider.Value);
        slider.Focused = false;
        slider.Handle(Key(PhysicalKey.Right));
        Assert.AreEqual(45, slider.Value);
    }

    [TestMethod]
    public void Slider_ArrowLeftAtZero_StaysZero()
    {
        var (panel, slider, changes) = Slider(3);
        panel.Handle(Key(PhysicalKey.Left));
        panel.Handle(Key(PhysicalKey.Left));
        Assert.AreEqual(0, slider.Value);
        CollectionAssert.AreEqual(new[] { 0 }, changes);
    }

    [TestMethod]
    public void Slider_HomeEnd()
    {
        var (panel, slider, _) = Slider(40);
        panel.Handle(Key(PhysicalKey.End));
        Assert.AreEqual(100, slider.Value);
        panel.Handle(Key(PhysicalKey.Home));
        Assert.AreEqual(0, slider.Value);
    }

    [TestMethod]
    public void Slider_Disabled_Ignores()
    {
        var (_, slider, changes) = Slider(40, enabled: false);
        slider.Focused = true;
        slider.Handle(new(InputEventType.PointerDown, X: 60, Y: 20, Button: PointerButtons.Left));
        slider.Handle(new(InputEventType.PointerMove, X: 100, Y: 20));
        slider.Handle(Key(PhysicalKey.End));
        Assert.AreEqual(40, slider.Value);
        Assert.AreEqual(0, changes.Count);
    }

    [TestMethod]
    public void Slider_SameValue_DoesNotRaiseChanged()
    {
        var (panel, slider, changes) = Slider(100);
        slider.Value = 100;
        slider.Value = 250;
        panel.Handle(Key(PhysicalKey.End));
        panel.Handle(new(InputEventType.PointerDown, X: 110, Y: 20, Button: PointerButtons.Left));
        Assert.AreEqual(100, slider.Value);
        Assert.AreEqual(0, changes.Count);
    }
}
