using System;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Runtime;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class CoinFlipTests
{
    /// <summary>Fester Zufall: jedes Fuellen schreibt dasselbe Byte und zaehlt mit.</summary>
    private sealed class FixedRandom(byte value)
    {
        public int Calls { get; private set; }
        public void Fill(byte[] buffer)
        {
            Calls++;
            Array.Fill(buffer, value);
        }
    }

    [TestMethod]
    public void Choose_RightGuess_WinsAfterFlipTime()
    {
        var coin = new CoinFlip(new FixedRandom(0x00).Fill);

        Assert.IsTrue(coin.Choose(CoinSide.Kopf, 1000).IsOK());
        Assert.IsTrue(coin.Update(1000 + 1499));
        Assert.AreEqual(CoinState.Flipping, coin.State);
        Assert.IsTrue(coin.Update(1000 + 1500), "Der Wechsel zum Ergebnis braucht noch ein Bild.");
        Assert.AreEqual(CoinState.Won, coin.State);
        Assert.IsFalse(coin.Update(1000 + 1600));
    }

    [TestMethod]
    public void Choose_WrongGuess_Loses()
    {
        var coin = new CoinFlip(new FixedRandom(0x01).Fill);

        Assert.IsTrue(coin.Choose(CoinSide.Kopf, 0).IsOK());
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Lost, coin.State);
    }

    [TestMethod]
    public void Choose_UsesOnlyLowestBit()
    {
        var coin = new CoinFlip(new FixedRandom(0xFE).Fill);

        coin.Choose(CoinSide.Kopf, 0);
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Won, coin.State);
        Assert.AreEqual(CoinSide.Kopf, coin.Face(CoinFlip.FlipMilliseconds));
    }

    [TestMethod]
    public void Choose_RandomFails_StaysChoosing()
    {
        var coin = new CoinFlip(_ => throw new CryptographicException("Keine Hardware-Zufallsquelle"));

        var result = coin.Choose(CoinSide.Zahl, 0);
        Assert.IsFalse(result.IsOK());
        StringAssert.Contains(result.Message, "Keine Hardware-Zufallsquelle");
        Assert.AreEqual(CoinState.Choosing, coin.State);
        Assert.IsFalse(coin.Update(CoinFlip.FlipMilliseconds * 2));
        Assert.AreEqual(CoinState.Choosing, coin.State, "Ohne Zufall wird nie geworfen und nie verloren.");
    }

    [TestMethod]
    public void Choose_Twice_Rejected()
    {
        var random = new FixedRandom(0x00);
        var coin = new CoinFlip(random.Fill);

        Assert.IsTrue(coin.Choose(CoinSide.Kopf, 0).IsOK());
        Assert.AreEqual(ResultCode.InvalidArgument, coin.Choose(CoinSide.Zahl, 10).Code);
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(ResultCode.InvalidArgument, coin.Choose(CoinSide.Zahl, CoinFlip.FlipMilliseconds).Code);
        Assert.AreEqual(1, random.Calls, "Ein abgelehnter Tipp zieht keinen Zufall.");
        Assert.AreEqual(CoinState.Won, coin.State);
    }

    [TestMethod]
    public void Choose_UndefinedSide_Rejected()
    {
        var coin = new CoinFlip(new FixedRandom(0x00).Fill);

        Assert.AreEqual(ResultCode.InvalidArgument, coin.Choose((CoinSide)7, 0).Code);
        Assert.AreEqual(CoinState.Choosing, coin.State);
    }

    [TestMethod]
    public void Face_AlternatesWhileFlipping_ThenShowsResult()
    {
        var coin = new CoinFlip(new FixedRandom(0x01).Fill);
        coin.Choose(CoinSide.Kopf, 500);

        Assert.AreEqual(CoinSide.Kopf, coin.Face(500));
        Assert.AreEqual(CoinSide.Kopf, coin.Face(599));
        Assert.AreEqual(CoinSide.Zahl, coin.Face(600));
        Assert.AreEqual(CoinSide.Kopf, coin.Face(700));
        Assert.AreEqual(CoinSide.Kopf, coin.Face(500 + 1499), "Takt 14 zeigt Kopf, auch wenn Zahl faellt.");
        coin.Update(500 + CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinSide.Zahl, coin.Face(500 + CoinFlip.FlipMilliseconds));
        Assert.AreEqual(CoinSide.Zahl, coin.Face(500 + 1600), "Nach dem Wurf bleibt das Ergebnis stehen.");
    }

    [TestMethod]
    public void Reset_ReturnsToChoosing()
    {
        var coin = new CoinFlip(new FixedRandom(0x01).Fill);
        coin.Choose(CoinSide.Kopf, 0);
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Lost, coin.State);

        coin.Reset();
        Assert.AreEqual(CoinState.Choosing, coin.State);
        Assert.IsTrue(coin.Choose(CoinSide.Zahl, 5000).IsOK());
        coin.Update(5000 + CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Won, coin.State);
    }

    private static (CoinFlip Coin, CoinPanel Panel) CreatePanel(byte value)
    {
        var coin = new CoinFlip(new FixedRandom(value).Fill);
        var panel = new CoinPanel(coin, new UiPainter(new byte[4096], 8, 16)) { Bounds = new UiRect(100, 50, 320, 200) };
        return (coin, panel);
    }

    [TestMethod]
    public void Panel_KeyZ_ChoosesZahl()
    {
        var (coin, panel) = CreatePanel(0x01);

        panel.Handle(new InputEvent(InputEventType.Text, Character: 'z'), 0);
        Assert.AreEqual(CoinState.Flipping, coin.State);
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Won, coin.State);
    }

    [TestMethod]
    public void Panel_ClickOnKopf_ChoosesKopf_ThenIgnoresInput()
    {
        var (coin, panel) = CreatePanel(0x01);
        var kopf = panel.KopfBounds;

        panel.Handle(new InputEvent(InputEventType.PointerDown, X: kopf.X + 4, Y: kopf.Y + 4, Button: PointerButtons.Left), 0);
        panel.Handle(new InputEvent(InputEventType.PointerUp, X: kopf.X + 4, Y: kopf.Y + 4, Button: PointerButtons.Left), 0);
        Assert.AreEqual(CoinState.Flipping, coin.State);

        panel.Handle(new InputEvent(InputEventType.Text, Character: 'K'), 10);
        Assert.AreEqual(CoinState.Flipping, coin.State);
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Lost, coin.State, "Byte 0x01 ist Zahl, der Tipp Kopf verliert.");
    }

    [TestMethod]
    public void Panel_EnterDoesNotChoose()
    {
        var (coin, panel) = CreatePanel(0x00);

        panel.Handle(new InputEvent(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter), 0);
        Assert.AreEqual(CoinState.Choosing, coin.State, "Enter darf keinen Wurf ausloesen, nur K, Z oder ein Klick.");
    }

    [TestMethod]
    public void Panel_ButtonsInsideBounds()
    {
        var (_, panel) = CreatePanel(0x00);
        foreach (var button in new[] { panel.KopfBounds, panel.ZahlBounds })
        {
            Assert.IsTrue(button.X >= 100 && button.Y >= 50, button.ToString());
            Assert.IsTrue(button.X + button.Width <= 420 && button.Y + button.Height <= 250, button.ToString());
        }
        Assert.IsTrue(panel.KopfBounds.X + panel.KopfBounds.Width <= panel.ZahlBounds.X, "Knoepfe ueberlappen nicht.");
    }

    [TestMethod]
    public void Panel_RandomFails_ShowsMessage_RenderStaysInsideBounds()
    {
        var coin = new CoinFlip(_ => throw new CryptographicException("kein RDRAND"));
        var panel = new CoinPanel(coin, new UiPainter(new byte[4096], 8, 16)) { Bounds = new UiRect(100, 50, 320, 200) };
        panel.Handle(new InputEvent(InputEventType.Text, Character: 'k'), 0);
        StringAssert.Contains(panel.Message, "kein RDRAND");

        const int marker = 0x123456;
        var pixels = new int[640 * 400];
        Array.Fill(pixels, marker);
        var surface = new PixelSurface(640, 400, pixels);
        foreach (long time in new long[] { 0, 50, 120, 1499, 1500 })
            panel.Render(surface, time);
        for (int y = 0; y < 400; y++)
            for (int x = 0; x < 640; x++)
                if (x < 100 || x >= 420 || y < 50 || y >= 250)
                    Assert.AreEqual(marker, pixels[y * 640 + x], $"Pixel ausserhalb bei {x},{y}");
    }

    [TestMethod]
    public void Panel_RenderWhileFlipping_ChangesCoinWidth()
    {
        var (coin, panel) = CreatePanel(0x00);
        panel.Handle(new InputEvent(InputEventType.Text, Character: 'k'), 0);
        Assert.AreEqual(CoinState.Flipping, coin.State);

        int Covered(long time)
        {
            var pixels = new int[640 * 400];
            panel.Render(new PixelSurface(640, 400, pixels), time);
            int count = 0;
            foreach (int pixel in pixels) if (pixel != 0) count++;
            return count;
        }
        Assert.IsTrue(Covered(50) > Covered(5), "Die Muenze dreht sich: Mitte des Halbtakts breiter als sein Anfang.");
    }
}
