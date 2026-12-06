using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Cosmos.Network.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Nist;
using Org.BouncyCastle.Asn1.Oiw;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.X509;
using ProjektZeh.Network;

namespace ProjektZeh.Tests;

/// <summary>Etappe 12.2 PR A (Spec 2026-11-17-tls-12-2-audit.md §2.1): schwache Verfahren und Schluessel, kein CN-Rueckfall.</summary>
[TestClass]
public sealed class CertificateStrengthTests
{
    private static readonly SecureRandom Random = new();
    private static readonly DateTime Now = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
    private static readonly AsymmetricCipherKeyPair RootKey = Rsa(2048);
    private static readonly X509Certificate Root = Issue("CN=Test Root", RootKey, "CN=Test Root", RootKey.Private, "SHA256WITHRSA", ca: true);

    private static AsymmetricCipherKeyPair Rsa(int bits)
    {
        var generator = new RsaKeyPairGenerator();
        generator.Init(new RsaKeyGenerationParameters(BigInteger.ValueOf(65537), Random, bits, 25));
        return generator.GenerateKeyPair();
    }

    private static AsymmetricCipherKeyPair Ec(DerObjectIdentifier curve)
    {
        var generator = new ECKeyPairGenerator();
        generator.Init(new ECKeyGenerationParameters(curve, Random));
        return generator.GenerateKeyPair();
    }

