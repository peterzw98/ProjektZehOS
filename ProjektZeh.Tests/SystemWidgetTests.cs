using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket W4: Widget System.</summary>
[TestClass]
public sealed class SystemWidgetTests
{
    [TestMethod]
    public void System_UptimeHoursAndMinutes()
    {
        var painter = Golden.Painter();
        var widget = new SystemWidget("0.8.42");
        var context = WidgetProbe.Context(milliseconds: 725000);
        CollectionAssert.AreEqual(new[] { "ZehOS 0.8.42", "Läuft seit 0:12 h" }, widget.Lines(context));
        int[] pixels = WidgetProbe.Draw(widget, painter, context);
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, "ZehOS 0.8.42", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 0)));
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, "Läuft seit 0:12 h", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 1)));
        Assert.AreEqual("Läuft seit 25:03 h", widget.Lines(WidgetProbe.Context(milliseconds: (25 * 60 + 3) * 60000L + 59999))[1]);
    }

    [TestMethod]
    public void System_WithoutVersion_ShowsOnlyUptime()
    {
        var painter = Golden.Painter();
        var widget = new SystemWidget(null);
        var context = WidgetProbe.Context(milliseconds: 725000);
        CollectionAssert.AreEqual(new[] { "Läuft seit 0:12 h" }, widget.Lines(context));
        Assert.AreEqual(painter.GlyphHeight + 24, widget.Height(painter, context));
        Assert.IsTrue(WidgetProbe.Shows(WidgetProbe.Draw(widget, painter, context), painter, "Läuft seit 0:12 h", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 0)));
    }
}
