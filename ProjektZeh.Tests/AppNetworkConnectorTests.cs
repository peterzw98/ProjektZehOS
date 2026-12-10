using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;

namespace ProjektZeh.Network
{
    internal static class CosmosNetworkService
    {
        internal static readonly object Gate = new();
        internal static ManualResetEventSlim? ResolveEntered;
        internal static ManualResetEventSlim? ResolveContinue;
        internal static void EnsureAddress() { }
        internal static IPAddress Resolve(string host, CancellationToken token)
        {
            ResolveEntered?.Set();
            ResolveContinue?.Wait(5000, token);
            return host == "localhost" ? IPAddress.Loopback : IPAddress.Parse(host);
        }
    }
}

namespace ProjektZeh.Update
{
    internal static class CosmosHttpUpdateSource
    {
        internal static void RandomizeTcpStart() { }
    }
}

namespace ProjektZeh.Tests
{
    [TestClass]
    public sealed class AppNetworkConnectorTests
    {
        // Grosszuegige Obergrenze: der erste TLS-Handshake im Prozess (SChannel-Kaltstart) kann auf ausgelasteten CI-Runnern
        // Sekunden dauern; ein Erfolg kehrt sofort zurueck, nur ein echter Fehler wartet so lange.
        private static void WaitFor(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < 30000) Thread.Sleep(10);
            Assert.IsTrue(ready(), "Netzwerkzustand wurde nicht rechtzeitig erreicht.");
        }

