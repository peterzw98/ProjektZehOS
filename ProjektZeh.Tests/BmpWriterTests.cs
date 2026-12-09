using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class BmpWriterTests
{
    [TestMethod]
    public void Encode_2x2_HeaderAndPadding()
    {
        var data = BmpWriter.Encode(new int[4], 2, 2)!;
        Assert.AreEqual(70, data.Length);
        Assert.AreEqual((byte)'B', data[0]);
        Assert.AreEqual((byte)'M', data[1]);
        Assert.AreEqual(24, data[28]);
    }

    [TestMethod]
    public void Encode_ThenWallpaperDecode_RoundTripsPixels()
    {
        int[] pixels = [0x112233, unchecked((int)0x80445566), 0x778899, 0xAABBCC, 0x010203, 0xFFFFFF];
        var image = WallpaperImage.Decode(BmpWriter.Encode(pixels, 3, 2)!);
        Assert.AreEqual(3, image.Width);
        Assert.AreEqual(2, image.Height);
        for (int i = 0; i < pixels.Length; i++) Assert.AreEqual(unchecked((int)0xff000000u) | (pixels[i] & 0xffffff), image.Pixels[i]);
    }

    [TestMethod]
    public void Encode_ZeroSize_Throws() => Assert.ThrowsException<ArgumentOutOfRangeException>(() => BmpWriter.Encode([], 0, 0));
}
