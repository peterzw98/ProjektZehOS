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
        Assert.AreEqual("Anteile (ms, median/p95/max) app=- schlaf=- kopie=- skalierung=- desktop=- anzeige=-", profile.Peek());
    }

    [TestMethod]
    public void SummarySplitsPhasesAndStartsNextWindowEmpty()
    {
        var profile = new FrameProfile();
        profile.SetEnabled(true);
        for (int index = 0; index < 19; index++) profile.Record(FramePhase.App, 2_050);
        profile.Record(FramePhase.App, 9_000);
        profile.Record(FramePhase.Display, 7_400);
        Assert.AreEqual("Anteile (ms, median/p95/max) app=2.1/2.1/9.0 n=20 schlaf=- kopie=- skalierung=- desktop=- anzeige=7.4/7.4/7.4 n=1",
            profile.TakeSummary());
        Assert.AreEqual("Anteile (ms, median/p95/max) app=- schlaf=- kopie=- skalierung=- desktop=- anzeige=-", profile.Peek());
    }

    [TestMethod]
    public void LongDurationsKeepExactMaximumAndNegativeCountsAsZero()
    {
        var profile = new FrameProfile();
        profile.SetEnabled(true);
        profile.Record(FramePhase.Copy, 250_000);
        profile.Record(FramePhase.Scale, -5);
        Assert.AreEqual("Anteile (ms, median/p95/max) app=- schlaf=- kopie=250.0/250.0/250.0 n=1 skalierung=0.0/0.0/0.0 n=1 desktop=- anzeige=-",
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
}