    private static X509Certificate Issue(string subject, AsymmetricCipherKeyPair subjectKey, string issuer, AsymmetricKeyParameter issuerKey,
        string algorithm, bool ca, string? dnsName = null)
    {
        var generator = new X509V3CertificateGenerator();
        generator.SetSerialNumber(BigInteger.ProbablePrime(64, Random));
        generator.SetSubjectDN(new X509Name(subject));
        generator.SetIssuerDN(new X509Name(issuer));
        generator.SetNotBefore(Now.AddDays(-1));
        generator.SetNotAfter(Now.AddDays(30));
        generator.SetPublicKey(subjectKey.Public);
        generator.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(ca));
        if (dnsName != null)
            generator.AddExtension(X509Extensions.SubjectAlternativeName, false, new GeneralNames(new GeneralName(GeneralName.DnsName, dnsName)));
        return generator.Generate(new Asn1SignatureFactory(algorithm, issuerKey, Random));
    }

    private static string? Verify(X509Certificate leaf, params X509Certificate[] intermediates) =>
        CertificateVerifier.Verify([leaf, .. intermediates], "www.example.com", [Root], Now);

    private static X509Certificate Leaf(string algorithm = "SHA256WITHRSA", AsymmetricCipherKeyPair? key = null) =>
        Issue("CN=www.example.com", key ?? Rsa(2048), "CN=Test Root", RootKey.Private, algorithm, ca: false, "www.example.com");

    [TestMethod]
    public void StrongChainIsAccepted()
    {
        Assert.IsNull(Verify(Leaf()));
        Assert.IsNull(Verify(Leaf("SHA384WITHRSA")));
        Assert.IsNull(Verify(Leaf(key: Ec(SecObjectIdentifiers.SecP256r1))), "P-256-Blatt");
        Assert.IsNull(Verify(Leaf("SHA256WITHRSAANDMGF1")), "RSASSA-PSS mit SHA-256");
        Assert.IsNull(Verify(Leaf(key: Ec(SecObjectIdentifiers.SecP384r1))), "P-384-Blatt");
        Assert.IsNull(Verify(Leaf(key: Ec(SecObjectIdentifiers.SecP521r1))), "P-521-Blatt");
        var edGenerator = new Ed25519KeyPairGenerator();
        edGenerator.Init(new Ed25519KeyGenerationParameters(Random));
        Assert.IsNull(Verify(Leaf(key: edGenerator.GenerateKeyPair())), "Ed25519-Blatt");
    }

    [TestMethod]
    public void Sha1SelfSignedCopyOfTheRootAfterATrustedPathStillPasses()
    {
        // Server haengen oft die Wurzel (auch mit SHA-1-Selbstsignatur) an; sie wird nie erreicht, wenn die Wurzel vertraut ist.
        var appended = Issue("CN=Test Root", RootKey, "CN=Test Root", RootKey.Private, "SHA1WITHRSA", ca: true);
        Assert.IsNull(Verify(Leaf(), appended));
    }

    [TestMethod]
    public void PssNeedsSha2AndMatchingMgf1()
    {
        var sha256 = new AlgorithmIdentifier(NistObjectIdentifiers.IdSha256, DerNull.Instance);
        var sha1 = new AlgorithmIdentifier(OiwObjectIdentifiers.IdSha1, DerNull.Instance);
        Assert.IsTrue(CertificateVerifier.HasStrongSignature(WithAlgorithm(Pss(sha256, sha256))));
        Assert.IsFalse(CertificateVerifier.HasStrongSignature(WithAlgorithm(Pss(sha256, sha1))), "MGF1 mit SHA-1");
        Assert.IsFalse(CertificateVerifier.HasStrongSignature(WithAlgorithm(Pss(sha1, sha1))), "SHA-1");
        Assert.IsFalse(CertificateVerifier.HasStrongSignature(WithAlgorithm(new AlgorithmIdentifier(PkcsObjectIdentifiers.IdRsassaPss))), "ohne Parameter = SHA-1");
        Assert.IsFalse(CertificateVerifier.HasStrongSignature(WithAlgorithm(new AlgorithmIdentifier(PkcsObjectIdentifiers.IdRsassaPss, DerNull.Instance))), "NULL-Parameter");
        foreach (var malformed in new Asn1Encodable[] { new DerSequence(), new DerSequence(DerInteger.ValueOf(1)), new DerSequence(NistObjectIdentifiers.IdSha256, DerNull.Instance, DerNull.Instance) })
        {
            var algorithm = new AlgorithmIdentifier(PkcsObjectIdentifiers.IdRsassaPss, new DerSequence(
                new DerTaggedObject(true, 0, sha256), new DerTaggedObject(true, 1, new DerSequence(PkcsObjectIdentifiers.IdMgf1, malformed))));
            var certificate = WithAlgorithm(algorithm);
            Assert.IsFalse(CertificateVerifier.HasStrongSignature(certificate), "kaputter MGF1-Parameter: " + malformed);
            // Verify prueft zuerst den Namen; entscheidend ist, dass ein Grund zurueckkommt statt einer Ausnahme.
            Assert.IsNotNull(CertificateVerifier.Verify([certificate], "x", [Root], Now), "Verify meldet einen Grund statt zu werfen");
        }
    }

    private static AlgorithmIdentifier Pss(AlgorithmIdentifier hash, AlgorithmIdentifier maskHash) =>
        new(PkcsObjectIdentifiers.IdRsassaPss, new RsassaPssParameters(hash, new AlgorithmIdentifier(PkcsObjectIdentifiers.IdMgf1, maskHash),
            DerInteger.ValueOf(32), DerInteger.ValueOf(1)));

    // Nur die Algorithmusangabe zaehlt fuer HasStrongSignature; die Signatur selbst stammt von einem echten SHA-256-Signierer.
    private static X509Certificate WithAlgorithm(AlgorithmIdentifier algorithm)
    {
        var generator = new X509V3CertificateGenerator();
        generator.SetSerialNumber(BigInteger.One);
        generator.SetSubjectDN(new X509Name("CN=x"));
        generator.SetIssuerDN(new X509Name("CN=Test Root"));
        generator.SetNotBefore(Now.AddDays(-1));
        generator.SetNotAfter(Now.AddDays(1));
        generator.SetPublicKey(RootKey.Public);
        return generator.Generate(new ClaimedAlgorithm(algorithm, new Asn1SignatureFactory("SHA256WITHRSA", RootKey.Private, Random)));
    }

    private sealed class ClaimedAlgorithm(AlgorithmIdentifier algorithm, ISignatureFactory signer) : ISignatureFactory
    {
        public object AlgorithmDetails => algorithm;
        public IStreamCalculator<IBlockResult> CreateCalculator() => signer.CreateCalculator();
    }

    [TestMethod]
    [DataRow("SHA1WITHRSA")]
    [DataRow("MD5WITHRSA")]
    [DataRow("SHA1WITHRSAANDMGF1")]
    public void WeakSignatureOnTheLeafIsRejected(string algorithm)
    {
        string? error = Verify(Leaf(algorithm));
        Assert.IsNotNull(error, algorithm);
        StringAssert.Contains(error, "weak or unknown algorithm");
    }

    [TestMethod]
    public void WeakSignatureOnAnIntermediateIsRejected()
    {
        var intermediateKey = Rsa(2048);
        var intermediate = Issue("CN=Intermediate", intermediateKey, "CN=Test Root", RootKey.Private, "SHA1WITHRSA", ca: true);
        var leaf = Issue("CN=www.example.com", Rsa(2048), "CN=Intermediate", intermediateKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
        StringAssert.Contains(Verify(leaf, intermediate), "Intermediate");

        var good = Issue("CN=Intermediate", intermediateKey, "CN=Test Root", RootKey.Private, "SHA256WITHRSA", ca: true);
        Assert.IsNull(Verify(leaf, good), "Gegenprobe mit SHA-256");
    }

    [TestMethod]
    public void WeakKeysAreRejected()
    {
        StringAssert.Contains(Verify(Leaf(key: Rsa(1024))), "weak key");
        StringAssert.Contains(Verify(Leaf(key: Ec(SecObjectIdentifiers.SecP256k1))), "weak key", "secp256k1 ist keine erlaubte Kurve");

        var weakIntermediateKey = Rsa(1024);
        var intermediate = Issue("CN=Intermediate", weakIntermediateKey, "CN=Test Root", RootKey.Private, "SHA256WITHRSA", ca: true);
        var leaf = Issue("CN=www.example.com", Rsa(2048), "CN=Intermediate", weakIntermediateKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
        StringAssert.Contains(Verify(leaf, intermediate), "weak key");
    }

    [TestMethod]
    public void CommonNameAloneNoLongerNamesTheHost()
    {
        var leaf = Issue("CN=www.example.com", Rsa(2048), "CN=Test Root", RootKey.Private, "SHA256WITHRSA", ca: false);
        StringAssert.Contains(Verify(leaf), "doesn't name");
        Assert.IsFalse(CertificateVerifier.NamesHost(leaf, "www.example.com"));
    }

    [TestMethod]
    public void WeakRootsAreNotLoadedButTheShippedBundleKeepsAll()
    {
        var weakKey = Rsa(1024);
        var weakRoot = Issue("CN=Weak Root", weakKey, "CN=Weak Root", weakKey.Private, "SHA256WITHRSA", ca: true);
        string pem = ToPem(weakRoot) + ToPem(Root);
        var anchors = TlsTransport.LoadAnchors(Encoding.ASCII.GetBytes(pem));
        Assert.AreEqual(1, anchors.Count, "nur die starke Wurzel");

        // Gepruefter Stand 17.11.2026 (121 Wurzeln) und 2.12.2026 (118 Wurzeln, Bundle vom 5.11.2026) und 6.12.2026 (113 Wurzeln, Bundle vom 3.12.2026): keine faellt durch die Regeln heraus (Spec §5.2).
        // Zahl der Wurzeln aus den PEM-Kopfzeilen statt aus einem zweiten Parserlauf; die Anker kommen aus dem Cache.
        int shipped = System.Text.RegularExpressions.Regex.Count(Encoding.ASCII.GetString(TlsRoots.Load()), "-----BEGIN CERTIFICATE-----");
        Assert.AreEqual(shipped, TlsTransport.CachedAnchors(TlsRoots.Load()).Count,
            "Stolperdraht: eine neue Wurzel faellt heraus (Schluessel, kritische Erweiterung oder Zweck) - Bundle pruefen, Regel nicht still lockern.");
    }

    [TestMethod]
    public void WeakAnchorIsRejectedWhereItEndsTheChain()
    {
        // Block #761: Verify prueft den Anker selbst, auch fuer eine Liste, die nicht durch LoadAnchors lief.
        var weakKey = Rsa(1024);
        var weakRoot = Issue("CN=Weak Root", weakKey, "CN=Weak Root", weakKey.Private, "SHA256WITHRSA", ca: true);
        var leaf = Issue("CN=www.example.com", Rsa(2048), "CN=Weak Root", weakKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
        StringAssert.Contains(CertificateVerifier.Verify([leaf], "www.example.com", [weakRoot], Now), "weak key", "Anker als Aussteller");
        StringAssert.Contains(CertificateVerifier.Verify([leaf, weakRoot], "www.example.com", [weakRoot], Now), "weak key",
            "Anker vom Server mitgesendet");

        var curveKey = Ec(SecObjectIdentifiers.SecP256k1);
        var curveRoot = Issue("CN=Curve Root", curveKey, "CN=Curve Root", curveKey.Private, "SHA256WITHECDSA", ca: true);
        var curveLeaf = Issue("CN=www.example.com", Rsa(2048), "CN=Curve Root", curveKey.Private, "SHA256WITHECDSA", ca: false, "www.example.com");
        StringAssert.Contains(CertificateVerifier.Verify([curveLeaf], "www.example.com", [curveRoot], Now), "weak key", "secp256k1-Anker");

        // Das Zertifikat selbst liegt in trusted (Zweig Contains): auch dann nur mit starkem Schluessel.
        var selfKey = Rsa(1024);
        var self = Issue("CN=www.example.com", selfKey, "CN=www.example.com", selfKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
        StringAssert.Contains(CertificateVerifier.Verify([self], "www.example.com", [self], Now), "weak key", "vertrautes Blatt");
        var intermediateKey = Rsa(1024);
        var intermediate = Issue("CN=Intermediate", intermediateKey, "CN=Test Root", RootKey.Private, "SHA256WITHRSA", ca: true);
        var below = Issue("CN=www.example.com", Rsa(2048), "CN=Intermediate", intermediateKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
        StringAssert.Contains(CertificateVerifier.Verify([below, intermediate], "www.example.com", [intermediate, Root], Now), "weak key",
            "schwache Zwischenstelle in trusted");

        // Gegenprobe: starke Anker in beiden Zweigen.
        var strongKey = Rsa(2048);
        var strongSelf = Issue("CN=www.example.com", strongKey, "CN=www.example.com", strongKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
        Assert.IsNull(CertificateVerifier.Verify([strongSelf], "www.example.com", [strongSelf], Now));
        Assert.IsNull(Verify(Leaf()));
    }

    [TestMethod]
    public void KeySizeCheckForAnchorsMatchesTheFullCheck()
    {
        // Gleichheit nur fuer gueltige Schluessel; einen Modulus, den BouncyCastle ablehnt, faengt Verify ab (Kommentar an
        // HasStrongKeySize).
        var edGenerator = new Ed25519KeyPairGenerator();
        edGenerator.Init(new Ed25519KeyGenerationParameters(Random));
        var keys = new[]
        {
            Rsa(1024), Rsa(2047), Rsa(2048), Rsa(3072), Ec(SecObjectIdentifiers.SecP256r1), Ec(SecObjectIdentifiers.SecP384r1),
            Ec(SecObjectIdentifiers.SecP256k1), Ec(SecObjectIdentifiers.SecP224r1), edGenerator.GenerateKeyPair(),
        };
        foreach (var key in keys)
        {
            var certificate = Issue("CN=Root", key, "CN=Test Root", RootKey.Private, "SHA256WITHRSA", ca: true);
            Assert.AreEqual(CertificateVerifier.HasStrongKey(certificate), CertificateVerifier.HasStrongKeySize(certificate), key.Public.GetType().Name);
        }
    }

    [TestMethod]
    public void LoadingTheShippedBundleSkipsTheModulusCheck()
    {
        // Urspruenglicher Fehler (Spec 2026-11-29 §4): GetPublicKey fuer die 80 RSA-Wurzeln kostete am Host 23 s, im Gast
        // 24 s (KVM) bis 285 s (TCG). Eigene Kopie, damit der gemeinsame Cache nicht vorher greift.
        // Statt einer festen Zeitschranke ein Vergleich auf demselben Rechner: Das Laden aller 113 Wurzeln muss schneller
        // sein als das volle Lesen von acht RSA-Wurzelschluesseln (am Host rund 0,2 s gegen 2 s; mit der Modulus-Pruefung
        // beim Laden waeren es 80 Schluessel, also das Zehnfache).
        byte[] bundle = (byte[])TlsRoots.Load().Clone();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var anchors = TlsTransport.LoadAnchors(bundle);
        long load = clock.ElapsedTicks;
        var sample = new X509CertificateParser().ReadCertificates(bundle).Cast<X509Certificate>()
            .Where(root => root.SubjectPublicKeyInfo.Algorithm.Algorithm.Equals(PkcsObjectIdentifiers.RsaEncryption)).Take(8).ToList();
        Assert.AreEqual(8, sample.Count);
        clock.Restart();
        foreach (var root in sample) root.GetPublicKey();
        long full = clock.ElapsedTicks;
        Assert.IsTrue(load < full, $"Laden aller Wurzeln {load} Ticks, volles Lesen von 8 RSA-Schluesseln {full} Ticks.");
        int shipped = System.Text.RegularExpressions.Regex.Count(Encoding.ASCII.GetString(bundle), "-----BEGIN CERTIFICATE-----");
        Assert.AreEqual(shipped, anchors.Count, "keine Wurzel faellt heraus");
    }

    // Zertifikat mit beliebigem Schluesselinhalt, vom Test-Root signiert; BouncyCastle erzeugt so etwas nicht von selbst.
    private static X509Certificate WithRawKey(string subject, AlgorithmIdentifier keyAlgorithm, byte[] keyBits, bool ca, string? dnsName = null)
    {
        var signature = new AlgorithmIdentifier(PkcsObjectIdentifiers.Sha256WithRsaEncryption, DerNull.Instance);
        var tbs = new V3TbsCertificateGenerator();
        tbs.SetSerialNumber(new DerInteger(BigInteger.ProbablePrime(64, Random)));
        tbs.SetSignature(signature);
        tbs.SetIssuer(new X509Name("CN=Test Root"));
        tbs.SetSubject(new X509Name(subject));
        tbs.SetStartDate(new Time(Now.AddDays(-1)));
        tbs.SetEndDate(new Time(Now.AddDays(30)));
        tbs.SetSubjectPublicKeyInfo(new SubjectPublicKeyInfo(keyAlgorithm, keyBits));
        var extensions = new X509ExtensionsGenerator();
        extensions.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(ca));
        if (dnsName != null)
            extensions.AddExtension(X509Extensions.SubjectAlternativeName, false, new GeneralNames(new GeneralName(GeneralName.DnsName, dnsName)));
        tbs.SetExtensions(extensions.Generate());
        var tbsCertificate = tbs.GenerateTbsCertificate();
        var calculator = new Asn1SignatureFactory("SHA256WITHRSA", RootKey.Private, Random).CreateCalculator();
        using (var stream = calculator.Stream) tbsCertificate.EncodeTo(stream, Asn1Encodable.Der);
        return new X509Certificate(new X509CertificateStructure(tbsCertificate, signature, new DerBitString(calculator.GetResult().Collect())));
    }

    [TestMethod]
    public void EmptyOrMalformedKeyIsRejectedWithoutNullDereference()
    {
        // Block #766: Ein leerer RSA-Schluessel liess BouncyCastle beim Lesen null dereferenzieren; am Host faengt catch das,
        // im Cosmos-Kernel nicht (Kernel-Panic). Gezaehlt wird jede NullReferenceException in diesem Thread, auch gefangene.
        var rsa = new AlgorithmIdentifier(PkcsObjectIdentifiers.RsaEncryption, DerNull.Instance);
        var pss = new AlgorithmIdentifier(PkcsObjectIdentifiers.IdRsassaPss);
        var ec = new AlgorithmIdentifier(X9ObjectIdentifiers.IdECPublicKey, SecObjectIdentifiers.SecP256r1);
        var cases = new (string Name, AlgorithmIdentifier Algorithm, byte[] Bits)[]
        {
            ("RSA leer", rsa, []), ("RSA-PSS leer", pss, []), ("EC leer", ec, []),
            ("RSA ohne Folge", rsa, DerNull.Instance.GetEncoded()), ("RSA ein Wert", rsa, new DerSequence(DerInteger.ValueOf(5)).GetEncoded()),
            ("RSA keine Zahlen", rsa, new DerSequence(DerNull.Instance, DerNull.Instance).GetEncoded()), ("RSA kein DER", rsa, [0x30, 0x80, 1, 2]),
        };
        int thread = Environment.CurrentManagedThreadId;
        int nullDereferences = 0;
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> count = (_, args) =>
        {
            if (args.Exception is NullReferenceException && Environment.CurrentManagedThreadId == thread) nullDereferences++;
        };
        AppDomain.CurrentDomain.FirstChanceException += count;
        try
        {
            foreach (var (name, algorithm, bits) in cases)
            {
                var root = WithRawKey("CN=Broken", algorithm, bits, ca: true);
                Assert.IsFalse(CertificateVerifier.HasReadableKey(root), name);
                Assert.IsFalse(CertificateVerifier.HasStrongKey(root), name);
                Assert.IsFalse(CertificateVerifier.HasStrongKeySize(root), name);
                Assert.AreEqual(1, TlsTransport.LoadAnchors(Encoding.ASCII.GetBytes(ToPem(root) + ToPem(Root))).Count, name);

                // Als Aussteller des Blatts (IsSignedBy) und als selbst vertrautes Blatt (Zweig Contains).
                var leaf = Issue("CN=www.example.com", Rsa(2048), "CN=Broken", RootKey.Private, "SHA256WITHRSA", ca: false, "www.example.com");
                Assert.IsNotNull(CertificateVerifier.Verify([leaf, root], "www.example.com", [Root], Now), name);
                var self = WithRawKey("CN=www.example.com", algorithm, bits, ca: false, "www.example.com");
                Assert.IsNotNull(CertificateVerifier.Verify([self], "www.example.com", [self], Now), name);
            }
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= count; }
        Assert.AreEqual(0, nullDereferences, "Kein Weg darf einen unlesbaren Schluessel bis zur Null-Dereferenzierung lesen.");
        Assert.IsNull(Verify(Leaf()), "Gegenprobe: gueltige Kette");
    }

    [TestMethod]
    public void HandshakeListKeepsCommonSchemesAndDropsWeakOnes()
    {
        var offered = new List<SignatureAndHashAlgorithm>
        {
            SignatureAndHashAlgorithm.ed25519,
            SignatureAndHashAlgorithm.rsa_pss_rsae_sha256,
            SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa),
            SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.rsa),
            SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.dsa),
            SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha1, SignatureAlgorithm.rsa),
            SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha224, SignatureAlgorithm.ecdsa),
        };
        var kept = TlsTransport.StrongHandshakeSignatures(offered);
        CollectionAssert.AreEqual(offered.Take(4).ToList(), kept.ToList());
    }

    [TestMethod]
    public void HandshakeSignaturesWithoutSha1()
    {
        Assert.IsFalse(TlsTransport.IsStrongHandshakeSignature(SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha1, SignatureAlgorithm.rsa)));
        Assert.IsFalse(TlsTransport.IsStrongHandshakeSignature(SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha1, SignatureAlgorithm.ecdsa)));
        Assert.IsFalse(TlsTransport.IsStrongHandshakeSignature(SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha224, SignatureAlgorithm.rsa)));
        Assert.IsTrue(TlsTransport.IsStrongHandshakeSignature(SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa)));
        Assert.IsTrue(TlsTransport.IsStrongHandshakeSignature(SignatureAndHashAlgorithm.ed25519));
        Assert.IsTrue(TlsTransport.IsStrongHandshakeSignature(SignatureAndHashAlgorithm.rsa_pss_rsae_sha256));
    }

    private static string ToPem(X509Certificate certificate)
    {
        string base64 = Convert.ToBase64String(certificate.GetEncoded(), Base64FormattingOptions.InsertLineBreaks);
        return "-----BEGIN CERTIFICATE-----\n" + base64 + "\n-----END CERTIFICATE-----\n";
    }
}
