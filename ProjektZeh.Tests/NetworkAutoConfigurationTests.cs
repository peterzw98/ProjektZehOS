using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class NetworkAutoConfigurationTests
{
    [TestMethod]
    public void RequestsDhcpWhenLinkHasNoAddressAndStopsOnCancellation()
    {
        var network = new FakeNetwork(new(true, true, null));
        using var cancellation = new CancellationTokenSource();
        NetworkAutoConfiguration.Run(network, new(_ => { }, cancellation.Token), _ => cancellation.Cancel(), 1);
        Assert.AreEqual(1, network.Calls);
        Assert.AreEqual("auto-dhcp", network.Operation);
        Assert.AreEqual(0, network.Arguments!.Length);
    }

    [TestMethod]
    [DataRow(false, false, null)]
    [DataRow(true, false, null)]
    public void DoesNothingWithoutLink(bool adapter, bool link, string? address)
    {
        var network = new FakeNetwork(new(adapter, link, address));
        var tasks = new BackgroundTaskService();
        using var read = new ManualResetEventSlim();
        network.Read = () => read.Set();
        Assert.IsTrue(tasks.Start("auto", context => NetworkAutoConfiguration.Run(network, context, _ => { }, 1)).IsOK());
        Assert.IsTrue(read.Wait(2000));
        Assert.IsTrue(tasks.StopAll(2000));
        Assert.AreEqual(0, network.Calls);
    }

    [TestMethod]
    public void WithAnAddressSyncsTheClockAtMostThreeTimes()
    {
        // Etappe 12.2: kein DHCP bei vorhandener Adresse, aber Zeitabgleich mit dem Standardserver; ein Fehler wird
        // hoechstens dreimal je Lauf wiederholt, damit ein unerreichbarer Server nicht endlos Netzverkehr erzeugt.
        var network = new FakeNetwork(new(true, true, "10.0.2.15"));
        var operations = new List<string>();
        network.ExecuteWork = _ => { lock (operations) operations.Add(network.Operation + " " + string.Join(' ', network.Arguments!)); return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "kein NTP"); };
        var tasks = new BackgroundTaskService();
        var logs = new List<string>();
        Assert.IsTrue(tasks.Start("auto", context => NetworkAutoConfiguration.Run(network, context, text => { lock (logs) logs.Add(text); }, 1)).IsOK());
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref network.Calls) >= 3, 2000));
        Thread.Sleep(50);
        Assert.IsTrue(tasks.StopAll(2000));
        CollectionAssert.AreEqual(new[] { "time pool.ntp.org", "time pool.ntp.org", "time pool.ntp.org" }, operations);
        Assert.AreEqual(3, logs.Count);
        StringAssert.StartsWith(logs[0], "Zeitabgleich fehlgeschlagen");
    }

    [TestMethod]
    public void LogsRepeatedFailureOnce()
    {
        var network = new FakeNetwork(new(true, true, null));
        var tasks = new BackgroundTaskService();
        var logs = new List<string>();
        Assert.IsTrue(tasks.Start("auto", context => NetworkAutoConfiguration.Run(network, context, text => logs.Add(text), 1)).IsOK());
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref network.Calls) >= 3, 2000));
        Assert.IsTrue(tasks.StopAll(2000));
        CollectionAssert.AreEqual(new[] { "kein DHCP" }, logs);
    }

    [TestMethod]
    [DataRow(false, false, null, "Kein Netzwerkadapter")]
    [DataRow(true, false, null, "Keine Verbindung")]
    [DataRow(true, true, null, "Suche nach Netzwerk ...")]
    [DataRow(true, true, "10.0.2.15", "Verbunden")]
    public void StatusDescribesConnection(bool adapter, bool link, string? address, string text)
        => Assert.AreEqual(text, new NetworkStatus(adapter, link, address).Text);

    [TestMethod]
    public void RestartAfterFailedPowerActionWaitsForPreviousDhcp()
    {
        var network = new FakeNetwork(new(true, true, null));
        var tasks = new BackgroundTaskService();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int active = 0, maximum = 0;
        network.ExecuteWork = token =>
        {
            int count = Interlocked.Increment(ref active);
            maximum = Math.Max(maximum, count);
            entered.Set(); release.Wait(CancellationToken.None);
            Interlocked.Decrement(ref active);
            return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "kein DHCP");
        };
        var automatic = new NetworkAutoConfiguration(network, tasks, _ => { });
        Assert.IsTrue(automatic.Start().IsOK());
        Assert.IsTrue(entered.Wait(2000));
        automatic.Stop();
        Assert.IsFalse(tasks.StopAll(0));
        Assert.IsTrue(automatic.Start().IsOK());
        Assert.AreEqual(1, Volatile.Read(ref network.Calls));
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref network.Calls) >= 2, 2000));
        automatic.Stop();
        Assert.IsTrue(tasks.StopAll(2000));
        Assert.AreEqual(1, maximum);
    }

    [TestMethod]
    public void SelfRestartSucceedsWhenAllTaskSlotsAreTaken()
    {
        // #244: net auto endet (Fehlschlag des DHCP-Aufrufs ohne Abbruch zaehlt nicht), alle anderen Plaetze sind belegt.
        var network = new FakeNetwork(new(true, true, null));
        var tasks = new BackgroundTaskService();
        var logs = new List<string>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        network.ExecuteWork = _ => { entered.Set(); release.Wait(CancellationToken.None); return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "kein DHCP"); };
        var automatic = new NetworkAutoConfiguration(network, tasks, text => { lock (logs) logs.Add(text); });
        try
        {
            Assert.IsTrue(automatic.Start().IsOK());
            Assert.IsTrue(entered.Wait(2000));
            for (int i = 1; i < BackgroundTaskService.Capacity; i++)
                Assert.IsTrue(tasks.Start("wait", context => context.Sleep(Timeout.Infinite)).IsOK());
            var autoId = tasks.Snapshot().Single(x => x.Name == "net auto").Id;
            Assert.IsTrue(tasks.Cancel(autoId).IsOK());
            release.Set();
            Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref network.Calls) >= 2, 2000));
            lock (logs) CollectionAssert.DoesNotContain(logs, "Netzwerkautomatik nicht gestartet: Aufgabenlimit erreicht (8); laufende Aufgaben zuerst abbrechen.");
        }
        finally { automatic.Stop(); Assert.IsTrue(tasks.StopAll(2000)); }
    }

    // Bedienbarkeit S3: gespeicherte Wahl der Seite „Netzwerk“.
    [TestMethod]
    public void StoredStatic_ExecutesStaticNotDhcp()
    {
        var network = new FakeNetwork(new(true, true, null));
        var stored = NetworkPreferencesTests.Static();
        using var cancellation = new CancellationTokenSource();
        NetworkAutoConfiguration.Run(network, new(_ => { }, cancellation.Token), _ => cancellation.Cancel(), 1, () => stored);
        Assert.AreEqual(1, network.Calls);
        Assert.AreEqual("auto-static", network.Operation, "auto-: der Dienst prueft unter seiner Sperre, ob die Shell schon gesetzt hat.");
        CollectionAssert.AreEqual(new[] { "192.168.10.20", "255.255.255.0", "192.168.10.1", "192.168.10.2" }, network.Arguments);
    }

    [TestMethod]
    public void NoFile_UsesDhcp()
    {
        // Ohne /data liefert NetworkPreferences den Standard; eine Ausnahme beim Lesen faellt ebenfalls auf DHCP.
        foreach (Func<NetworkSettings>? settings in new Func<NetworkSettings>?[] { null, () => new NetworkSettings(), () => throw new InvalidOperationException("kaputt") })
        {
            var network = new FakeNetwork(new(true, true, null));
            using var cancellation = new CancellationTokenSource();
            NetworkAutoConfiguration.Run(network, new(_ => { }, cancellation.Token), _ => cancellation.Cancel(), 1, settings);
            Assert.AreEqual("auto-dhcp", network.Operation);
            Assert.AreEqual(0, network.Arguments!.Length);
        }
    }

    [TestMethod]
    public void StoredTimeServer_UsedForSync()
    {
        var network = new FakeNetwork(new(true, true, "10.0.2.15"));
        // Bei jedem Versuch neu gelesen: eine spaeter gespeicherte Wahl gilt ohne Neustart der Automatik.
        var stored = new NetworkSettings();
        network.ExecuteWork = _ => { stored = stored with { TimeServer = "zeit.example.org" }; return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "kein NTP"); };
        var operations = new List<string>();
        using var cancellation = new CancellationTokenSource();
        NetworkAutoConfiguration.Run(network, new(_ => { }, cancellation.Token),
            _ => { operations.Add(network.Operation + " " + string.Join(' ', network.Arguments!)); if (operations.Count == 2) cancellation.Cancel(); }, 1, () => stored);
        CollectionAssert.AreEqual(new[] { "time pool.ntp.org", "time zeit.example.org" }, operations);
    }

    private sealed class FakeNetwork(NetworkStatus status) : INetworkService
    {
        public int Calls;
        public string? Operation;
        public string[]? Arguments;
        public Action? Read;
        public Func<CancellationToken, ResultObject<string>>? ExecuteWork;
        public NetworkStatus Status { get { Read?.Invoke(); return status; } }
        public ResultObject<string> Execute(string operation, string[] arguments, CancellationToken cancellation)
        {
            Operation = operation; Arguments = arguments; Interlocked.Increment(ref Calls);
            if (ExecuteWork != null) return ExecuteWork(cancellation);
            return ResultObjectFactory.CreateFailure<string>(ResultCode.Failure, "kein DHCP");
        }
    }
}
