using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;
using ProjektZeh.Runtime.Wasm;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class WasmNetworkTests
{
    private sealed class Connector : IAppNetworkConnector
    {
        public Connection Last { get; private set; } = null!;
        public bool LastTls { get; private set; }
        public bool Unavailable { get; set; }
        public IAppNetworkConnection Open(string host, int port, bool tls)
        {
            if (Unavailable) throw new AppNetworkUnavailableException(new InvalidOperationException());
            LastTls = tls;
            return Last = new Connection();
        }
    }

    private sealed class Connection : IAppNetworkConnection
    {
        public bool Closed { get; private set; }
        public int State { get; set; } = AppNetworkError.Again;
        public int Status() => State;
        public int Send(ReadOnlySpan<byte> data, out int written) { written = Math.Min(data.Length, 2); return State; }
        public int Receive(Span<byte> data, out int read) { read = 0; return State; }
        public void Close() => Closed = true;
    }

    [TestMethod]
    public void NetworkAccessRequiresExplicitCapability()
    {
        var connector = new Connector();
        var session = new WasmNetworkSession(connector, false);
        Assert.AreEqual(AppNetworkError.Access, session.Open("example.com", 80, 0, out int handle));
        Assert.AreEqual(0, handle);
        Assert.IsNull(connector.Last);
    }

    [TestMethod]
    public void RejectsInvalidEndpointsAndFlags()
    {
        var session = new WasmNetworkSession(new Connector(), true);
        Assert.AreEqual(AppNetworkError.Invalid, session.Open("bad host", 80, 0, out _));
        Assert.AreEqual(AppNetworkError.Invalid, session.Open("example.com", 0, 0, out _));
        Assert.AreEqual(AppNetworkError.NotSupported, session.Open("example.com", 80, 2, out _));
        Assert.AreEqual(AppNetworkError.NotSupported, session.Open("example.com", 80, 3, out _));
    }

    [TestMethod]
    public void TlsFlagReachesConnectorAndMissingPrerequisitesReportNoSystem()
    {
        var connector = new Connector();
        var session = new WasmNetworkSession(connector, true);
        Assert.AreEqual(AppNetworkError.Success, session.Open("example.com", 443, WasmNetworkSession.FlagTls, out _));
        Assert.IsTrue(connector.LastTls);
        Assert.AreEqual(AppNetworkError.Success, session.Open("example.com", 80, 0, out _));
        Assert.IsFalse(connector.LastTls);
        connector.Unavailable = true;
        Assert.AreEqual(AppNetworkError.NoSystem, session.Open("example.com", 443, WasmNetworkSession.FlagTls, out int handle));
        Assert.AreEqual(0, handle);
    }

    [TestMethod]
    public void PendingPartialSendEofAndClosureUseSessionHandles()
    {
        var connector = new Connector();
        var session = new WasmNetworkSession(connector, true);
        Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", 80, 0, out int handle));
        Assert.AreEqual(AppNetworkError.Again, session.Status(handle));
        connector.Last.State = AppNetworkError.Success;
        Assert.AreEqual(AppNetworkError.Success, session.Send(handle, [1, 2, 3], out int written));
        Assert.AreEqual(2, written);
        Assert.AreEqual(AppNetworkError.Success, session.Receive(handle, new byte[8], out int read));
        Assert.AreEqual(0, read);
        Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        Assert.IsTrue(connector.Last.Closed);
        Assert.AreEqual(AppNetworkError.BadHandle, session.Status(handle));
    }

    [TestMethod]
    public void EnforcesLimitAndClosesPendingConnectionAtSessionEnd()
    {
        var connector = new Connector();
        var session = new WasmNetworkSession(connector, true);
        for (int i = 0; i < WasmNetworkSession.MaximumConnections; i++)
            Assert.AreEqual(AppNetworkError.Success, session.Open("10.0.2.2", 80, 0, out _));
        var last = connector.Last;
        Assert.AreEqual(AppNetworkError.TooManyFiles, session.Open("10.0.2.2", 80, 0, out _));
        session.CloseAll();
        Assert.IsTrue(last.Closed);
        Assert.AreEqual(AppNetworkError.Access, session.Open("10.0.2.2", 80, 0, out _));
    }
}
