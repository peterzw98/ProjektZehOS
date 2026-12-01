using System;
using System.Net;
using System.Net.Sockets;
using RandomNumberGenerator = System.Security.Cryptography.RandomNumberGenerator;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using ProjektZeh.Network;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;

namespace ProjektZeh.Tests;

/// <summary>
/// Block #766: Ein Server sendet als eigenes Zertifikat eines mit leerem RSA-Schluessel. Der Handshake muss in der eigenen
/// Pruefung enden, ohne dass BouncyCastle (vorher oder in ihr) den Schluessel liest und null dereferenziert.
/// </summary>
[TestClass]
public sealed class EmptyKeyHandshakeTests
{
    private static readonly SecureRandom Random = new();

    [TestMethod]
    public void ServerCertificateWithEmptyRsaKeyIsRejectedBeforeItsKeyIsRead()
    {
        var generator = new RsaKeyPairGenerator();
        generator.Init(new RsaKeyGenerationParameters(BigInteger.ValueOf(65537), Random, 2048, 25));
        AsymmetricCipherKeyPair key = generator.GenerateKeyPair();
        BcCertificate empty = Issue("CN=127.0.0.1", key.Private, []);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // Eigener Thread statt Task.Run: Unter paralleler Testlast war der Threadpool belegt, der Server begann erst nach
        // der Lesefrist des Clients (CI Windows: IOException 10060 nach 7 s; nachgestellt mit blockiertem Pool).
        var server = new Thread(() =>
        {
            using Socket peer = listener.AcceptSocket();
            using var stream = new NetworkStream(peer, true);
            var crypto = new BcTlsCrypto(Random);
            try { new TlsServerProtocol(stream).Accept(new Server(crypto, empty, key.Private)); }
            catch (Exception exception) when (exception is System.IO.IOException or SocketException) { }
        }) { IsBackground = true };
        server.Start();

        int thread = Environment.CurrentManagedThreadId;
        int nullDereferences = 0;
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> count = (_, args) =>
        {
            if (args.Exception is NullReferenceException && Environment.CurrentManagedThreadId == thread) nullDereferences++;
        };
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        // Nur Schutz gegen einen Haenger; der Server laeuft auf eigenem Thread und antwortet sofort.
        client.ReceiveTimeout = 30000;
        Exception? failure = null;
        AppDomain.CurrentDomain.FirstChanceException += count;
        try
        {
            var protocol = new TlsClientProtocol(client.GetStream());
            protocol.Connect(TlsTransport.CreateClient("127.0.0.1", bytes => RandomNumberGenerator.Fill(bytes), [], DateTime.UtcNow, false));
        }
        catch (Exception exception) { failure = exception; }
        finally { AppDomain.CurrentDomain.FirstChanceException -= count; }
        client.Close();
        Assert.IsTrue(server.Join(TimeSpan.FromSeconds(30)), "Der Testserver endete nicht.");

        Assert.IsInstanceOfType<TlsCertificateRejectedException>(failure, failure?.ToString());
        Assert.AreEqual(AlertDescription.unsupported_certificate, ((TlsFatalAlert)failure!).AlertDescription);
        Assert.AreEqual(0, nullDereferences, "Der leere Schluessel wurde gelesen.");
    }

    private static BcCertificate Issue(string subject, AsymmetricKeyParameter signer, byte[] keyBits)
    {
        var signature = new AlgorithmIdentifier(PkcsObjectIdentifiers.Sha256WithRsaEncryption, DerNull.Instance);
        var tbs = new V3TbsCertificateGenerator();
        tbs.SetSerialNumber(DerInteger.ValueOf(766));
        tbs.SetSignature(signature);
        tbs.SetIssuer(new X509Name("CN=ZehOS 766 Test"));
        tbs.SetSubject(new X509Name(subject));
        tbs.SetStartDate(new Time(DateTime.UtcNow.AddDays(-1)));
        tbs.SetEndDate(new Time(DateTime.UtcNow.AddDays(1)));
        tbs.SetSubjectPublicKeyInfo(new SubjectPublicKeyInfo(new AlgorithmIdentifier(PkcsObjectIdentifiers.RsaEncryption, DerNull.Instance), keyBits));
        var extensions = new X509ExtensionsGenerator();
        extensions.AddExtension(X509Extensions.SubjectAlternativeName, false,
            new GeneralNames(new GeneralName(GeneralName.IPAddress, "127.0.0.1")));
        tbs.SetExtensions(extensions.Generate());
        var tbsCertificate = tbs.GenerateTbsCertificate();
        var calculator = new Asn1SignatureFactory("SHA256WITHRSA", signer, Random).CreateCalculator();
        using (var stream = calculator.Stream) tbsCertificate.EncodeTo(stream, Asn1Encodable.Der);
        return new BcCertificate(new X509CertificateStructure(tbsCertificate, signature, new DerBitString(calculator.GetResult().Collect())));
    }

    // TLS 1.2 mit ECDHE_RSA: Der Server signiert mit einem echten Schluessel, sendet aber das Zertifikat ohne Schluessel.
    private sealed class Server(BcTlsCrypto crypto, BcCertificate certificate, AsymmetricKeyParameter privateKey) : DefaultTlsServer(crypto)
    {
        protected override ProtocolVersion[] GetSupportedVersions() => [ProtocolVersion.TLSv12];
        protected override int[] GetSupportedCipherSuites() => [CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256];

        protected override TlsCredentialedSigner GetRsaSignerCredentials() => new BcDefaultTlsCredentialedSigner(
            new TlsCryptoParameters(m_context), crypto, privateKey,
            new Certificate([crypto.CreateCertificate(certificate.GetEncoded())]),
            SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.rsa));
    }
}
