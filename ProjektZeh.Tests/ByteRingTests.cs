using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class ByteRingTests
{
    // Vergleich mit Queue<byte> ueber Wachstum und Umlauf hinweg; 10000 ist absichtlich keine Zweierpotenz.
    [TestMethod]
    [DataRow(1)]
    [DataRow(1024)]
    [DataRow(10000)]
    [DataRow(65536)]
    public void BehavesLikeAQueueUpToTheLimit(int limit)
    {
        var random = new Random(1156);
        var ring = new ByteRing(limit);
        var model = new Queue<byte>();
        for (int step = 0; step < 3000; step++)
        {
            var data = new byte[random.Next(0, Math.Min(limit, 9000) + 2)];
            random.NextBytes(data);
            int written = ring.Write(data);
            Assert.AreEqual(Math.Min(data.Length, limit - model.Count), written);
            for (int i = 0; i < written; i++) model.Enqueue(data[i]);

            var target = new byte[random.Next(0, Math.Min(limit, 9000) + 2)];
            int peeked = ring.Peek(target);
            Assert.AreEqual(Math.Min(target.Length, model.Count), peeked);
            int taken = random.Next(0, peeked + 1);
            ring.Skip(taken);
            for (int i = 0; i < taken; i++) Assert.AreEqual(model.Dequeue(), target[i]);
            Assert.AreEqual(model.Count, ring.Count);
            Assert.AreEqual(limit - model.Count, ring.Free);
        }
        var rest = new byte[limit + 1];
        int read = ring.Read(rest);
        CollectionAssert.AreEqual(model.ToArray(), rest[..read]);
        Assert.AreEqual(0, ring.Count);
    }

    [TestMethod]
    public void SkipBeyondContentThrowsAndKeepsTheContent()
    {
        var ring = new ByteRing(16);
        ring.Write(new byte[] { 1, 2 });
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => ring.Skip(3));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => ring.Skip(-1));
        Assert.AreEqual(2, ring.Count);
    }
}
