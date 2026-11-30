using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;

namespace ProjektZeh.Tests;

/// <summary>Block #761: Die Frist begrenzt den Server, die Gutschrift fuer die Zertifikatspruefung ist gedeckelt.</summary>
[TestClass]
public sealed class NetworkDeadlineTests
{
    private long now;

    private NetworkDeadline Started(long limit = 10000)
    {
        var deadline = new NetworkDeadline(limit, () => now);
        deadline.Start();
        return deadline;
    }

    [TestMethod]
    public void SilentServerFailsAtTheLimit()
    {
        var deadline = Started();
        now = 9999;
        Assert.IsFalse(deadline.Expired);
        now = 10000;
        Assert.IsTrue(deadline.Expired, "Ohne Pruefung gibt es keine Gutschrift.");
    }

    [TestMethod]
    public void NotStartedDeadlineDoesNotRun()
    {
        var deadline = new NetworkDeadline(10000, () => now);
        now = 50000;
        Assert.IsFalse(deadline.IsRunning);
        Assert.AreEqual(0, deadline.ElapsedMilliseconds);
        deadline.BeginComputation();
        deadline.EndComputation();
        Assert.AreEqual(0, deadline.CreditedMilliseconds, "Vor dem Start wird nichts gutgeschrieben.");
        deadline.Start();
        now = 60000;
        Assert.IsTrue(deadline.Expired);
    }

    [TestMethod]
    public void CertificateCheckLongerThanTheLimitIsCredited()
    {
        // Urspruenglicher Fehler (TCG, 1 CPU): 11 s Kettenpruefung bei 10 s Frist.
        var deadline = Started();
        now = 1000;
        deadline.BeginComputation();
        now = 12000;
        Assert.AreEqual(1000, deadline.ElapsedMilliseconds, "Waehrend der Pruefung steht die Frist still.");
        Assert.IsFalse(deadline.Expired);
        deadline.EndComputation();
        Assert.AreEqual(11000, deadline.CreditedMilliseconds);
        now = 20999;
        Assert.IsFalse(deadline.Expired);
        now = 21000;
        Assert.IsTrue(deadline.Expired, "Nach der Pruefung laeuft die Frist fuer den Server weiter.");
    }

    [TestMethod]
    public void CreditIsCappedEvenWhileTheCheckRuns()
    {
        var deadline = Started();
        deadline.BeginComputation();
        now = NetworkDeadline.MaximumCreditMilliseconds + 9999;
        Assert.IsFalse(deadline.Expired);
        now = NetworkDeadline.MaximumCreditMilliseconds + 10000;
        Assert.IsTrue(deadline.Expired, "Eine teure Kette verlaengert die Frist hoechstens um den Deckel.");
        deadline.EndComputation();
        Assert.AreEqual(NetworkDeadline.MaximumCreditMilliseconds, deadline.CreditedMilliseconds);
    }

    [TestMethod]
    public void CapHoldsAcrossChecksAndRestarts()
    {
        var deadline = Started();
        deadline.BeginComputation();
        now = 20000;
        deadline.EndComputation();
        // Download: ein Block kommt an, die Frist beginnt neu; die verbrauchte Gutschrift bleibt verbraucht.
        deadline.Restart();
        deadline.BeginComputation();
        now = 40000;
        deadline.EndComputation();
        Assert.AreEqual(NetworkDeadline.MaximumCreditMilliseconds, deadline.CreditedMilliseconds);
        Assert.AreEqual(10000, deadline.ElapsedMilliseconds);
        Assert.IsTrue(deadline.Expired);
    }

    [TestMethod]
    public void ExpiredDeadlineIsNotRevived()
    {
        var deadline = Started();
        now = 10500;
        deadline.BeginComputation();
        now = 15000;
        deadline.EndComputation();
        Assert.AreEqual(0, deadline.CreditedMilliseconds);
        Assert.IsTrue(deadline.Expired);
    }

    [TestMethod]
    public void RejectsNonPositiveLimit()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => new NetworkDeadline(0));
    }
}
