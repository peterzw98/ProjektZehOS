using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Bedienbarkeit G4: aus dem Einrichtungsassistenten herausgeloestes Kontrollkaestchen.</summary>
[TestClass]
public sealed class UiCheckBoxTests
{
    private const int Width = 200;
    private const int Height = 32;
    // Inneres des 24x24-Kaestchens bei Bounds (0, 0, 200, 32): Kaestchen ab (2, 4), Fuellung ab (3, 5).
    private const int FillX = 3 + 1;
    private const int FillY = 5 + 1;

    private int changes;

    private UiCheckBox Box()
    {
        changes = 0;
        var box = new UiCheckBox("Kaestchen") { Bounds = new UiRect(0, 0, Width, Height) };
        box.Changed = () => changes++;
        return box;
    }

    private static InputEvent Pointer(InputEventType type, int x, int y) => new(type, X: x, Y: y, Button: PointerButtons.Left);

    private static InputEvent Space(bool repeat = false) => new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Space, IsRepeat: repeat);

    private static int[] Render(UiCheckBox box)
    {
        var pixels = new int[Width * Height];
        var font = new byte[256 * 16];
        // Volle Glyphen, damit die Beschriftung sichtbare Pixel setzt.
        System.Array.Fill(font, (byte)0xff);
        box.Draw(new PixelSurface(Width, Height, pixels), new UiPainter(font, 8, 16), 0, 0, false);
        return pixels;
    }

    [TestMethod]
    public void Click_Toggles_AndRaisesChanged()
    {
        var box = Box();
        box.Handle(Pointer(InputEventType.PointerDown, 10, 10));
        box.Handle(Pointer(InputEventType.PointerUp, 12, 12));
        Assert.IsTrue(box.Checked);
        Assert.AreEqual(1, changes);
        box.Handle(Pointer(InputEventType.PointerDown, 10, 10));
        box.Handle(Pointer(InputEventType.PointerUp, 10, 10));
        Assert.IsFalse(box.Checked);
        Assert.AreEqual(2, changes);
    }

    [TestMethod]
    public void Space_Toggles()
    {
        var box = Box();
        box.Handle(Space());
        Assert.IsTrue(box.Checked);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public void SpaceRepeat_DoesNotToggle()
    {
        var box = Box();
        box.Handle(Space(repeat: true));
        Assert.IsFalse(box.Checked);
        Assert.AreEqual(0, changes);
    }

    [TestMethod]
    public void PressInside_ReleaseOutside_DoesNotToggle()
    {
        var box = Box();
        box.Handle(Pointer(InputEventType.PointerDown, 10, 10));
        box.Handle(Pointer(InputEventType.PointerUp, Width + 10, 10));
        Assert.IsFalse(box.Checked);
        Assert.AreEqual(0, changes);
        // Der Druck ist verbraucht: ein spaeteres Loslassen innen schaltet nicht nachtraeglich um.
        box.Handle(Pointer(InputEventType.PointerUp, 10, 10));
        Assert.IsFalse(box.Checked);
    }

    [TestMethod]
    public void Disabled_DrawsNothing()
    {
        var box = Box();
        box.Checked = true;
        box.Enabled = false;
        foreach (int pixel in Render(box)) Assert.AreEqual(0, pixel);
    }

    [TestMethod]
    public void ReadOnly_DrawsDimmed_DoesNotToggle()
    {
        var box = Box();
        box.Checked = true;
        box.ReadOnly = true;
        box.Handle(Space());
        box.Handle(Pointer(InputEventType.PointerDown, 10, 10));
        box.Handle(Pointer(InputEventType.PointerUp, 10, 10));
        Assert.IsTrue(box.Checked);
        Assert.AreEqual(0, changes);

        int[] pixels = Render(box);
        Assert.AreEqual(UiPainter.Secondary, pixels[FillY * Width + FillX], "Fuellung gedaempft statt Akzent.");
        Assert.AreEqual(UiPainter.Secondary, pixels[(Height - 16) / 2 * Width + 40], "Beschriftung in Secondary.");
        foreach (int pixel in pixels) Assert.AreNotEqual(UiPainter.Accent, pixel);

        box.ReadOnly = false;
        pixels = Render(box);
        Assert.AreEqual(UiPainter.Accent, pixels[FillY * Width + FillX]);
        Assert.AreEqual(UiPainter.Foreground, pixels[(Height - 16) / 2 * Width + 40]);
    }
}
