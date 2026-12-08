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

    [TestMethod]
    public void Panel_Wrap_BreaksAtSpaces_AtMostThreeLines()
    {
        CollectionAssert.AreEqual(new[] { "Falsch. ZehOS wird", "ausgeschaltet." }, CoinPanel.Wrap("Falsch. ZehOS wird ausgeschaltet.", 19));
        CollectionAssert.AreEqual(new[] { "Richtig!" }, CoinPanel.Wrap("Richtig!", 19));
        CollectionAssert.AreEqual(Array.Empty<string>(), CoinPanel.Wrap("", 19));

        var lines = CoinPanel.Wrap("Kein Muenzwurf: eine sehr lange Fehlermeldung, die auf keinen Fall in drei Zeilen passt.", 19);
        Assert.AreEqual(3, lines.Length);
        foreach (string line in lines) Assert.IsTrue(line.Length <= 19, line);
        Assert.IsTrue(lines[2].EndsWith('~'), "Gekappter Rest ist markiert: " + lines[2]);
    }

    /// <summary>Zeichnet mit der echten 16x32-Kernelschrift und liefert die Zeilen, in denen Pixel der Farbe <paramref name="color"/> liegen.</summary>
    private static (int First, int Last) RowsWithColor(CoinPanel panel, long time, int color, out int[] pixels)
    {
        pixels = new int[640 * 400];
        panel.Render(new PixelSurface(640, 400, pixels), time);
        int first = -1, last = -1;
        for (int y = 0; y < 400; y++)
            for (int x = 0; x < 640; x++)
                if (pixels[y * 640 + x] == color)
                {
                    if (first < 0) first = y;
                    last = y;
                    break;
                }
        return (first, last);
    }

    [TestMethod]
    public void Panel_KernelFont_LostMessageWrapsAboveButtons()
    {
        var coin = new CoinFlip(new FixedRandom(0x01).Fill);
        var painter = Golden.Painter();
        Assert.AreEqual(16, painter.GlyphWidth, "Der Test gilt fuer die 16x32-Kernelschrift.");
        var panel = new CoinPanel(coin, painter) { Bounds = new UiRect(100, 50, 320, 200) };
        panel.Handle(new InputEvent(InputEventType.Text, Character: 'k'), 0);
        coin.Update(CoinFlip.FlipMilliseconds);
        Assert.AreEqual(CoinState.Lost, coin.State);

        var (_, last) = RowsWithColor(panel, CoinFlip.FlipMilliseconds, UiPainter.Danger, out _);
        CollectionAssert.AreEqual(new[] { "Falsch. ZehOS wird", "ausgeschaltet." }, panel.TextLines);
        Assert.IsTrue(last >= 0 && last < panel.KopfBounds.Y, $"Meldung endet bei {last}, Knoepfe beginnen bei {panel.KopfBounds.Y}.");
        Assert.IsTrue(last >= panel.KopfBounds.Y - painter.GlyphHeight - 8, $"Zweite Zeile fehlt: letzte rote Zeile {last}.");
    }

    [TestMethod]
    public void Panel_KernelFont_HintAndRandomErrorWrapAboveButtons()
    {
        var painter = Golden.Painter();
        var hintPanel = new CoinPanel(new CoinFlip(new FixedRandom(0x00).Fill), painter) { Bounds = new UiRect(100, 50, 320, 200) };
        RowsWithColor(hintPanel, 0, UiPainter.Foreground, out _);
        CollectionAssert.AreEqual(new[] { "Kopf oder Zahl?", "(Taste K oder Z)" }, hintPanel.TextLines);

        var coin = new CoinFlip(_ => throw new CryptographicException("Keine Hardware-Zufallsquelle verfuegbar"));
        var panel = new CoinPanel(coin, painter) { Bounds = new UiRect(100, 50, 320, 200) };
        panel.Handle(new InputEvent(InputEventType.Text, Character: 'z'), 0);

        // Im Zustand Choosing ist nur die Fehlermeldung rot, der Ring nicht.
        var (first, last) = RowsWithColor(panel, 0, UiPainter.Danger, out var pixels);
        Assert.AreEqual(3, panel.TextLines.Length, string.Join(" | ", panel.TextLines));
        Assert.IsTrue(first >= 50 && last < panel.KopfBounds.Y, $"Meldung {first}..{last}, Knoepfe ab {panel.KopfBounds.Y}.");
        Assert.IsTrue(last - first >= 2 * (painter.GlyphHeight + 4) - 4 - 8, $"Drei Zeilen erwartet, rot nur {first}..{last}.");
        for (int y = 0; y < 400; y++)
            for (int x = 0; x < 640; x++)
                if (pixels[y * 640 + x] == UiPainter.Danger)
                    Assert.IsTrue(x >= 108 && x < 412, $"Meldung ragt an {x},{y} in den Rand.");
    }
}
