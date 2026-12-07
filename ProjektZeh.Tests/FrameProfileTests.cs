using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Graphics;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class FrameProfileTests
{
    [TestMethod]
    public void DisabledProfileIgnoresMeasurements()
    {
        var profile = new FrameProfile();
        profile.Record(FramePhase.App, 5000);
        Assert.AreEqual("Anteile (ms, median/p95/max) app=- schlaf=- kopie=- skalierung=- desktop=- anzeige=- schleife=-", profile.Peek());
    }

    [TestMethod]
    public void SummarySplitsPhasesAndStartsNextWindowEmpty()
    {
        var profile = new FrameProfile();
        profile.SetEnabled(true);
        for (int index = 0; index < 19; index++) profile.Record(FramePhase.App, 2_050);
        profile.Record(FramePhase.App, 9_000);
        profile.Record(FramePhase.Display, 7_400);
        Assert.AreEqual("Anteile (ms, median/p95/max) app=2.1/2.1/9.0 n=20 schlaf=- kopie=- skalierung=- desktop=- anzeige=7.4/7.4/7.4 n=1 schleife=-",
            profile.TakeSummary());
        Assert.AreEqual("Anteile (ms, median/p95/max) app=- schlaf=- kopie=- skalierung=- desktop=- anzeige=- schleife=-", profile.Peek());
    }

    [TestMethod]
    public void LongDurationsKeepExactMaximumAndNegativeCountsAsZero()
    {
        var profile = new FrameProfile();
        profile.SetEnabled(true);
        profile.Record(FramePhase.Copy, 250_000);
        profile.Record(FramePhase.Scale, -5);
        Assert.AreEqual("Anteile (ms, median/p95/max) app=- schlaf=- kopie=250.0/250.0/250.0 n=1 skalierung=0.0/0.0/0.0 n=1 desktop=- anzeige=- schleife=-",
            profile.Peek());
    }

    [TestMethod]
    public void SwitchingOffDiscardsCollectedValues()
    {
        var profile = new FrameProfile();
        profile.SetEnabled(true);
        profile.Record(FramePhase.Desktop, 3_000);
        profile.SetEnabled(false);
        profile.SetEnabled(true);
        Assert.IsTrue(profile.Peek().Contains("desktop=-", System.StringComparison.Ordinal));
    }

    [TestMethod]
    public void LoopRecordsGapBetweenRoundsAndDropsFirstValueAfterEnable()
    {
        long second = System.Diagnostics.Stopwatch.Frequency / 100; // 10 ms
        var profile = new FrameProfile();
        profile.RecordLoop(5 * second);
        Assert.IsTrue(profile.Peek().EndsWith("schleife=-", System.StringComparison.Ordinal), "Ausgeschaltet.");
        profile.SetEnabled(true);
        profile.RecordLoop(1_000 * second); // Startwert, kein Abstand
        Assert.IsTrue(profile.Peek().EndsWith("schleife=-", System.StringComparison.Ordinal));
        profile.RecordLoop(1_001 * second);
        profile.RecordLoop(1_003 * second);
        Assert.IsTrue(profile.Peek().EndsWith("schleife=10.1/20.0/20.0 n=2", System.StringComparison.Ordinal), profile.Peek());
        profile.SetEnabled(false);
        profile.SetEnabled(true);
        profile.RecordLoop(9_000 * second);
        Assert.IsTrue(profile.Peek().EndsWith("schleife=-", System.StringComparison.Ordinal), "Neuer Startwert nach erneutem Einschalten.");
    }

    [TestMethod]
    public void SwitchingOffReportsSummaryOnceAndOnlyWhenWasOn()
    {
        var lines = new System.Collections.Generic.List<string>();
        FrameProfile.Report = lines.Add;
        try
        {
            var profile = new FrameProfile();
            profile.SetEnabled(false);
            Assert.AreEqual(0, lines.Count);
            profile.SetEnabled(true);
            profile.Record(FramePhase.Loop, 12_000);
            profile.SetEnabled(false);
            Assert.AreEqual(1, lines.Count);
            StringAssert.StartsWith(lines[0], "FRAMETIMES Anteile");
            StringAssert.Contains(lines[0], "schleife=12.0/12.0/12.0 n=1");
        }
        finally { FrameProfile.Report = null; }
    }
}
