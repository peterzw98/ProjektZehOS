using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit G2: aus dem Desktop herausgeloestes Kontextmenue, bei 8x16-Glyphen (Zeile 36, Rand 4).</summary>
[TestClass]
public sealed class UiPopupMenuTests
{
    private const int Row = 16 + 20;
    private static readonly UiRect Area = new(0, 0, 640, 480);
    private int[] runs = [];

    private static UiPopupMenu Menu() => new(new UiPainter(new byte[4096], 8, 16));

    private (string Label, System.Action Run)[] Items(int count)
    {
        runs = new int[count];
        var items = new (string Label, System.Action Run)[count];
        for (int index = 0; index < count; index++)
        {
            int captured = index;
            items[index] = ("Eintrag " + index, () => runs[captured]++);
        }
        return items;
    }

    private static InputEvent Key(PhysicalKey key, bool repeat = false) => new(InputEventType.KeyDown, KeyCode: (byte)key, IsRepeat: repeat);

    private static InputEvent Click(int x, int y, PointerButtons button = PointerButtons.Left) =>
        new(InputEventType.PointerDown, X: x, Y: y, Button: button);

    [TestMethod]
    public void Open_ClampsIntoArea()
    {
        var menu = Menu();
        menu.Open(Items(3), 600, 470, Area);
        Assert.IsTrue(menu.IsOpen);
        Assert.AreEqual(new UiRect(640 - 200, 480 - (3 * Row + 8), 200, 3 * Row + 8), menu.Bounds);
        menu.Open(Items(1), -50, -20, new(10, 20, 640, 480));
        Assert.AreEqual(10, menu.Bounds.X);
        Assert.AreEqual(20, menu.Bounds.Y);
    }

    [TestMethod]
    public void Down_WrapsToFirst()
    {
        var menu = Menu();
        menu.Open(Items(3), 0, 0, Area);
        for (int step = 0; step < 3; step++) Assert.IsTrue(menu.Handle(Key(PhysicalKey.Down)));
        menu.Handle(Key(PhysicalKey.Enter));
        CollectionAssert.AreEqual(new[] { 1, 0, 0 }, runs);
    }

    [TestMethod]
    public void Enter_RunsSelected_AndCloses()
    {
        var menu = Menu();
        menu.Open(Items(3), 0, 0, Area);
        menu.Handle(Key(PhysicalKey.Up));
        Assert.IsTrue(menu.Handle(Key(PhysicalKey.Enter)));
        CollectionAssert.AreEqual(new[] { 0, 0, 1 }, runs);
        Assert.IsFalse(menu.IsOpen);
    }

    [TestMethod]
    public void EnterRepeat_DoesNothing()
    {
        var menu = Menu();
        menu.Open(Items(2), 0, 0, Area);
        Assert.IsTrue(menu.Handle(Key(PhysicalKey.Enter, repeat: true)));
        CollectionAssert.AreEqual(new[] { 0, 0 }, runs);
        Assert.IsTrue(menu.IsOpen);
    }

    [TestMethod]
    public void ClickOnRow_RunsThatRow()
    {
        var menu = Menu();
        menu.Open(Items(3), 100, 100, Area);
        Assert.IsTrue(menu.Handle(Click(150, 100 + 4 + Row + 1)));
        CollectionAssert.AreEqual(new[] { 0, 1, 0 }, runs);
        Assert.IsFalse(menu.IsOpen);
    }

    [TestMethod]
    public void ClickOnTopPadding_RunsNothing()
    {
        var menu = Menu();
        menu.Open(Items(2), 100, 100, Area);
        for (int y = 100; y < 104; y++) Assert.IsTrue(menu.Handle(Click(150, y)));
        CollectionAssert.AreEqual(new[] { 0, 0 }, runs);
        Assert.IsTrue(menu.IsOpen, "Der Rand gehoert zum Menue und schliesst es nicht.");
    }

    [TestMethod]
    public void ClickOutside_Closes()
    {
        var menu = Menu();
        menu.Open(Items(2), 100, 100, Area);
        Assert.IsTrue(menu.Handle(Click(10, 10)));
        Assert.IsFalse(menu.IsOpen);
        CollectionAssert.AreEqual(new[] { 0, 0 }, runs);
    }

    [TestMethod]
    public void RightClickInside_Closes()
    {
        var menu = Menu();
        menu.Open(Items(2), 100, 100, Area);
        Assert.IsTrue(menu.Handle(Click(150, 100 + 4 + 1, PointerButtons.Right)));
        Assert.IsFalse(menu.IsOpen);
        CollectionAssert.AreEqual(new[] { 0, 0 }, runs);
    }

    [TestMethod]
    public void Escape_Closes()
    {
        var menu = Menu();
        menu.Open(Items(2), 0, 0, Area);
        Assert.IsTrue(menu.Handle(Key(PhysicalKey.Escape)));
        Assert.IsFalse(menu.IsOpen);
        Assert.IsFalse(menu.Close(), "Schon geschlossen.");
        CollectionAssert.AreEqual(new[] { 0, 0 }, runs);
    }

    [TestMethod]
    public void WhileOpen_ConsumesTextAndPointerMove()
    {
        var menu = Menu();
        Assert.IsFalse(menu.Handle(new(InputEventType.Text, Character: 'x')), "Geschlossen verbraucht es nichts.");
        menu.Open(Items(1), 0, 0, Area);
        Assert.IsTrue(menu.Handle(new(InputEventType.Text, Character: 'x', IsTextKey: true)));
        Assert.IsTrue(menu.Handle(new(InputEventType.PointerMove, X: 5, Y: 5)));
        Assert.IsTrue(menu.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Enter)));
        Assert.IsTrue(menu.Handle(new(InputEventType.PointerUp, X: 500, Y: 400, Button: PointerButtons.Left)));
        Assert.IsTrue(menu.IsOpen);
        CollectionAssert.AreEqual(new[] { 0 }, runs);
    }

    [TestMethod]
    public void Measure_EqualsBoundsAfterOpen()
    {
        var menu = Menu();
        var items = Items(3);
        var (width, height) = menu.Measure(items);
        menu.Open(items, 20, 30, Area);
        Assert.AreEqual(width, menu.Bounds.Width);
        Assert.AreEqual(height, menu.Bounds.Height);
    }

    [TestMethod]
    public void Width_FollowsLongestLabel()
    {
        var menu = Menu();
        menu.Open([("Vom Desktop entfernen", () => { })], 0, 0, Area);
        Assert.AreEqual(208, menu.Bounds.Width);
    }
}