        [TestMethod]
        public void ClosedPendingConnectionDoesNotConnect()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            lock (ProjektZeh.Network.CosmosNetworkService.Gate)
            {
                Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
                Assert.AreEqual(AppNetworkError.Again, session.Status(handle));
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            }
            Thread.Sleep(100);
            Assert.IsFalse(listener.Pending(), "Eine geschlossene ausstehende Verbindung darf nicht starten.");
        }

        // #834: net_close gibt den Platz der App sofort frei, der Worker beendet die Verbindung aber erst spaeter. Zaehlte der
        // Kernel solche Verbindungen noch mit, scheiterte das net_open direkt nach net_close mit EMFILE (NetSurf: leere
        // Folgeseite, wenn eine neue Seite die Abrufe der alten abbricht). Unter CosmosNetworkService.Gate kann der Worker
        // einen verbundenen Socket nicht schliessen; die Verbindungen bleiben also sicher "schliessend, aber nicht beendet".
        [TestMethod]
        public void ClosedConnectionsDoNotBlockNewOpenWhileWorkerFinishesThem()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            var handles = new int[AppNetworkTestSession.MaximumConnections];
            var peers = new System.Collections.Generic.List<Socket>();
            try
            {
                for (int i = 0; i < handles.Length; i++)
                {
                    Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out handles[i]));
                    peers.Add(listener.AcceptSocket());
                }
                foreach (int handle in handles) WaitFor(() => session.Status(handle) == AppNetworkError.Success);
                int again;
                lock (ProjektZeh.Network.CosmosNetworkService.Gate)
                {
                    foreach (int handle in handles) Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                    Assert.AreEqual(handles.Length, CosmosAppNetworkConnector.OpenConnections, "Worker kann unter der Sperre nicht schliessen");
                    Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out again),
                        "geschlossene Verbindungen duerfen kein neues net_open sperren");
                }
                peers.Add(listener.AcceptSocket());
                Assert.AreEqual(AppNetworkError.Success, session.Close(again));
            }
            finally { foreach (Socket peer in peers) peer.Dispose(); }
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
        }

        // #834: Die Gesamtgrenze (2 x MaximumConnections) bleibt: Unter der Netzsperre bleiben vier geschlossene und vier neu
        // geschlossene Verbindungen im Worker, das neunte net_open liefert EMFILE.
        [TestMethod]
        public void TotalWorkerLimitStillRefusesNinthOpenWhileWorkerLags()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            var handles = new int[AppNetworkTestSession.MaximumConnections];
            var peers = new System.Collections.Generic.List<Socket>();
            try
            {
                for (int i = 0; i < handles.Length; i++)
                {
                    Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out handles[i]));
                    peers.Add(listener.AcceptSocket());
                }
                foreach (int handle in handles) WaitFor(() => session.Status(handle) == AppNetworkError.Success);
                lock (ProjektZeh.Network.CosmosNetworkService.Gate)
                {
                    foreach (int handle in handles) Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                    for (int i = 0; i < handles.Length; i++)
                    {
                        Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int next));
                        Assert.AreEqual(AppNetworkError.Success, session.Close(next));
                    }
                    Assert.AreEqual(2 * handles.Length, CosmosAppNetworkConnector.OpenConnections);
                    Assert.AreEqual(AppNetworkError.TooManyFiles, session.Open("127.0.0.1", port, 0, out _), "neuntes net_open muss EMFILE liefern");
                }
            }
            finally { foreach (Socket peer in peers) peer.Dispose(); }
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
        }

        [TestMethod]
        public void CloseReturnsWhileResolutionIsBlockedAndPreventsConnect()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var entered = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            ProjektZeh.Network.CosmosNetworkService.ResolveEntered = entered;
            ProjektZeh.Network.CosmosNetworkService.ResolveContinue = proceed;
            try
            {
                var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
                Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
                Assert.IsTrue(entered.Wait(5000));
                var clock = Stopwatch.StartNew();
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                Assert.IsTrue(clock.ElapsedMilliseconds < 500, "Close darf nicht auf DNS warten.");
                proceed.Set();
                Thread.Sleep(100);
                Assert.IsFalse(listener.Pending(), "Nach Abbruch waehrend DNS darf kein Connect starten.");
            }
            finally
            {
                proceed.Set();
                ProjektZeh.Network.CosmosNetworkService.ResolveEntered = null;
                ProjektZeh.Network.CosmosNetworkService.ResolveContinue = null;
            }
        }

        [TestMethod]
        public void CloseBeforeConnectPreventsConnection()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var entered = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            CosmosAppNetworkConnector.BeforeConnect = () => { entered.Set(); proceed.Wait(5000); };
            try
            {
                var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
                Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
                Assert.IsTrue(entered.Wait(5000));
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                proceed.Set();
                Thread.Sleep(100);
                Assert.IsFalse(listener.Pending());
            }
            finally
            {
                proceed.Set();
                CosmosAppNetworkConnector.BeforeConnect = null;
            }
        }

        [TestMethod]
        public void CloseDoesNotBlockOnConnectAndOrphanIsClosedAfterReturn()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var entered = new ManualResetEventSlim();
            using var proceed = new ManualResetEventSlim();
            CosmosAppNetworkConnector.AfterConnect = () => { entered.Set(); proceed.Wait(5000); };
            try
            {
                var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
                Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
                Assert.IsTrue(entered.Wait(5000));
                var clock = Stopwatch.StartNew();
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                Assert.IsTrue(clock.ElapsedMilliseconds < 500, "Close darf nicht auf Connect warten.");
                proceed.Set();
                WaitFor(listener.Pending);
                using Socket peer = listener.AcceptSocket();
                peer.ReceiveTimeout = 5000;
                try { Assert.AreEqual(0, peer.Receive(new byte[1]), "Verwaister Socket muss geschlossen werden."); }
                catch (SocketException exception) when (exception.SocketErrorCode == SocketError.ConnectionReset) { }
            }
            finally
            {
                proceed.Set();
                CosmosAppNetworkConnector.AfterConnect = null;
            }
        }

        [TestMethod]
        public void TimedOutPendingConnectionDoesNotStartLater()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            // Kurze Frist statt der 10 s des Kernels; geprueft wird das Verhalten nach Ablauf, nicht die Dauer.
            CosmosAppNetworkConnector.TimeoutMs = 1000;
            try
            {
                lock (ProjektZeh.Network.CosmosNetworkService.Gate)
                {
                    Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
                    var clock = Stopwatch.StartNew();
                    while (session.Status(handle) == AppNetworkError.Again && clock.ElapsedMilliseconds < 5000) Thread.Sleep(50);
                    Assert.AreEqual(AppNetworkError.TimedOut, session.Status(handle));
                    Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                }
            }
            finally { CosmosAppNetworkConnector.TimeoutMs = 10000; }
            Thread.Sleep(100);
            Assert.IsFalse(listener.Pending(), "Ein abgelaufener Verbindungsversuch darf nicht spaeter starten.");
        }

        // N5-0: Sitzungen mit eigenem Kontingent (frueher Wasm und native Laeufe) teilen den Worker, zaehlen aber je Kontingent; der Puffer folgt dem Kontingent.
        [TestMethod]
        public void ConnectorCountsAndBuffersPerQuota()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var first = new CosmosAppNetworkConnector(new AppNetworkQuota(1, 1024));
            var second = new CosmosAppNetworkConnector(new AppNetworkQuota(1, 1024));
            IAppNetworkConnection a = first.Open("127.0.0.1", port, false);
            IAppNetworkConnection? b = null;
            try
            {
                Assert.ThrowsException<AppNetworkCapacityException>(() => first.Open("127.0.0.1", port, false));
                b = second.Open("127.0.0.1", port, false);
                WaitFor(() => a.Status() != AppNetworkError.Again);
                Assert.AreEqual(AppNetworkError.Success, a.Status());
                Assert.AreEqual(AppNetworkError.Success, a.Send(new byte[2048], out int written));
                Assert.AreEqual(1024, written, "Sendepuffer nach dem Kontingent");
            }
            finally
            {
                a.Close();
                b?.Close();
            }
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
            // Nach dem Schliessen ist das Kontingent wieder frei.
            IAppNetworkConnection again = first.Open("127.0.0.1", port, false);
            again.Close();
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
        }

        [TestMethod]
        public void WorkerReportsDnsFailureSeparately()
        {
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            Assert.AreEqual(AppNetworkError.Success, session.Open("missing.invalid", 80, 0, out int handle));
            WaitFor(() => session.Status(handle) != AppNetworkError.Again);
            Assert.AreEqual(AppNetworkError.NameNotFound, session.Status(handle));
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        }

        [TestMethod]
        public void WorkerReportsRefusedConnection()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
            WaitFor(() => session.Status(handle) != AppNetworkError.Again);
            Assert.AreEqual(AppNetworkError.ConnectionRefused, session.Status(handle));
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        }

        [TestMethod]
        public void WorkerReportsResetConnection()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
            using (Socket peer = listener.AcceptSocket())
            {
                // Linger mit Frist 0 schliesst mit RST statt FIN.
                peer.LingerState = new LingerOption(true, 0);
            }
            WaitFor(() => session.Receive(handle, new byte[1], out _) is not (AppNetworkError.Again or AppNetworkError.Success));
            Assert.AreEqual(AppNetworkError.ConnectionReset, session.Receive(handle, new byte[1], out int count));
            Assert.AreEqual(0, count);
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        }

        private sealed class TestAuthority : IDisposable
        {
            private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            internal X509Certificate2 Root { get; }

            internal TestAuthority(string name)
            {
                var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
                Root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(30));
            }

            internal byte[] Pem => Encoding.ASCII.GetBytes(Root.ExportCertificatePem());

            internal X509Certificate2 Issue(string address, DateTimeOffset notBefore, DateTimeOffset notAfter)
            {
                using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var request = new CertificateRequest("CN=server", leafKey, HashAlgorithmName.SHA256);
                var names = new SubjectAlternativeNameBuilder();
                if (IPAddress.TryParse(address, out IPAddress? ip)) names.AddIpAddress(ip);
                else names.AddDnsName(address);
                request.CertificateExtensions.Add(names.Build());
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
                byte[] serial = RandomNumberGenerator.GetBytes(8);
                using X509Certificate2 leaf = request.Create(Root, notBefore, notAfter, serial);
                // SslStream braucht unter Linux einen exportierbaren Schluessel; PFX-Umweg wie in den .NET-Beispielen.
                return X509CertificateLoader.LoadPkcs12(leaf.CopyWithPrivateKey(leafKey).Export(X509ContentType.Pfx), null);
            }

            internal X509Certificate2 Issue(string address) =>
                Issue(address, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));

            public void Dispose() { Root.Dispose(); key.Dispose(); }
        }

        private static AppNetworkTestSession TlsSession(byte[] trustedPem)
        {
            var anchors = TlsTransport.LoadAnchors(trustedPem);
            return new(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota, (host, deadline) => CosmosAppNetworkConnector.CreateAppClient(host,
                bytes => RandomNumberGenerator.Fill(bytes), () => anchors, DateTime.UtcNow, deadline)), true);
        }

        // Antwortet nach der Anfrage mit response und beendet mit oder ohne close_notify.
        private static (int Port, Task Done) TlsServer(TcpListener listener, X509Certificate2 certificate, byte[] response, bool closeNotify)
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task done = Task.Run(async () =>
            {
                using Socket peer = listener.AcceptSocket();
                using var stream = new SslStream(new NetworkStream(peer, false));
                try
                {
                    await stream.AuthenticateAsServerAsync(certificate);
                    var request = new byte[4];
                    await stream.ReadExactlyAsync(request).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                    await stream.WriteAsync(response);
                    if (closeNotify)
                    {
                        await stream.ShutdownAsync();
                        // Den Peer erst nach seinem Ende schliessen: SChannel verwirft sonst noch ausstehende Daten.
                        while (await stream.ReadAsync(request).AsTask().WaitAsync(TimeSpan.FromSeconds(5)) != 0) { }
                    }
                }
                catch (AuthenticationException) { }
                catch (IOException) { }
            });
            return (port, done);
        }

        private static byte[] ReadAll(AppNetworkTestSession session, int handle, out int result)
        {
            var data = new System.Collections.Generic.List<byte>();
            var buffer = new byte[AppNetworkTestSession.MaximumTransferBytes];
            int last = AppNetworkError.Again;
            WaitFor(() =>
            {
                last = session.Receive(handle, buffer, out int count);
                for (int i = 0; i < count; i++) data.Add(buffer[i]);
                return last != AppNetworkError.Again && (last != AppNetworkError.Success || count == 0);
            });
            result = last;
            return data.ToArray();
        }

        private static int Handshake(AppNetworkTestSession session, int port, out int handle, string host = "127.0.0.1")
        {
            Assert.AreEqual(AppNetworkError.Success, session.Open(host, port, AppNetworkTestSession.FlagTls, out handle));
            int id = handle;
            WaitFor(() => session.Status(id) != AppNetworkError.Again);
            return session.Status(handle);
        }

        [TestMethod]
        public void TlsTransfersLargeResponseAndEndsWithCloseNotify()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            using X509Certificate2 certificate = authority.Issue("127.0.0.1");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            byte[] response = new byte[3 * AppNetworkTestSession.MaximumTransferBytes + 17];
            for (int i = 0; i < response.Length; i++) response[i] = (byte)i;
            var (port, done) = TlsServer(listener, certificate, response, true);
            var session = TlsSession(authority.Pem);
            Assert.AreEqual(AppNetworkError.Success, Handshake(session, port, out int handle));
            Assert.AreEqual(AppNetworkError.Success, session.Send(handle, "ping"u8, out int written));
            Assert.AreEqual(4, written);
            CollectionAssert.AreEqual(response, ReadAll(session, handle, out int result));
            Assert.AreEqual(AppNetworkError.Success, result, "close_notify ist ein regulaeres Ende.");
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            Assert.IsTrue(done.Wait(5000));
        }

        [TestMethod]
        public void TlsEndWithoutCloseNotifyReportsResetAfterData()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            using X509Certificate2 certificate = authority.Issue("127.0.0.1");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var (port, done) = TlsServer(listener, certificate, "pong"u8.ToArray(), false);
            var session = TlsSession(authority.Pem);
            Assert.AreEqual(AppNetworkError.Success, Handshake(session, port, out int handle));
            Assert.AreEqual(AppNetworkError.Success, session.Send(handle, "ping"u8, out _));
            CollectionAssert.AreEqual("pong"u8.ToArray(), ReadAll(session, handle, out int result));
            Assert.AreEqual(AppNetworkError.ConnectionReset, result);
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            Assert.IsTrue(done.Wait(5000));
        }

        [TestMethod]
        public void TlsRejectsWrongNameForeignAuthorityAndExpiredCertificate()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            using var foreign = new TestAuthority("Fremde CA");
            using X509Certificate2 wrongName = authority.Issue("10.9.9.9");
            using X509Certificate2 foreignCertificate = foreign.Issue("127.0.0.1");
            using X509Certificate2 expired = authority.Issue("127.0.0.1", DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
            foreach (X509Certificate2 certificate in new[] { wrongName, foreignCertificate, expired })
            {
                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                var (port, done) = TlsServer(listener, certificate, [], true);
                var session = TlsSession(authority.Pem);
                Assert.AreEqual(AppNetworkError.NotPermitted, Handshake(session, port, out int handle), certificate.Subject);
                Assert.AreEqual(AppNetworkError.NotPermitted, session.Send(handle, "ping"u8, out int written));
                Assert.AreEqual(0, written);
                Assert.IsTrue(done.Wait(5000));
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            }
        }

        // #770: Der Worker hebt seine Klasse nur fuer die Rechenschritte des Handshakes an und setzt sie immer zurueck,
        // auch bei abgelehnter Kette; Socketaufrufe (Connect, Transfer) liegen ausserhalb. ApplyClass ist global, der Worker
        // ein Singleton: Aufgezeichnet wird erst ohne offene Verbindung und bis keine mehr offen ist, damit Restarbeit
        // frueherer Tests weder hinein- noch abgeschnitten wird. null markiert einen Socketschritt.
        private static System.Collections.Generic.List<(int Thread, Scheduling.ThreadClass? Class)> RecordClasses(Action body)
        {
            var calls = new System.Collections.Generic.List<(int, Scheduling.ThreadClass?)>();
            void Add(Scheduling.ThreadClass? value) { lock (calls) calls.Add((Environment.CurrentManagedThreadId, value)); }
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
            var original = Scheduling.ThreadStarter.ApplyClass;
            Scheduling.ThreadStarter.ApplyClass = threadClass => Add(threadClass);
            CosmosAppNetworkConnector.BeforeConnect = () => Add(null);
            CosmosAppNetworkConnector.BeforeTransfer = () => Add(null);
            try
            {
                body();
                WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
            }
            finally
            {
                Scheduling.ThreadStarter.ApplyClass = original;
                CosmosAppNetworkConnector.BeforeConnect = null;
                CosmosAppNetworkConnector.BeforeTransfer = null;
            }
            lock (calls) return [.. calls];
        }

        private static void AssertBoostsArePaired(System.Collections.Generic.List<(int Thread, Scheduling.ThreadClass? Class)> calls)
        {
            Assert.IsTrue(calls.Exists(call => call.Class == Scheduling.ThreadClass.Interactive), "keine Anhebung im Handshake");
            Assert.IsTrue(calls.Exists(call => call.Class == null), "kein Socketschritt aufgezeichnet");
            Assert.IsFalse(calls.Exists(call => call.Thread == Environment.CurrentManagedThreadId), "nur der Worker wechselt die Klasse");
            foreach (var thread in calls.ConvertAll(call => call.Thread).Distinct())
            {
                Scheduling.ThreadClass current = Scheduling.ThreadClass.Normal;
                foreach (var (_, value) in calls.FindAll(call => call.Thread == thread))
                {
                    if (value == null)
                    {
                        Assert.AreEqual(Scheduling.ThreadClass.Normal, current, "Socketschritt in Klasse Interaktiv");
                        continue;
                    }
                    Assert.AreNotEqual(current, value.Value, "Wechsel nicht paarig");
                    current = value.Value;
                }
                Assert.AreEqual(Scheduling.ThreadClass.Normal, current, "Worker bleibt nicht in Interaktiv");
            }
        }

        [TestMethod]
        [DoNotParallelize]
        public void TlsHandshakeRaisesWorkerClassOnlyWhileComputingAndResetsIt()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            using X509Certificate2 certificate = authority.Issue("127.0.0.1");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var (port, done) = TlsServer(listener, certificate, "pong"u8.ToArray(), true);
            var session = TlsSession(authority.Pem);
            var calls = RecordClasses(() =>
            {
                Assert.AreEqual(AppNetworkError.Success, Handshake(session, port, out int handle));
                Assert.AreEqual(AppNetworkError.Success, session.Send(handle, "ping"u8, out _));
                CollectionAssert.AreEqual("pong"u8.ToArray(), ReadAll(session, handle, out int result));
                Assert.AreEqual(AppNetworkError.Success, result);
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
                Assert.IsTrue(done.Wait(5000));
            });
            AssertBoostsArePaired(calls);
        }

        [TestMethod]
        [DoNotParallelize]
        public void RejectedCertificateResetsWorkerClass()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            using var foreign = new TestAuthority("Fremde CA");
            using X509Certificate2 certificate = foreign.Issue("127.0.0.1");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var (port, done) = TlsServer(listener, certificate, [], true);
            var session = TlsSession(authority.Pem);
            var calls = RecordClasses(() =>
            {
                Assert.AreEqual(AppNetworkError.NotPermitted, Handshake(session, port, out int handle));
                Assert.IsTrue(done.Wait(5000));
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            });
            AssertBoostsArePaired(calls);
        }

        [TestMethod]
        public void TlsPeerWithoutTlsAndAbortedHandshakeAreReported()
        {
            static void ReadClientHello(Socket peer)
            {
                // Ungelesene TCP-Daten fuehren unter Windows beim Schliessen zu RST statt zum beabsichtigten FIN.
                using var transport = new NetworkStream(peer, false);
                var header = new byte[5];
                transport.ReadExactly(header);
                transport.ReadExactly(new byte[(header[3] << 8) | header[4]]);
            }

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var authority = new TestAuthority("ZehOS Test-CA");
            Task plain = Task.Run(() =>
            {
                using Socket peer = listener.AcceptSocket();
                ReadClientHello(peer);
                peer.Send("HTTP/1.0 400 Bad Request\r\n\r\n"u8.ToArray());
                peer.Shutdown(SocketShutdown.Both);
            });
            var session = TlsSession(authority.Pem);
            Assert.AreEqual(AppNetworkError.Protocol, Handshake(session, port, out int handle));
            Assert.IsTrue(plain.Wait(5000));
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            Task aborted = Task.Run(() =>
            {
                using Socket peer = listener.AcceptSocket();
                ReadClientHello(peer);
                peer.Shutdown(SocketShutdown.Both);
            });
            Assert.AreEqual(AppNetworkError.ConnectionReset, Handshake(session, port, out handle));
            Assert.IsTrue(aborted.Wait(5000));
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        }

        [TestMethod]
        public void TlsHandshakeDeadlineHoldsWithoutStatusCalls()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var authority = new TestAuthority("ZehOS Test-CA");
            // Der Server nimmt die Verbindung an und schweigt laenger als die (fuer den Test verkuerzte) Frist; die App
            // fragt nur Send ab, nie Status.
            CosmosAppNetworkConnector.TimeoutMs = 1000;
            try
            {
                Task silent = Task.Run(() =>
                {
                    using Socket peer = listener.AcceptSocket();
                    Thread.Sleep(2500);
                });
                var session = TlsSession(authority.Pem);
                Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, AppNetworkTestSession.FlagTls, out int handle));
                var clock = Stopwatch.StartNew();
                int result = AppNetworkError.Again;
                while (result == AppNetworkError.Again && clock.ElapsedMilliseconds < 5000)
                {
                    result = session.Send(handle, "ping"u8, out _);
                    Thread.Sleep(50);
                }
                Assert.AreEqual(AppNetworkError.TimedOut, result);
                Assert.IsTrue(silent.Wait(5000));
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            }
            finally { CosmosAppNetworkConnector.TimeoutMs = 10000; }
        }

        [TestMethod]
        public void TlsCertificateCheckLongerThanTheDeadlineDoesNotTimeOut()
        {
            // Block #761: unter TCG mit 1 CPU dauerte die Kettenpruefung laenger als die Frist; die App fragt den Status
            // waehrend der Pruefung ab (Handshake), die Frist muss dabei stillstehen und danach weiterlaufen.
            using var authority = new TestAuthority("ZehOS Test-CA");
            using X509Certificate2 certificate = authority.Issue("127.0.0.1");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            // Eigener Thread statt TlsServer (Threadpool): Ein unter Testlast spaet startender Server verbraeuchte die
            // 4-s-Frist mit Warten, nicht mit der Pruefung (vgl. EmptyKeyHandshakeTests).
            var done = new Thread(() =>
            {
                using Socket peer = listener.AcceptSocket();
                using var stream = new SslStream(new NetworkStream(peer, false));
                try
                {
                    stream.AuthenticateAsServer(certificate);
                    stream.ReadTimeout = 30000;
                    stream.ReadExactly(new byte[4]);
                    stream.Write("pong"u8);
                    stream.ShutdownAsync().GetAwaiter().GetResult();
                    var rest = new byte[4];
                    while (stream.Read(rest) != 0) { }
                }
                catch (AuthenticationException) { }
                catch (IOException) { }
            }) { IsBackground = true };
            done.Start();
            var anchors = new SlowAnchorList(TlsTransport.LoadAnchors(authority.Pem), TimeSpan.FromMilliseconds(8000));
            // 4 s fuer DNS, TCP und den uebrigen Handshake auch auf langsamen Runnern; die Pruefung dauert doppelt so lang.
            CosmosAppNetworkConnector.TimeoutMs = 4000;
            try
            {
                var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota, (host, deadline) => CosmosAppNetworkConnector.CreateAppClient(host,
                    bytes => RandomNumberGenerator.Fill(bytes), () => anchors, DateTime.UtcNow, deadline)), true);
                // Eigenes Warten statt Handshake(): dessen 5 s reichen fuer eine 8-s-Pruefung nicht.
                Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, AppNetworkTestSession.FlagTls, out int handle));
                var waited = Stopwatch.StartNew();
                while (session.Status(handle) == AppNetworkError.Again && waited.ElapsedMilliseconds < 30000) Thread.Sleep(10);
                Assert.AreEqual(AppNetworkError.Success, session.Status(handle));
                Assert.AreEqual(1, anchors.Delays, "Die Pruefung lief einmal und laenger als die Frist.");
                Assert.AreEqual(AppNetworkError.Success, session.Send(handle, "ping"u8, out int written));
                Assert.AreEqual(4, written);
                CollectionAssert.AreEqual("pong"u8.ToArray(), ReadAll(session, handle, out int result));
                Assert.AreEqual(AppNetworkError.Success, result);
                Assert.IsTrue(done.Join(30000));
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            }
            finally { CosmosAppNetworkConnector.TimeoutMs = 10000; }
        }

        [TestMethod]
        public void TlsSendsHostAsSniAndChecksDnsName()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            foreach (var (name, expected) in new[] { ("localhost", AppNetworkError.Success), ("other.test", AppNetworkError.NotPermitted) })
            {
                using X509Certificate2 certificate = authority.Issue(name);
                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                string? sni = null;
                Task server = Task.Run(async () =>
                {
                    using Socket peer = listener.AcceptSocket();
                    using var stream = new SslStream(new NetworkStream(peer, false));
                    var options = new SslServerAuthenticationOptions
                    {
                        ServerCertificateSelectionCallback = (_, requested) => { sni = requested; return certificate; },
                    };
                    try { await stream.AuthenticateAsServerAsync(options); await stream.ShutdownAsync(); }
                    catch (AuthenticationException) { }
                    catch (IOException) { }
                });
                var session = TlsSession(authority.Pem);
                Assert.AreEqual(expected, Handshake(session, port, out int handle, "localhost"), name);
                Assert.IsTrue(server.Wait(5000));
                Assert.AreEqual("localhost", sni, "Der Hostname aus net_open ist zugleich SNI.");
                Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
            }
        }

        [TestMethod]
        public void TlsServerAlertIsProtocolError()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var authority = new TestAuthority("ZehOS Test-CA");
            Task server = Task.Run(() =>
            {
                using Socket peer = listener.AcceptSocket();
                peer.Receive(new byte[4096]);
                // Fataler Alert handshake_failure(40) statt ServerHello.
                peer.Send(new byte[] { 0x15, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28 });
                Thread.Sleep(200);
                peer.Shutdown(SocketShutdown.Both);
            });
            var session = TlsSession(authority.Pem);
            Assert.AreEqual(AppNetworkError.Protocol, Handshake(session, port, out int handle));
            Assert.IsTrue(server.Wait(5000));
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        }

        [TestMethod]
        public void AppClientReportsMissingClockRandomOrAnchorsAsNoSystem()
        {
            using var authority = new TestAuthority("ZehOS Test-CA");
            var anchors = TlsTransport.LoadAnchors(authority.Pem);
            Action<byte[]> random = bytes => RandomNumberGenerator.Fill(bytes);
            var cases = new Func<string, NetworkDeadline, Org.BouncyCastle.Tls.TlsClient>[]
            {
                (host, deadline) => CosmosAppNetworkConnector.CreateAppClient(host, random, () => anchors, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), deadline),
                (host, deadline) => CosmosAppNetworkConnector.CreateAppClient(host, _ => throw new InvalidOperationException("kein RDRAND"), () => anchors, DateTime.UtcNow, deadline),
                (host, deadline) => CosmosAppNetworkConnector.CreateAppClient(host, random, () => throw new InvalidOperationException("Bundle fehlt"), DateTime.UtcNow, deadline),
            };
            foreach (var factory in cases)
            {
                var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota, factory), true);
                Assert.AreEqual(AppNetworkError.NoSystem, session.Open("127.0.0.1", 443, AppNetworkTestSession.FlagTls, out int handle));
                Assert.AreEqual(0, handle);
            }
            var ready = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota, (host, deadline) =>
                CosmosAppNetworkConnector.CreateAppClient(host, random, () => anchors, DateTime.UtcNow, deadline)), true);
            Assert.AreEqual(AppNetworkError.Success, ready.Open("127.0.0.1", 9, AppNetworkTestSession.FlagTls, out _));
            ready.CloseAll();
        }

        [TestMethod]
        public void TlsWithoutFactoryReportsNoSystem()
        {
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            Assert.AreEqual(AppNetworkError.NoSystem, session.Open("127.0.0.1", 443, AppNetworkTestSession.FlagTls, out int handle));
            Assert.AreEqual(0, handle);
        }

        // #1156: Ein Block von 4096 Byte je Runde begrenzte jede Verbindung auf rund 200 KiB/s.
        [TestMethod]
        public void WorkerTakesAllWaitingDataInOneRoundUpToTheQuota()
        {
            const int Quota = 32 * 1024;
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            byte[] response = new byte[Quota + 5000];
            for (int i = 0; i < response.Length; i++) response[i] = (byte)(i * 7 + i / 256);
            using var sent = new ManualResetEventSlim();
            int rounds = 0;
            CosmosAppNetworkConnector.BeforeTransfer = () => { sent.Wait(10000); Interlocked.Increment(ref rounds); };
            IAppNetworkConnection connection = new CosmosAppNetworkConnector(new AppNetworkQuota(1, Quota)).Open("127.0.0.1", port, false);
            try
            {
                using Socket peer = listener.AcceptSocket();
                Assert.AreEqual(response.Length, peer.Send(response));
                peer.Shutdown(SocketShutdown.Send);
                // Erst freigeben, wenn alles beim Empfaenger liegt; sonst zaehlte der Test Runden des Absenders.
                Thread.Sleep(200);
                sent.Set();
                WaitFor(() => Volatile.Read(ref rounds) >= 3);
                var received = new byte[response.Length + 1];
                Assert.AreEqual(AppNetworkError.Success, connection.Receive(received, out int total));
                Assert.AreEqual(Quota, total, "Drei Runden fuellen den Puffer bis zur Grenze, nicht darueber.");
                WaitFor(() =>
                {
                    int result = connection.Receive(received.AsSpan(total), out int count);
                    total += count;
                    return result == AppNetworkError.Success && count == 0;
                });
                Assert.AreEqual(response.Length, total);
                CollectionAssert.AreEqual(response, received[..total]);
            }
            finally
            {
                sent.Set();
                CosmosAppNetworkConnector.BeforeTransfer = null;
                connection.Close();
            }
            WaitFor(() => CosmosAppNetworkConnector.OpenConnections == 0);
        }

        [TestMethod]
        public void WorkerConnectsTransfersFragmentedDataAndCloses()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task<byte[]> server = Task.Run(() =>
            {
                using Socket peer = listener.AcceptSocket();
                peer.ReceiveTimeout = 4000;
                var request = new byte[3];
                int count = 0;
                while (count < request.Length) count += peer.Receive(request, count, request.Length - count, SocketFlags.None);
                peer.Send(new byte[] { 4, 5 });
                peer.Send(new byte[] { 6 });
                peer.Shutdown(SocketShutdown.Send);
                return request;
            });
            var session = new AppNetworkTestSession(new CosmosAppNetworkConnector(AppNetworkTestSession.Quota), true);
            Assert.AreEqual(AppNetworkError.Success, session.Open("127.0.0.1", port, 0, out int handle));
            WaitFor(() => session.Status(handle) != AppNetworkError.Again);
            Assert.AreEqual(AppNetworkError.Success, session.Status(handle));
            Assert.AreEqual(AppNetworkError.Success, session.Send(handle, new byte[] { 1, 2, 3 }, out int written));
            Assert.AreEqual(3, written);
            var response = new byte[3];
            int total = 0;
            WaitFor(() =>
            {
                int result = session.Receive(handle, response.AsSpan(total), out int count);
                total += count;
                return result == AppNetworkError.Success && total == response.Length;
            });
            CollectionAssert.AreEqual(new byte[] { 4, 5, 6 }, response);
            WaitFor(() => session.Receive(handle, new byte[1], out int count) == AppNetworkError.Success && count == 0);
            Assert.IsTrue(server.Wait(5000));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, server.Result);
            Assert.AreEqual(AppNetworkError.Success, session.Close(handle));
        }
    }
}
