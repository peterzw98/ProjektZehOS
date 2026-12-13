using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class ScreenEdidTests
{
    private static byte[] Edid(int width, int height)
    {
        var edid = new byte[128];
        edid[1] = edid[2] = edid[3] = edid[4] = edid[5] = edid[6] = 0xFF;
        edid[54] = 0x01; // Pixeltakt ungleich 0
        edid[56] = (byte)(width & 0xFF); edid[58] = (byte)(width >> 8 << 4);
        edid[59] = (byte)(height & 0xFF); edid[61] = (byte)(height >> 8 << 4);
        return edid;
    }

    [TestMethod]
    [DataRow(3840, 2160)]
    [DataRow(1920, 1080)]
    [DataRow(1366, 768)]
    public void NativeSizeFromFirstTiming(int width, int height)
    {
        Assert.IsTrue(ScreenEdid.TryNativeSize(Edid(width, height), out int w, out int h));
        Assert.AreEqual((width, height), (w, h));
    }

    [TestMethod]
    public void RejectsShortBadHeaderAndTextDescriptor()
    {
        Assert.IsFalse(ScreenEdid.TryNativeSize(new byte[64], out _, out _));
        var bad = Edid(1920, 1080); bad[1] = 0;
        Assert.IsFalse(ScreenEdid.TryNativeSize(bad, out _, out _));
        var text = Edid(1920, 1080); text[54] = 0;
        Assert.IsFalse(ScreenEdid.TryNativeSize(text, out _, out _));
    }

    [TestMethod]
    public void StartAndOfferShareOneSizeRange()
    {
        foreach (var (w, h, ok) in new[] { (1920, 1080, true), (3840, 2160, true), (3840, 2400, true), (3841, 2400, false), (3840, 2401, false), (1023, 720, false), (1024, 719, false), (800, 600, false) })
        {
            Assert.AreEqual(ok, DisplayMode.CanStartWith(w, h), $"{w}x{h}");
            Assert.AreEqual(ok, DisplayMode.IsSupportedSize(w, h), $"{w}x{h}");
        }
    }
}
