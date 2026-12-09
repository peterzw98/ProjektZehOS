using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps;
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

    // Bedienbarkeit G7: Markierung im TextBuffer.
    private static InputEvent Key(PhysicalKey key, bool isTextKey = false) => new(InputEventType.KeyDown, KeyCode: (byte)key, IsTextKey: isTextKey);

    [TestMethod]
    public void ShiftRight_ExtendsSelection()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abcd");
        buffer.MoveTo(1);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Right), extend: true));
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Right), extend: true));
        Assert.AreEqual(1, buffer.Anchor);
        Assert.AreEqual(3, buffer.Cursor);
        Assert.AreEqual((1, 2), buffer.Selection);
        Assert.AreEqual("bc", buffer.SelectedText);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Home), extend: true));
        Assert.AreEqual("a", buffer.SelectedText);
        Assert.AreEqual(1, buffer.Anchor);
        Assert.IsFalse(buffer.Handle(Key(PhysicalKey.Left), extend: true));
        Assert.AreEqual("a", buffer.SelectedText);
    }

    [TestMethod]
    public void Right_WithoutShift_ClearsSelection()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abcd");
        buffer.Select(1, 2);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Right)));
        Assert.IsFalse(buffer.HasSelection);
        Assert.AreEqual(2, buffer.Cursor);
        Assert.AreEqual(buffer.Cursor, buffer.Anchor);
        Assert.AreEqual("abcd", buffer.Text);
    }

    [TestMethod]
    public void Type_ReplacesSelection()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abcd");
        buffer.Select(3, 1);
        Assert.IsTrue(buffer.Handle(new(InputEventType.Text, Character: 'X'), extend: true));
        Assert.AreEqual("aXd", buffer.Text);
        Assert.AreEqual(2, buffer.Cursor);
        Assert.IsFalse(buffer.HasSelection);
    }

    [TestMethod]
    public void Backspace_DeletesSelectionOnly()
    {
        var buffer = new TextBuffer(20, true);
        buffer.SetText("abcdef");
        buffer.Select(1, 3);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Backspace)));
        Assert.AreEqual("adef", buffer.Text);
        Assert.AreEqual(1, buffer.Cursor);
        buffer.Select(3, 1);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Delete)));
        Assert.AreEqual("af", buffer.Text);
        Assert.AreEqual(1, buffer.Cursor);
        buffer.Select(0, 1);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Enter)));
        Assert.AreEqual("\nf", buffer.Text);
        Assert.AreEqual(1, buffer.Cursor);
    }

    [TestMethod]
    public void Insert_ReplacesSelection_TruncatesAtMaximum()
    {
        var buffer = new TextBuffer(10);
        buffer.SetText("12345678");
        Assert.IsTrue(buffer.Insert("abcde"));
        Assert.AreEqual("12345678ab", buffer.Text);
        Assert.AreEqual(10, buffer.Cursor);
        Assert.IsFalse(buffer.Insert("z"));
        buffer.Select(0, 2);
        Assert.IsTrue(buffer.Insert("xyz"));
        Assert.AreEqual("xy345678ab", buffer.Text);
        Assert.AreEqual(2, buffer.Cursor);
        Assert.IsFalse(buffer.HasSelection);
    }

    [TestMethod]
    public void Insert_SingleLine_DropsLineBreaks()
    {
        var single = new TextBuffer(20);
        Assert.IsTrue(single.Insert("a\r\nb\nc\rd\te\u0001"));
        Assert.AreEqual("a b c d e", single.Text);
        var multi = new TextBuffer(20, true);
        Assert.IsTrue(multi.Insert("a\r\nb\rc\td\u0001"));
        Assert.AreEqual("a\nb\nc\td", multi.Text);
    }

    [TestMethod]
    public void Select_ClampsToLength()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abc");
        buffer.Select(-5, 99);
        Assert.AreEqual(0, buffer.Anchor);
        Assert.AreEqual(3, buffer.Cursor);
        Assert.AreEqual("abc", buffer.SelectedText);
        buffer.ClearSelection();
        Assert.IsFalse(buffer.HasSelection);
        Assert.AreEqual(3, buffer.Cursor);
    }

    [TestMethod]
    public void SetText_ClearsSelection()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abc");
        buffer.Select(0, 2);
        buffer.SetText("xyz");
        Assert.IsFalse(buffer.HasSelection);
        Assert.AreEqual(3, buffer.Anchor);
        Assert.AreEqual(3, buffer.Cursor);
    }

    [TestMethod]
    public void MoveTo_ClearsSelection()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abc");
        buffer.Select(0, 2);
        buffer.MoveTo(1);
        Assert.IsFalse(buffer.HasSelection);
        Assert.AreEqual(1, buffer.Anchor);
    }

    [TestMethod]
    public void Left_WithSelection_GoesToSelectionStart()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abcd");
        buffer.Select(1, 3);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Left)));
        Assert.AreEqual(1, buffer.Cursor);
        Assert.IsFalse(buffer.HasSelection);
        // Auch am Anfang des Textes hebt Links die Markierung auf.
        buffer.Select(3, 0);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Left)));
        Assert.AreEqual(0, buffer.Cursor);
        Assert.IsFalse(buffer.HasSelection);
    }

    [TestMethod]
    public void Right_WithSelection_GoesToSelectionEnd()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abcd");
        buffer.Select(3, 1);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Right)));
        Assert.AreEqual(3, buffer.Cursor);
        Assert.IsFalse(buffer.HasSelection);
    }

    [TestMethod]
    public void UpOnFirstLine_WithSelection_ClearsSelection()
    {
        var buffer = new TextBuffer(20, true);
        buffer.SetText("ab\ncd");
        buffer.Select(0, 1);
        Assert.IsFalse(buffer.Handle(Key(PhysicalKey.Up), extend: true));
        Assert.IsTrue(buffer.HasSelection);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Up)));
        Assert.IsFalse(buffer.HasSelection);
        Assert.AreEqual(1, buffer.Cursor);
        Assert.IsTrue(buffer.Handle(Key(PhysicalKey.Down), extend: true));
        Assert.AreEqual("b\nc", buffer.SelectedText);
    }

    [TestMethod]
    public void KeyDownWithIsTextKey_ChangesNothing()
    {
        var buffer = new TextBuffer(20);
        buffer.SetText("abcd");
        buffer.Select(1, 3);
        int revision = buffer.Revision;
        foreach (var key in new[] { PhysicalKey.Backspace, PhysicalKey.Delete, PhysicalKey.Left, PhysicalKey.Home, PhysicalKey.End })
            Assert.IsFalse(buffer.Handle(Key(key, isTextKey: true), extend: true));
        Assert.AreEqual("abcd", buffer.Text);
        Assert.AreEqual((1, 2), buffer.Selection);
        Assert.AreEqual(revision, buffer.Revision);
    }

    // Bedienbarkeit G7: Markieren und Zwischenablage im Textfeld. Strg+Buchstabe kommt als KeyDown ohne Text an.
    private static void Control(UiPanel panel, byte letter)
    {
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: letter));
        panel.Handle(new(InputEventType.KeyUp, KeyCode: letter));
        panel.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
    }

    private static void ShiftRight(UiPanel panel, int count)
    {
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        for (int index = 0; index < count; index++) panel.Handle(Key(PhysicalKey.Right));
        panel.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
    }

    [TestMethod]
    public void CtrlA_ThenType_ReplacesAll()
    {
        var panel = new UiPanel(); var box = new UiTextBox(20); panel.Add(box);
        box.SetText("alt");
        Control(panel, 30);
        Assert.IsTrue(box.HasSelection);
        Assert.AreEqual("alt", box.SelectedText);
        panel.Handle(new(InputEventType.Text, Character: 'n'));
        Assert.AreEqual("n", box.Text);
        Assert.IsFalse(box.HasSelection);
    }

    [TestMethod]
    public void CtrlC_KeyDownWithoutText_CopiesOnly()
    {
        DesktopClipboard.Clear();
        var panel = new UiPanel(); var box = new UiTextBox(20); panel.Add(box);
        box.SetText("alt");
        Control(panel, 30);
        Control(panel, 46);
        Assert.AreEqual("alt", DesktopClipboard.Text);
        Assert.AreEqual("alt", box.Text);
        Assert.AreEqual("alt", box.SelectedText);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void ShiftDown_InWrappedText_ExtendsSelection()
    {
        var panel = new UiPanel();
        var box = new UiTextBox(40, true) { Bounds = new(0, 0, 60, 80) };
        panel.Add(box);
        box.SetText("abcdefghij");
        box.Draw(new PixelSurface(60, 80, new int[4800]), new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        panel.Handle(Key(PhysicalKey.Right));
        panel.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.RightShift));
        panel.Handle(Key(PhysicalKey.Down));
        Assert.AreEqual("bcdefg", box.SelectedText);
        Assert.AreEqual(7, box.Cursor);
        panel.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.RightShift));
        panel.Handle(Key(PhysicalKey.Up));
        Assert.IsFalse(box.HasSelection);
        Assert.AreEqual(1, box.Cursor);
    }

    [TestMethod]
    public void ReadOnly_CtrlA_SelectsAll()
    {
        var panel = new UiPanel(); var box = new UiTextBox(100, true, true); panel.Add(box);
        box.SetText("Zeile 1\nZeile 2");
        Control(panel, 30);
        Assert.AreEqual("Zeile 1\nZeile 2", box.SelectedText);
        panel.Handle(new(InputEventType.Text, Character: 'x'));
        panel.Handle(Key(PhysicalKey.Backspace));
        Assert.AreEqual("Zeile 1\nZeile 2", box.Text);
    }

    [TestMethod]
    public void Drag_SelectsRange()
    {
        var panel = new UiPanel();
        var box = new UiTextBox(20) { Bounds = new(0, 0, 200, 30) };
        panel.Add(box);
        box.SetText("hallo welt");
        panel.Handle(new(InputEventType.PointerDown, X: 6 + 2 * 8, Y: 10, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.PointerMove, X: 6 + 7 * 8, Y: 10));
        panel.Handle(new(InputEventType.PointerUp, X: 6 + 7 * 8, Y: 10, Button: PointerButtons.Left));
        Assert.AreEqual("llo w", box.SelectedText);
        Assert.AreEqual(7, box.Cursor);
        // Nach dem Loslassen bewegt der Zeiger die Markierung nicht mehr.
        box.Handle(new(InputEventType.PointerMove, X: 6 + 9 * 8, Y: 10));
        Assert.AreEqual("llo w", box.SelectedText);
        // Ziehen ueber den rechten Rand klemmt auf das Textende.
        panel.Handle(new(InputEventType.PointerDown, X: 6, Y: 10, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.PointerMove, X: 400, Y: 10));
        Assert.AreEqual("hallo welt", box.SelectedText);
    }

    [TestMethod]
    public void Drag_InScrolledSingleLine_KeepsTextUnderPointer()
    {
        // Review G7: Die waagrechte Verschiebung wurde bei jedem Zeichnen aus dem Cursor neu berechnet; ein stillstehender Zeiger
        // markierte dadurch Bild fuer Bild weiter nach links (vorher: Cursor 5, markiert "56789abcdefghijklmno").
        var panel = new UiPanel();
        var box = new UiTextBox(40) { Bounds = new(0, 0, 100, 30) };
        panel.Add(box);
        box.SetText("0123456789abcdefghijklmnopqrst");
        panel.Handle(Key(PhysicalKey.End));
        var surface = new PixelSurface(100, 30, new int[3000]);
        var painter = new UiPainter(new byte[4096], 8, 16);
        box.Draw(surface, painter, 0, 0, true);
        int x = 6 + 5 * 8 + 1;
        panel.Handle(new(InputEventType.PointerDown, X: x, Y: 10, Button: PointerButtons.Left));
        Assert.AreEqual(25, box.Cursor);
        for (int frame = 0; frame < 5; frame++)
        {
            box.Draw(surface, painter, 0, 0, true);
            panel.Handle(new(InputEventType.PointerMove, X: x, Y: 10));
        }
        Assert.AreEqual(25, box.Cursor);
        Assert.IsFalse(box.HasSelection);
        // Links ueber den Rand rollt das Feld je Zeigerbewegung um ein Zeichen nach.
        panel.Handle(new(InputEventType.PointerMove, X: -5, Y: 10));
        box.Draw(surface, painter, 0, 0, true);
        panel.Handle(new(InputEventType.PointerMove, X: -5, Y: 10));
        Assert.AreEqual(18, box.Cursor);
        Assert.AreEqual("ijklmno", box.SelectedText);
        panel.Handle(new(InputEventType.PointerUp, X: -5, Y: 10, Button: PointerButtons.Left));
    }

    [TestMethod]
    public void ShiftHeld_WhileFocusing_ExtendsInNewField()
    {
        var panel = new UiPanel();
        var first = new UiTextBox(20) { Bounds = new(0, 0, 200, 30) };
        var second = new UiTextBox(20) { Bounds = new(0, 40, 200, 30) };
        panel.Add(first);
        panel.Add(second);
        first.SetText("eins");
        second.SetText("zwei");
        // Klick bei gehaltener Umschalttaste in das zweite Feld.
        panel.Handle(Key(PhysicalKey.LeftShift));
        panel.Handle(new(InputEventType.PointerDown, X: 6 + 1, Y: 50, Button: PointerButtons.Left));
        panel.Handle(new(InputEventType.PointerUp, X: 6 + 1, Y: 50, Button: PointerButtons.Left));
        panel.Handle(Key(PhysicalKey.Right));
        Assert.AreEqual("z", second.SelectedText);
        // Umschalt+Tab zurueck in das erste Feld, Umschalt bleibt gehalten.
        panel.Handle(Key(PhysicalKey.Tab));
        Assert.IsTrue(first.Focused);
        panel.Handle(Key(PhysicalKey.Right));
        Assert.AreEqual("e", first.SelectedText);
        panel.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
        panel.Handle(Key(PhysicalKey.Right));
        Assert.IsFalse(first.HasSelection);
    }

    [TestMethod]
    public void DoubleClick_SelectsWord()
    {
        long now = 1000;
        var box = new UiTextBox(20) { Bounds = new(0, 0, 200, 30), GetMilliseconds = () => now };
        box.SetText("hallo welt_2 x");
        var click = new InputEvent(InputEventType.PointerDown, X: 6 + 8 * 8, Y: 10, Button: PointerButtons.Left);
        box.Handle(click);
        box.Handle(click with { Type = InputEventType.PointerUp });
        now += 300;
        box.Handle(click);
        Assert.AreEqual("welt_2", box.SelectedText);
        // Ein dritter Klick zaehlt wieder als einfacher Klick.
        now += 100;
        box.Handle(click);
        Assert.IsFalse(box.HasSelection);
        // Zu langsam: kein Doppelklick.
        now += 451;
        box.Handle(click);
        Assert.IsFalse(box.HasSelection);
        // Maskiert markiert der Doppelklick alles, damit keine Wortgrenze sichtbar wird.
        box.Masked = true;
        now += 1000;
        box.Handle(click);
        now += 10;
        box.Handle(click);
        Assert.AreEqual("hallo welt_2 x", box.SelectedText);
    }

    [TestMethod]
    public void Copy_PutsSelectionIntoClipboard()
    {
        DesktopClipboard.Text = "vorher";
        var panel = new UiPanel(); var box = new UiTextBox(20); panel.Add(box);
        box.SetText("alt");
        box.Copy();
        Assert.AreEqual("vorher", DesktopClipboard.Text, "ohne Markierung bleibt die Ablage");
        ShiftRight(panel, 2);
        box.Copy();
        Assert.AreEqual("al", DesktopClipboard.Text);
        Assert.AreEqual("alt", box.Text);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void Cut_RemovesAndCopies()
    {
        DesktopClipboard.Clear();
        var panel = new UiPanel(); var box = new UiTextBox(20); panel.Add(box);
        box.SetText("alt");
        ShiftRight(panel, 2);
        Control(panel, 45);
        Assert.AreEqual("al", DesktopClipboard.Text);
        Assert.AreEqual("t", box.Text);
        Assert.AreEqual(0, box.Cursor);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void Paste_InsertsAtCursor()
    {
        DesktopClipboard.Text = "XY";
        var panel = new UiPanel(); var box = new UiTextBox(20); panel.Add(box);
        box.SetText("ab");
        panel.Handle(Key(PhysicalKey.Right));
        Control(panel, 47);
        Assert.AreEqual("aXYb", box.Text);
        Assert.AreEqual(3, box.Cursor);
        // Markierung wird ersetzt, Zeilenumbrueche werden im einzeiligen Feld zu Leerzeichen.
        DesktopClipboard.Text = "1\n2";
        Control(panel, 30);
        Control(panel, 47);
        Assert.AreEqual("1 2", box.Text);
        // Leere Ablage aendert nichts, auch keine Markierung.
        DesktopClipboard.Clear();
        Control(panel, 30);
        Control(panel, 47);
        Assert.AreEqual("1 2", box.Text);
        Assert.IsTrue(box.HasSelection);
    }

    [TestMethod]
    public void Masked_CopyAndCut_LeaveClipboardUntouched()
    {
        DesktopClipboard.Text = "vorher";
        var panel = new UiPanel(); var box = new UiTextBox(20) { Masked = true }; panel.Add(box);
        box.SetText("geheim");
        Control(panel, 30);
        Control(panel, 46);
        Control(panel, 45);
        Assert.AreEqual("vorher", DesktopClipboard.Text);
        Assert.AreEqual("geheim", box.Text);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void ReadOnly_CutAndPaste_DoNothing_CopyWorks()
    {
        DesktopClipboard.Text = "neu";
        var box = new UiTextBox(100, true, true);
        box.SetText("Vorschau");
        box.SelectAll();
        box.Cut();
        Assert.AreEqual("neu", DesktopClipboard.Text);
        Assert.AreEqual("Vorschau", box.Text);
        box.Paste();
        Assert.AreEqual("Vorschau", box.Text);
        box.Copy();
        Assert.AreEqual("Vorschau", DesktopClipboard.Text);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void Paste_LongerThanMaximum_Truncates()
    {
        DesktopClipboard.Text = "abcdefgh";
        var box = new UiTextBox(5);
        box.SetText("1");
        box.Paste();
        Assert.AreEqual("abcd1", box.Text);
        Assert.AreEqual(4, box.Cursor);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void PartialSelection_HighlightsOnlySelectedColumns()
    {
        var panel = new UiPanel();
        var box = new UiTextBox(20) { Bounds = new(0, 0, 100, 30) };
        panel.Add(box);
        box.SetText("abcdef");
        panel.Handle(Key(PhysicalKey.Right));
        ShiftRight(panel, 2);
        int[] pixels = new int[100 * 30];
        box.Draw(new PixelSurface(100, 30, pixels), new UiPainter(new byte[4096], 8, 16), 0, 0, true);
        int row = 6 + 8;
        Assert.AreNotEqual(UiPainter.Muted, pixels[row * 100 + 6 + 0 * 8 + 1]);
        Assert.AreEqual(UiPainter.Muted, pixels[row * 100 + 6 + 1 * 8 + 1]);
        Assert.AreEqual(UiPainter.Muted, pixels[row * 100 + 6 + 2 * 8 + 7]);
        Assert.AreNotEqual(UiPainter.Muted, pixels[row * 100 + 6 + 3 * 8 + 1]);
        // Ohne Fokus des Fensters bleibt die Markierung unsichtbar, wie das fruehere Alles-Markieren.
        Array.Clear(pixels);
        box.Draw(new PixelSurface(100, 30, pixels), new UiPainter(new byte[4096], 8, 16), 0, 0, false);
        Assert.AreNotEqual(UiPainter.Muted, pixels[row * 100 + 6 + 1 * 8 + 1]);
    }
    // Bedienbarkeit F8: Rueckgaengig und Wiederholen im Textpuffer; Strg+Z (21) und Strg+Y (44) im Panel.
    private static TextBuffer UndoBuffer(int length = 100) => new(length, true, undo: true);

    private static void Type(TextBuffer buffer, string text)
    {
        foreach (char character in text)
            buffer.Handle(character == '\n' ? Key(PhysicalKey.Enter) : new(InputEventType.Text, Character: character));
    }

    [TestMethod]
    public void Undo_RestoresTextAndCursor()
    {
        var buffer = UndoBuffer();
        buffer.SetText("abc");
        buffer.MoveTo(1);
        buffer.Handle(Key(PhysicalKey.Delete));
        Assert.AreEqual("ac", buffer.Text);
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("abc", buffer.Text);
        Assert.AreEqual(1, buffer.Cursor);
        Assert.IsFalse(buffer.HasSelection);
        Assert.IsFalse(buffer.CanUndo);
    }

    [TestMethod]
    public void Redo_ReappliesStep()
    {
        var buffer = UndoBuffer();
        buffer.SetText("abc");
        buffer.Handle(Key(PhysicalKey.Backspace));
        Assert.IsTrue(buffer.Undo());
        Assert.IsTrue(buffer.CanRedo);
        Assert.IsTrue(buffer.Redo());
        Assert.AreEqual("ab", buffer.Text);
        Assert.AreEqual(2, buffer.Cursor);
        Assert.IsFalse(buffer.CanRedo);
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("abc", buffer.Text);
    }

    [TestMethod]
    public void Typing_Word_IsOneStep()
    {
        var buffer = UndoBuffer();
        Type(buffer, "Hallo");
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("", buffer.Text);
        Assert.IsFalse(buffer.CanUndo);
        Assert.IsTrue(buffer.Redo());
        Assert.AreEqual("Hallo", buffer.Text);
        Assert.AreEqual(5, buffer.Cursor);
    }

    [TestMethod]
    public void Typing_AfterSpace_StartsNewStep()
    {
        var buffer = UndoBuffer();
        Type(buffer, "Hallo Welt\nneu");
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("Hallo Welt\n", buffer.Text);
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("Hallo ", buffer.Text);
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("", buffer.Text);
        Assert.IsFalse(buffer.Undo());
    }

    [TestMethod]
    public void Typing_AfterCursorJump_StartsNewStep()
    {
        var buffer = UndoBuffer();
        Type(buffer, "ab");
        buffer.Handle(Key(PhysicalKey.Left));
        buffer.Handle(Key(PhysicalKey.Right));
        Type(buffer, "cd");
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("ab", buffer.Text);
        Assert.AreEqual(2, buffer.Cursor);
    }

    [TestMethod]
    public void Undo_OfSelectionReplace_RestoresSelection()
    {
        var buffer = UndoBuffer();
        buffer.SetText("abcdef");
        buffer.Select(1, 4);
        buffer.Handle(new(InputEventType.Text, Character: 'X'));
        Type(buffer, "Y");
        Assert.AreEqual("aXYef", buffer.Text);
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("abcdef", buffer.Text);
        Assert.AreEqual((1, 3), buffer.Selection);
        Assert.AreEqual(4, buffer.Cursor);
        Assert.IsTrue(buffer.Insert("12"));
        Assert.AreEqual("a12ef", buffer.Text);
        Assert.IsTrue(buffer.Undo());
        Assert.AreEqual("abcdef", buffer.Text);
        Assert.AreEqual((1, 3), buffer.Selection);
    }

    [TestMethod]
    public void NewEdit_ClearsRedo()
    {
        var buffer = UndoBuffer();
        Type(buffer, "ab ");
        Type(buffer, "cd");
        Assert.IsTrue(buffer.Undo());
        Type(buffer, "x");
        Assert.IsFalse(buffer.CanRedo);
        Assert.IsFalse(buffer.Redo());
        Assert.AreEqual("ab x", buffer.Text);
    }

    [TestMethod]
    public void SetText_ClearsBothStacks()
    {
        var buffer = UndoBuffer();
        Type(buffer, "ab cd");
        Assert.IsTrue(buffer.Undo());
        buffer.SetText("neu");
        Assert.IsFalse(buffer.CanUndo);
        Assert.IsFalse(buffer.CanRedo);
        Assert.IsFalse(buffer.Undo());
        Assert.AreEqual("neu", buffer.Text);
    }

    [TestMethod]
    public void StepLimit_DropsOldest()
    {
        var buffer = UndoBuffer(1000);
        for (int index = 0; index <= TextBuffer.MaximumUndoSteps; index++)
        {
            buffer.Handle(Key(PhysicalKey.Left));
            buffer.Handle(new(InputEventType.Text, Character: 'a'));
        }
        Assert.AreEqual(257, buffer.Length);
        int steps = 0;
        while (buffer.Undo()) steps++;
        Assert.AreEqual(256, steps);
        Assert.AreEqual("a", buffer.Text);
    }

    [TestMethod]
    public void CharacterLimit_DropsOldest()
    {
        var buffer = new TextBuffer(400000, true, undo: true);
        string block = new('x', 100000);
        for (int index = 0; index < 3; index++)
        {
            Assert.IsTrue(buffer.Insert(block));
            buffer.MoveTo(0);
        }
        // Drei Schritte zu je 100.000 Zeichen ueberschreiten 262.144; der erste faellt weg.
        Assert.IsTrue(buffer.Undo());
        Assert.IsTrue(buffer.Undo());
        Assert.IsFalse(buffer.Undo());
        Assert.AreEqual(100000, buffer.Length);
    }

    [TestMethod]
    public void Undo_OnEmptyStack_ReturnsFalse()
    {
        var buffer = UndoBuffer();
        int revision = buffer.Revision;
        Assert.IsFalse(buffer.CanUndo);
        Assert.IsFalse(buffer.Undo());
        Assert.IsFalse(buffer.Redo());
        Assert.AreEqual(revision, buffer.Revision);
    }

    [TestMethod]
    public void LineEditor_HasNoUndoStack()
    {
        // LineEditor und Terminalsuche bauen den Puffer ohne undo (FE9): Aenderungen hinterlassen keinen Schritt.
        var buffer = new TextBuffer(20);
        Type(buffer, "ab cd");
        buffer.Handle(Key(PhysicalKey.Backspace));
        Assert.IsFalse(buffer.CanUndo);
        Assert.IsFalse(buffer.Undo());
        Assert.AreEqual("ab c", buffer.Text);
        // Der Puffer im LineEditor selbst: nach Eingabe kein Schritt.
        var editor = new LineEditor();
        foreach (char character in "ls") editor.Handle(new(InputEventType.Text, Character: character), out _);
        var field = typeof(LineEditor).GetField("text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var inner = (TextBuffer)field!.GetValue(editor)!;
        Assert.AreEqual("ls", inner.Text);
        Assert.IsFalse(inner.CanUndo);
    }

    [TestMethod]
    public void CtrlZ_CtrlY_InPanel_UndoAndRedo_CutAndPaste()
    {
        DesktopClipboard.Clear();
        var panel = new UiPanel(); var box = new UiTextBox(40, true); panel.Add(box);
        box.SetText("eins zwei");
        Control(panel, 30);
        Control(panel, 45);
        Assert.AreEqual("", box.Text);
        Control(panel, 21);
        Assert.AreEqual("eins zwei", box.Text);
        Assert.IsTrue(box.HasSelection);
        Control(panel, 44);
        Assert.AreEqual("", box.Text);
        Control(panel, 47);
        Assert.AreEqual("eins zwei", box.Text);
        Control(panel, 21);
        Assert.AreEqual("", box.Text);
        // Ohne Strg sind 21 und 44 normale Tasten und loesen nichts aus.
        panel.Handle(new(InputEventType.KeyDown, KeyCode: 21, IsTextKey: true));
        Assert.AreEqual("", box.Text);
        Assert.IsTrue(box.Revision > 0);
    }

    [TestMethod]
    public void ReadOnly_CtrlZ_DoesNothing()
    {
        var panel = new UiPanel(); var box = new UiTextBox(20, readOnly: true); panel.Add(box);
        box.SetText("fest");
        Control(panel, 21);
        Control(panel, 44);
        Assert.AreEqual("fest", box.Text);
    }

    [TestMethod]
    public void Disabled_CtrlZ_CtrlY_CtrlX_CtrlV_DoNothing()
    {
        // Review F8, P3: Der Besitzer sperrt das Feld waehrend einer Arbeit (etwa Oeffnen); der Fokus bleibt und Strg+Buchstabe kommt an.
        DesktopClipboard.Text = "fremd";
        var panel = new UiPanel(); var box = new UiTextBox(40); panel.Add(box);
        foreach (char character in "alt") panel.Handle(new(InputEventType.Text, Character: character));
        Control(panel, 30);
        Assert.IsTrue(box.HasSelection);
        box.Enabled = false;
        Control(panel, 21);
        Assert.AreEqual("alt", box.Text);
        Control(panel, 45);
        Assert.AreEqual("alt", box.Text);
        Assert.AreEqual("fremd", DesktopClipboard.Text);
        Control(panel, 47);
        Assert.AreEqual("alt", box.Text);
        box.Enabled = true;
        Control(panel, 21);
        Assert.AreEqual("", box.Text);
        box.Enabled = false;
        Control(panel, 44);
        Assert.AreEqual("", box.Text);
        DesktopClipboard.Clear();
    }

    [TestMethod]
    public void Masked_KeepsNoUndoHistory()
    {
        // Review F8, P3: Strg+Z darf in Kennwortfeldern keinen frueheren Inhalt zurueckholen; der Verlauf haelt ihn gar nicht erst.
        var panel = new UiPanel(); var box = new UiTextBox(40) { Masked = true }; panel.Add(box);
        foreach (char character in "geheim") panel.Handle(new(InputEventType.Text, Character: character));
        Control(panel, 30);
        panel.Handle(new(InputEventType.Text, Character: 'x'));
        Control(panel, 21);
        Assert.AreEqual("x", box.Text);
        Control(panel, 44);
        Assert.AreEqual("x", box.Text);
        var field = typeof(UiTextBox).GetField("buffer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var inner = (TextBuffer)field!.GetValue(box)!;
        Assert.IsFalse(inner.CanUndo);
        Assert.IsFalse(inner.CanRedo);
    }

    [TestMethod]
    public void Masked_Set_DropsExistingHistory()
    {
        // LoginScreen schaltet dasselbe Feld nach dem Namen auf Kennwort um: der Name darf danach nicht per Strg+Z zurueckkommen.
        var panel = new UiPanel(); var box = new UiTextBox(40); panel.Add(box);
        foreach (char character in "anna") panel.Handle(new(InputEventType.Text, Character: character));
        box.Masked = true;
        Control(panel, 21);
        Assert.AreEqual("anna", box.Text);
        box.Masked = true;
        box.Masked = false;
        panel.Handle(new(InputEventType.Text, Character: '1'));
        Control(panel, 21);
        Assert.AreEqual("anna", box.Text);
    }
}
