using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket W2: Widget Datum.</summary>
[TestClass]
public sealed class DateWidgetTests
{
    [TestMethod]
    public void Date_GermanWeekdayAndMonth()
    {
        // Schmale Schrift: eine Zeile.
        var small = new UiPainter(new byte[4096], 8, 16);
        CollectionAssert.AreEqual(new[] { "Dienstag, 8. Dezember 2026" }, DateWidget.Lines(small, WidgetProbe.Context()));

        // Schrift des Kernels (16 px breit): Wochentag darueber.
        var painter = Golden.Painter();
        var context = WidgetProbe.Context();
        CollectionAssert.AreEqual(new[] { "Dienstag,", "8. Dezember 2026" }, DateWidget.Lines(painter, context));
        int[] pixels = WidgetProbe.Draw(new DateWidget(), painter, context);
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, "Dienstag,", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 0)));
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, "8. Dezember 2026", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 1)));
        Assert.AreEqual(2 * painter.GlyphHeight + 4 + 24, new DateWidget().Height(painter, context));

        CollectionAssert.AreEqual(new[] { "Montag, 2. März 2026" }, DateWidget.Lines(small, WidgetProbe.Context(new DateTime(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc))));
        // Ortszeit: 23:30 UTC an Silvester ist schon Neujahr.
        CollectionAssert.AreEqual(new[] { "Freitag, 1. Januar 2027" }, DateWidget.Lines(small, WidgetProbe.Context(new DateTime(2026, 12, 31, 23, 30, 0, DateTimeKind.Utc))));
    }

    [TestMethod]
    public void Date_FitsIn320Pixels_ForLongestMonthAndWeekday()
    {
        var painter = Golden.Painter();
        // Donnerstag und September sind die laengsten Namen, dazu ein zweistelliger Tag.
        var context = WidgetProbe.Context(new DateTime(2027, 9, 30, 10, 0, 0, DateTimeKind.Utc));
        string[] lines = DateWidget.Lines(painter, context);
        CollectionAssert.AreEqual(new[] { "Donnerstag,", "30. September 2027" }, lines);
        foreach (string line in lines) Assert.IsTrue(line.Length * painter.GlyphWidth <= LoginWidget.Width - 24, line);
        int[] pixels = WidgetProbe.Draw(new DateWidget(), painter, context);
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, "30. September 2027", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 1)));
    }
}
