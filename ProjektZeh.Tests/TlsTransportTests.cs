using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;
using TlsFatalAlert = Org.BouncyCastle.Tls.TlsFatalAlert;
using AlertDescription = Org.BouncyCastle.Tls.AlertDescription;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class TlsTransportTests
{
    [TestMethod]
    public void Read_MissingResource_ThrowsWithResourceName()
    {
        var error = Assert.ThrowsException<InvalidOperationException>(() => TlsRoots.Read("fehlt"));

        StringAssert.Contains(error.Message, "fehlt", StringComparison.Ordinal);
    }

    [TestMethod]
    public void Load_ShippedRootBundle_IsCachedAndYieldsTrustAnchors()
    {
        byte[] bundle = TlsRoots.Load();

        Assert.AreSame(bundle, TlsRoots.Load(), "Das Bundle wird je Start nur einmal gelesen.");
        // cacert.pem enthaelt ueber hundert Wurzeln; deutlich weniger hiesse, dass das Einlesen abbricht. Ueber den Cache
        // statt LoadAnchors: das Bundle wird so hoechstens einmal geparst (jeder Lauf kostet einige Sekunden).
        var anchors = TlsTransport.CachedAnchors(bundle);
        Assert.IsTrue(anchors.Count > 100);
        Assert.AreSame(anchors, TlsTransport.CachedAnchors(bundle));
    }

    [TestMethod]
    public void StartDeadline_Https_ParsesRootsBeforeTheClockStarts()
    {
        // Eigene Kopie: so ist der Cache vor dem Aufruf sicher leer fuer genau dieses Array.
        byte[] bundle = (byte[])TlsRoots.Load().Clone();
        Assert.IsFalse(TlsTransport.HasCachedAnchors(bundle));
        // Die Zeitquelle haelt fest, ob die Wurzeln schon geparst waren, als die Frist ihren Startwert las (#227); das
        // haengt nicht von der Rechnergeschwindigkeit ab.
        int reads = 0;
        bool parsedBeforeStart = false;
        var deadline = TlsTransport.StartDeadline(new Uri("https://packages.example/catalog"), bundle, 10000, () =>
        {
            if (reads++ == 0) parsedBeforeStart = TlsTransport.HasCachedAnchors(bundle);
            return 0;
        });

        Assert.IsTrue(deadline.IsRunning);
        Assert.IsTrue(reads > 0, "Die Frist hat ihre Zeitquelle nicht gelesen.");
        Assert.IsTrue(parsedBeforeStart, "Die Frist begann vor dem Parsen der Wurzeln.");
        Assert.AreSame(TlsTransport.CachedAnchors(bundle), TlsTransport.CachedAnchors(bundle), "Nach StartDeadline trifft der Abruf den Cache.");
    }

    [TestMethod]
    public void StartDeadline_Http_DoesNotParseRoots()
    {
        byte[] invalid = [1, 2, 3];
        // HTTP braucht keine Wurzeln; ungueltige Bytes duerfen deshalb nicht geparst werden.
        Assert.IsTrue(TlsTransport.StartDeadline(new Uri("http://10.0.2.2/"), invalid, 10000).IsRunning);
    }

    [TestMethod]
    public async Task TlsChecksChainNameAndDates()
    {
        using RSA caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=ZehOS Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using X509Certificate2 ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(30));
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using X509Certificate2 unsigned = request.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), [1, 2, 3]);
        using X509Certificate2 withKey = unsigned.CopyWithPrivateKey(key);
        // SChannel unter Windows lehnt fluechtige Schluessel als Serverzertifikat ab ("platform does not support
        // ephemeral keys"); ueber PFX geladen ist der Schluessel gespeichert und der Test laeuft auf allen Plattformen.
        using X509Certificate2 serverCert = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
        byte[] roots = Encoding.ASCII.GetBytes(ca.ExportCertificatePem());
        Assert.ThrowsException<InvalidOperationException>(() => TlsTransport.Open(new MemoryStream(), "localhost", bytes => RandomNumberGenerator.Fill(bytes), roots, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.ThrowsException<CryptographicException>(() => TlsTransport.Open(new MemoryStream(), "localhost", _ => throw new CryptographicException("Keine Entropie"), roots, DateTime.UtcNow));
        await Check(serverCert, roots, "localhost", DateTime.UtcNow, true);
        await Check(serverCert, roots, "localhost", DateTime.UtcNow, true, SslProtocols.Tls12);
        await Check(serverCert, roots, "wrong.example", DateTime.UtcNow, false);
        await Check(serverCert, roots, "localhost", DateTime.UtcNow.AddDays(2), false);
        await Check(serverCert, roots, "localhost", DateTime.UtcNow.AddDays(-2), false);
        using RSA otherKey = RSA.Create(2048);
        var otherRequest = new CertificateRequest("CN=Other CA", otherKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        otherRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using X509Certificate2 other = otherRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(30));
        await Check(serverCert, Encoding.ASCII.GetBytes(other.ExportCertificatePem()), "localhost", DateTime.UtcNow, false);
    }

    [TestMethod]
    public async Task CertificateCheckDoesNotCountAgainstTheFetchDeadline()
    {
        // Block #761, Gegenprobe der Spec 2026-11-29 §4.3: Die Kettenpruefung dauert laenger als die Frist. Ohne
        // Gutschrift scheitert der Handshake wie im Gast mit "Netzwerk-Zeitlimit erreicht", mit ihr gelingt er.
        using X509Certificate2 serverCert = CreateServerCertificate(out byte[] roots);
        var anchors = new SlowAnchorList(TlsTransport.LoadAnchors(roots), TimeSpan.FromMilliseconds(8000));

        // Die Frist laesst dem uebrigen Handshake (JIT beim ersten Lauf, langsame Runner) 4 s; die Pruefung allein dauert doppelt so lang.
        var credited = NetworkDeadline.StartNew(4000);
        Exception? failure = await Handshake(serverCert, anchors, credited, credited);
        Assert.IsNull(failure, $"Verzoegerungen {anchors.Delays}, Gutschrift {credited.CreditedMilliseconds} ms: {failure}");
        Assert.IsTrue(credited.CreditedMilliseconds >= 7900, $"Gutschrift {credited.CreditedMilliseconds} ms");

        anchors.Rearm();
        var uncredited = NetworkDeadline.StartNew(4000);
        StringAssert.Contains((await Handshake(serverCert, anchors, uncredited, null))?.ToString(), "Netzwerk-Zeitlimit");
        Assert.AreEqual(2, anchors.Delays);
    }

    private static X509Certificate2 CreateServerCertificate(out byte[] roots)
    {
        using RSA caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=ZehOS Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using X509Certificate2 ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(30));
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using X509Certificate2 unsigned = request.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), [1, 2, 3]);
        using X509Certificate2 withKey = unsigned.CopyWithPrivateKey(key);
        roots = Encoding.ASCII.GetBytes(ca.ExportCertificatePem());
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }

    // Blockierender Handshake wie CosmosNetworkService.Exchange: jedes Lesen und Schreiben prueft die Frist.
    private static async Task<Exception?> Handshake(X509Certificate2 certificate, System.Collections.Generic.IList<Org.BouncyCastle.X509.X509Certificate> anchors,
        NetworkDeadline streamDeadline, NetworkDeadline? clientDeadline)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // Eigener Thread statt Threadpool: Unter paralleler Testlast startete ein Pool-Server zu spaet (EmptyKeyHandshakeTests).
        var server = new System.Threading.Thread(() =>
        {
            using TcpClient accepted = listener.AcceptTcpClient();
            using var ssl = new SslStream(accepted.GetStream());
            try
            {
                ssl.AuthenticateAsServer(new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls13 });
                ssl.Write([42]);
            }
            catch (Exception exception) when (exception is IOException or AuthenticationException) { }
        }) { IsBackground = true };
        server.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        // Nur Schutz gegen einen Haenger; die Frist prueft DeadlineStream.
        client.ReceiveTimeout = 30000;
        Exception? failure = null;
        try
        {
            var protocol = new Org.BouncyCastle.Tls.TlsClientProtocol(new DeadlineStream(client.GetStream(), streamDeadline));
            protocol.Connect(TlsTransport.CreateClient("localhost", bytes => RandomNumberGenerator.Fill(bytes), anchors, DateTime.UtcNow, false, clientDeadline));
            Assert.AreEqual(42, protocol.Stream.ReadByte());
        }
        catch (IOException exception) { failure = exception; }
        client.Close();
        listener.Stop();
        Assert.IsTrue(server.Join(TimeSpan.FromSeconds(30)), "Der Testserver endete nicht.");
        return failure;
    }

    private sealed class DeadlineStream(Stream inner, NetworkDeadline deadline) : Stream
    {
        private void CheckDeadline()
        {
            if (deadline.Expired) throw new IOException("Netzwerk-Zeitlimit erreicht.");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            CheckDeadline();
            int read = inner.Read(buffer, offset, count);
            CheckDeadline();
            return read;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckDeadline();
            inner.Write(buffer, offset, count);
        }

        public override void Flush() => CheckDeadline();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static async Task Check(X509Certificate2 certificate, byte[] roots, string host, DateTime now, bool expected, SslProtocols protocols = SslProtocols.Tls13)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(accepted.GetStream());
            try
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = protocols });
                await ssl.WriteAsync(new byte[] { 42 });
            }
            catch (Exception exception) when (exception is IOException or AuthenticationException) { }
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        client.ReceiveTimeout = 5000;
        client.SendTimeout = 5000;
        bool succeeded = false;
        Exception? failure = null;
        try
        {
            Stream tls = TlsTransport.Open(client.GetStream(), host, bytes => RandomNumberGenerator.Fill(bytes), roots, now);
            succeeded = tls.ReadByte() == 42;
        }
        catch (Exception exception) when (exception is IOException or AuthenticationException) { failure = exception; }
        listener.Stop();
        await server.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(expected, succeeded);
        if (!expected)
        {
            bool badCertificate = false;
            for (Exception? current = failure; current != null; current = current.InnerException)
                if (current is TlsFatalAlert alert && alert.AlertDescription == AlertDescription.bad_certificate) badCertificate = true;
            Assert.IsTrue(badCertificate, failure?.ToString());
        }
    }
}
