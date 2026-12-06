using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Input;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class UsbTabletReportTests
{
    [TestMethod]
    public void RejectsShortReports()
    {
        for (int length = 0; length < 6; length++)
            Assert.IsFalse(UsbTabletReport.TryDecode(new byte[length], 1024, 768, out _, out _, out _, out _));
    }

    [TestMethod]
    public void DecodesLittleEndianCoordinatesAndButtons()
    {
        byte[] report = [0xFD, 0x34, 0x12, 0x78, 0x56, 0xFF];
        Assert.IsTrue(UsbTabletReport.TryDecode(report, 32768, 32768, out int x, out int y, out byte buttons, out int wheel));
        Assert.AreEqual(0x1234, x);
        Assert.AreEqual(0x5678, y);
        Assert.AreEqual((byte)5, buttons);
        Assert.AreEqual(-1, wheel);
    }

    [TestMethod]
    public void ScalesCornersToScreen()
    {
        Assert.IsTrue(UsbTabletReport.TryDecode([0, 0, 0, 0, 0, 0], 1024, 768, out int x, out int y, out byte buttons, out _));
        Assert.AreEqual(0, x);
        Assert.AreEqual(0, y);
        Assert.AreEqual((byte)0, buttons);
        Assert.IsTrue(UsbTabletReport.TryDecode([7, 0xFF, 0x7F, 0xFF, 0x7F, 0], 1024, 768, out x, out y, out buttons, out _));
        Assert.AreEqual(1023, x);
        Assert.AreEqual(767, y);
        Assert.AreEqual((byte)7, buttons);
    }

    [TestMethod]
    public void VmwareRejectsShortReports()
    {
        for (int length = 0; length < 7; length++)
            Assert.IsFalse(UsbTabletReport.TryDecodeVmware(new byte[length], 1920, 1080, out _, out _, out _, out _));
    }

    [TestMethod]
    public void VmwareDecodesReportsFromGuest()
    {
        // Rohberichte der VMware-Maus fuer VNC-Punkt (960, 540) auf 1920x1080, ohne und mit linker Taste.
        Assert.IsTrue(UsbTabletReport.TryDecodeVmware([0, 0, 0x07, 0x40, 0x0D, 0x40, 0, 0], 1920, 1080,
            out int x, out int y, out byte buttons, out int wheel));
        Assert.AreEqual(960, x);
        Assert.AreEqual(540, y);
        Assert.AreEqual((byte)0, buttons);
        Assert.AreEqual(0, wheel);
        Assert.IsTrue(UsbTabletReport.TryDecodeVmware([1, 0, 0x07, 0x40, 0x0D, 0x40, 0, 0], 1920, 1080, out _, out _, out buttons, out _));
        Assert.AreEqual((byte)1, buttons);
    }

    [TestMethod]
    public void VmwareScalesEdgesAndKeepsLowButtonsAndWheel()
    {
        Assert.IsTrue(UsbTabletReport.TryDecodeVmware([0, 0, 0, 0, 0, 0, 0, 0], 1920, 1080, out int x, out int y, out _, out _));
        Assert.AreEqual(0, x);
        Assert.AreEqual(0, y);
        Assert.IsTrue(UsbTabletReport.TryDecodeVmware([0xFD, 0xFF, 0xFF, 0x7F, 0xFF, 0x7F, 0xFF], 1920, 1080,
            out x, out y, out byte buttons, out int wheel));
        Assert.AreEqual(1919, x);
        Assert.AreEqual(1079, y);
        Assert.AreEqual((byte)5, buttons);
        Assert.AreEqual(-1, wheel);
    }

    [TestMethod]
    public void VmwareClampsOutOfRangeCoordinatesAndKeepsButtons()
    {
        Assert.IsTrue(UsbTabletReport.TryDecodeVmware([1, 0, 0, 0x80, 0xFF, 0xFF, 0, 0], 1920, 1080,
            out int x, out int y, out byte buttons, out _));
        Assert.AreEqual(1919, x);
        Assert.AreEqual(1079, y);
        Assert.AreEqual((byte)1, buttons);
    }

    [TestMethod]
    public void VmwareMasksHighButtonBitsAndKeepsPositiveWheel()
    {
        Assert.IsTrue(UsbTabletReport.TryDecodeVmware([0xFA, 0, 0, 0, 0, 0, 3, 0], 1920, 1080,
            out _, out _, out byte buttons, out int wheel));
        Assert.AreEqual((byte)2, buttons);
        Assert.AreEqual(3, wheel);
    }
}
