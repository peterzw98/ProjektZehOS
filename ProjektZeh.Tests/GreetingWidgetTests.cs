using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;

namespace ProjektZeh.Tests;

/// <summary>Anmeldebildschirm-Plan, Paket W5: Widget Begruessung.</summary>
[TestClass]
public sealed class GreetingWidgetTests
{
    [TestMethod]
    public void Greeting_Empty_HeightZero()
    {
        var painter = Golden.Painter();
        foreach (string text in new[] { "", "  ", "\n\t\u0007" })
        {
            var context = WidgetProbe.Context(greeting: text);
            Assert.AreEqual(0, new GreetingWidget().Height(painter, context), $"'{text}'");
            foreach (int pixel in WidgetProbe.Draw(new GreetingWidget(), painter, context)) Assert.AreEqual(0, pixel);
        }
    }

    [TestMethod]
    public void Greeting_LongText_WrapsToTwoLines()
    {
        var painter = Golden.Painter();
        int columns = (LoginWidget.Width - 24) / painter.GlyphWidth;
        var context = WidgetProbe.Context(greeting: "Willkommen bei ZehOS, bitte melden Sie sich an und sagen Sie hallo");
        string[] lines = GreetingWidget.Lines(painter, context);
        Assert.AreEqual(2, lines.Length);
        Assert.AreEqual("Willkommen bei", lines[0]);
        Assert.AreEqual(columns, lines[1].Length);
        Assert.IsTrue(lines[1].EndsWith('~'), "Rest gekuerzt");
        Assert.AreEqual(2 * (painter.GlyphHeight + 4) - 4 + 24, new GreetingWidget().Height(painter, context));
        int[] pixels = WidgetProbe.Draw(new GreetingWidget(), painter, context);
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, lines[0], WidgetProbe.Left + 12, WidgetProbe.Line(painter, 0)));
        Assert.IsTrue(WidgetProbe.Shows(pixels, painter, lines[1], WidgetProbe.Left + 12, WidgetProbe.Line(painter, 1)));

        CollectionAssert.AreEqual(new[] { "Willkommen!" }, GreetingWidget.Lines(painter, WidgetProbe.Context(greeting: " Willkommen! ")));
    }

    [TestMethod]
    public void Greeting_Truncation_KeepsSurrogatePairs_AndDrawsNoControlCharacters()
    {
        var painter = Golden.Painter();
        // 80 Zeichen aus 40 Emoji: Beim Kuerzen darf kein Paar halbiert werden; jedes Paar belegt eine Spalte.
        string emoji = string.Concat(System.Linq.Enumerable.Repeat("\U0001F600", 40));
        foreach (string line in GreetingWidget.Lines(painter, WidgetProbe.Context(greeting: emoji)))
            foreach (char character in line) Assert.IsFalse(char.IsSurrogate(character), line);
        Assert.AreEqual("a?b", GreetingWidget.Clean("a\U0001F600b"));
        Assert.AreEqual("a?b?", GreetingWidget.Clean("a\uD83Db\uDE00"), "einzelne Surrogate");
        Assert.AreEqual("Hallo Welt  x", GreetingWidget.Clean("Hallo\nWelt\u001b\u0085x"));
        var context = WidgetProbe.Context(greeting: "Hallo\r\nWelt");
        CollectionAssert.AreEqual(new[] { "Hallo  Welt" }, GreetingWidget.Lines(painter, context));
        Assert.IsTrue(WidgetProbe.Shows(WidgetProbe.Draw(new GreetingWidget(), painter, context), painter, "Hallo  Welt", WidgetProbe.Left + 12, WidgetProbe.Line(painter, 0)));
    }
}
