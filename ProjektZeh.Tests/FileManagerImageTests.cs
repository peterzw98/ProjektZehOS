using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>BMP-Vorschau im Dateimanager (Bedienbarkeit F11).</summary>
[TestClass]
[DoNotParallelize]
public sealed class FileManagerImageTests
{
    private const int W = 1600, H = 700, FirstRowY = 148;
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private string directory = "";

    [TestInitialize]
    public void Create()
    {
        directory = Path.Combine(Path.GetTempPath(), "zehos-bmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Remove() => Directory.Delete(directory, true);

    private static byte[] Bmp(int width, int height)
    {
        int stride = (width * 3 + 3) & ~3, size = 54 + stride * height;
        var data = new byte[size];
        data[0] = (byte)'B'; data[1] = (byte)'M';
        BitConverter.GetBytes(size).CopyTo(data, 2);
        BitConverter.GetBytes(54).CopyTo(data, 10);
        BitConverter.GetBytes(40).CopyTo(data, 14);
        BitConverter.GetBytes(width).CopyTo(data, 18);
        BitConverter.GetBytes(height).CopyTo(data, 22);
        data[26] = 1; data[28] = 24;
        return data;
    }

    private FileManagerApp Open(string file, byte[] content)
    {
        File.WriteAllBytes(Path.Combine(directory, file), content);
        var app = new FileManagerApp(new FileService(directory), painter, _ => true);
        app.Start();
        Settle(app);
        Draw(app);
        app.Handle(new(InputEventType.PointerDown, X: 300, Y: FirstRowY, Button: PointerButtons.Left));
        app.Handle(new(InputEventType.PointerUp, X: 300, Y: FirstRowY, Button: PointerButtons.Left));
        Settle(app);
        return app;
    }

    private static void Settle(FileManagerApp app)
    {
        for (int i = 0; i < 400; i++) { app.Update(1000 + i); System.Threading.Thread.Sleep(5); }
    }

    private static int[] Draw(FileManagerApp app)
    {
        var pixels = new int[W * H];
        app.Draw(new PixelSurface(W, H, pixels), 0, 0, W, H, true);
        return pixels;
    }

    [TestMethod]
    public void Bmp_Selected_ShowsImageAndSize()
    {
        var app = Open("a.BMP", Bmp(64, 32));
        Draw(app);
        Assert.AreNotEqual((0, 0), app.PreviewImageSize);
        Assert.AreEqual("", app.PreviewText);
    }

    [TestMethod]
    public void Bmp_KeepsAspectRatio()
    {
        var app = Open("a.bmp", Bmp(200, 100));
        Draw(app);
        var (w, h) = app.PreviewImageSize;
        Assert.IsTrue(w > 0 && Math.Abs(w - 2 * h) <= 1, $"{w} x {h}");
    }

    [TestMethod]
    public void Bmp_Invalid_ShowsDecodeError()
    {
        var app = Open("a.bmp", new byte[100]);
        Assert.AreEqual((0, 0), app.PreviewImageSize);
        Assert.IsTrue(app.PreviewText.Length > 0);
    }

    [TestMethod]
    public void Bmp_TooLarge_ShowsLimitMessage_NoRead()
    {
        var app = Open("a.bmp", new byte[DesktopPreferences.MaximumImageBytes + 1]);
        Assert.AreEqual((0, 0), app.PreviewImageSize);
        StringAssert.Contains(app.PreviewText, "zu gross");
    }

    [TestMethod]
    public void Bmp_TopDown_ShowsImage()
    {
        var data = Bmp(64, 32);
        BitConverter.GetBytes(-32).CopyTo(data, 22);
        var app = Open("a.bmp", data);
        Draw(app);
        Assert.AreNotEqual((0, 0), app.PreviewImageSize);
    }

    [TestMethod]
    public void Bmp_Resize_UsesCacheWithoutReading()
    {
        var app = Open("a.bmp", Bmp(200, 100));
        Draw(app);
        var before = app.PreviewImageSize;
        File.Delete(Path.Combine(directory, "a.bmp"));
        app.Draw(new PixelSurface(1900, H, new int[1900 * H]), 0, 0, 1900, H, true);
        var after = app.PreviewImageSize;
        Assert.IsTrue(after.Width > before.Width, $"{before} -> {after}");
        Assert.AreEqual("", app.PreviewText);
    }

    [TestMethod]
    public void Bmp_ResizeRetriesFitAfterAllocationFailure()
    {
        var app = Open("a.bmp", Bmp(200, 100));
        Draw(app);
        var before = app.PreviewImageSize;
        Assert.IsTrue(before.Width > 0);
        int fits = 0;
        app.AllocatePreviewPixels = length => ++fits == 1 ? null : new int[length];
        var surface = new PixelSurface(1900, H, new int[1900 * H]);

        app.Draw(surface, 0, 0, 1900, H, true);
        Assert.AreEqual((0, 0), app.PreviewImageSize);
        app.Draw(surface, 0, 0, 1900, H, true);
        Assert.AreEqual(1, fits);
        Assert.AreEqual((0, 0), app.PreviewImageSize);

        app.Update(4000);
        Assert.IsTrue(app.NeedsAnimation);
        app.Draw(surface, 0, 0, 1900, H, true);
        Assert.IsTrue(app.PreviewImageSize.Width > before.Width);
        Assert.AreEqual(2, fits);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bmp_PreviewCacheIsClearedWhenHiddenOrChangingToFolder(bool hidden)
    {
        var app = Open("a.bmp", Bmp(64, 32));
        Draw(app);
        Assert.IsTrue(app.PreviewImageSize.Width > 0);
        if (hidden)
        {
            app.Resize(1200, H);
        }
        else
        {
            string folder = Path.Combine(directory, "ordner");
            Directory.CreateDirectory(folder);
            app.LoadDirectory(directory, false);
            app.Update(2000);
            Draw(app);
            Assert.AreEqual(Path.Combine(directory, "a.bmp"), app.SelectedPath);
            app.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Up));
            Assert.AreEqual(folder, app.SelectedPath);
        }
        Assert.AreEqual((0, 0), app.PreviewImageSize);
    }

    [TestMethod]
    public void Txt_Selected_StillShowsText()
    {
        var app = Open("a.txt", "hallo"u8.ToArray());
        Assert.AreEqual("hallo", app.PreviewText);
        Assert.AreEqual((0, 0), app.PreviewImageSize);
    }
}
