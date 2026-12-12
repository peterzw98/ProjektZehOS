using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class NetworkRetryTests
{
    private static int Run(Exception? failure, int failures, out int calls)
    {
        int count = 0;
        try
        {
            return NetworkRetry.Run(() => { if (++count <= failures) throw failure!; return 7; }, CancellationToken.None, 0);
        }
        finally { calls = count; }
    }

    [TestMethod]
    public void TimeoutIsRetriedUntilSuccess()
    {
        Assert.AreEqual(7, Run(new IOException("Netzwerk-Zeitlimit erreicht."), 2, out int calls));
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    public void ConnectionFailureGivesUpAfterThreeAttempts()
    {
        var thrown = Assert.ThrowsException<IOException>(() => Run(new IOException("Failed to open TCP connection!"), 99, out _));
        StringAssert.Contains(thrown.Message, "TCP");
        Run(new IOException("x"), 1, out int calls);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public void ChecksumSizeAndMissingFileAreNotRetried()
    {
        foreach (Exception failure in new Exception[] { new InvalidDataException("Groesse"), new FileNotFoundException("404"), new EndOfStreamException("x") })
        {
            int calls = 0;
            try { NetworkRetry.Run<int>(() => { calls++; throw failure; }, CancellationToken.None, 0); Assert.Fail(); }
            catch (Exception caught) when (caught.GetType() == failure.GetType()) { }
            Assert.AreEqual(1, calls);
        }
    }

    [TestMethod]
    public void FailureAfterWrittenBytesIsNotRetried()
    {
        int calls = 0;
        bool wrote = false;
        var thrown = Assert.ThrowsException<EndOfStreamException>(() => NetworkRetry.Run(() =>
            NetworkRetry.NoRetryAfterWrite<int>(() => { calls++; wrote = true; throw new IOException("Netzwerk-Zeitlimit erreicht."); }, () => wrote),
            CancellationToken.None, 0));
        Assert.AreEqual(1, calls);
        StringAssert.Contains(thrown.Message, "Zeitlimit");
    }

    [TestMethod]
    public void FailureBeforeFirstByteIsStillRetried()
    {
        int calls = 0;
        Assert.AreEqual(7, NetworkRetry.Run(() => NetworkRetry.NoRetryAfterWrite(() =>
        { if (++calls < 3) throw new IOException("x"); return 7; }, () => false), CancellationToken.None, 0));
        Assert.AreEqual(3, calls);
    }
}
