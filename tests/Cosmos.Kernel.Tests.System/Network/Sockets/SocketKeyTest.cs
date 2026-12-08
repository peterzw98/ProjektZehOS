// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.CompilerServices;
using Cosmos.Kernel.Plugs.System.Net.Sockets;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Network.Sockets;

public class SocketKeyTest
{
    // The host GC, unlike the kernel's, moves objects. Every test reads the
    // addresses inside a no-GC region so they stay put while compared.
    private const long NoGcBudget = 16 * 1024 * 1024;

    [Test]
    public void Key_IsTheFullAddress()
    {
        Assert.That(GC.TryStartNoGCRegion(NoGcBudget), Is.True);
        try
        {
            object socket = new();
            nint address = Unsafe.As<object, nint>(ref socket);
            // Host heaps on x64 lie above 4 GiB, where a key of the low
            // 32 bits differs from the address (ZehOS #1037).
            Assume.That((ulong)address, Is.GreaterThan((ulong)uint.MaxValue));

            Assert.That(SocketKey.Of(socket), Is.EqualTo(address));
        }
        finally
        {
            GC.EndNoGCRegion();
        }
    }

    [Test]
    public void SameSocket_KeepsItsKey()
    {
        Assert.That(GC.TryStartNoGCRegion(NoGcBudget), Is.True);
        try
        {
            object socket = new();
            Assert.That(SocketKey.Of(socket), Is.EqualTo(SocketKey.Of(socket)));
        }
        finally
        {
            GC.EndNoGCRegion();
        }
    }

    [Test]
    public void LiveSockets_HaveDistinctKeys()
    {
        const int count = 10_000;
        object[] sockets = new object[count];
        Assert.That(GC.TryStartNoGCRegion(NoGcBudget), Is.True);
        try
        {
            HashSet<nint> keys = [];
            for (int i = 0; i < count; i++)
            {
                sockets[i] = new object();
                keys.Add(SocketKey.Of(sockets[i]));
            }

            Assert.That(keys, Has.Count.EqualTo(count));
        }
        finally
        {
            GC.EndNoGCRegion();
        }
    }
}
