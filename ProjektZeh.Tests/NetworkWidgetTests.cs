using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.Network;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket W3: Widget Netzwerk.</summary>
[TestClass]
public sealed class NetworkWidgetTests
{
    [TestMethod]
    public void Network_Address() => Check(new NetworkStatus(true, true, "10.0.2.15"), "Netz: 10.0.2.15");

    [TestMethod]
    public void Network_NoLink() => Check(new NetworkStatus(true, false, null), "Netz: keine", "Verbindung");

    [TestMethod]
    public void Network_NoAdapter() => Check(new NetworkStatus(false, false, null), "Netz: kein Adapter");

    [TestMethod]
    public void Network_Unknown_HeightZero()
    {
        var painter = Golden.Painter();
        var context = WidgetProbe.Context(network: null);
        Assert.AreEqual(0, new NetworkWidget().Height(painter, context));
        foreach (int pixel in WidgetProbe.Draw(new NetworkWidget(), painter, context)) Assert.AreEqual(0, pixel);
    }

    private static void Check(NetworkStatus status, params string[] expected)
    {
        var painter = Golden.Painter();
        var context = WidgetProbe.Context(network: status);
        CollectionAssert.AreEqual(expected, NetworkWidget.Lines(painter, context));
        Assert.AreEqual(expected.Length * (painter.GlyphHeight + 4) - 4 + 24, new NetworkWidget().Height(painter, context));
        int[] pixels = WidgetProbe.Draw(new NetworkWidget(), painter, context);
        for (int line = 0; line < expected.Length; line++)
            Assert.IsTrue(WidgetProbe.Shows(pixels, painter, expected[line], WidgetProbe.Left + 12, WidgetProbe.Line(painter, line)), expected[line]);
    }
}
