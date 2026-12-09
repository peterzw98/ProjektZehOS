using System;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Security;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class PasswordHasherTests
{
    [TestMethod]
    public void SaltedHashesMatchPlatformPbkdf2AndRejectWrongPassword()
    {
        var hasher = new PasswordHasher(bytes => RandomNumberGenerator.Fill(bytes));
        string first = hasher.Hash("test-password");
        string second = hasher.Hash("test-password");
        Assert.AreNotEqual(first, second);
        Assert.IsTrue(PasswordHasher.Verify("test-password", first));
        Assert.IsFalse(PasswordHasher.Verify("wrong-password", first));
        string[] parts = first.Split('$');
        byte[] expected = Rfc2898DeriveBytes.Pbkdf2("test-password", Convert.FromBase64String(parts[2]), PasswordHasher.Iterations, HashAlgorithmName.SHA256, 32);
        CollectionAssert.AreEqual(expected, Convert.FromBase64String(parts[3]));
        Assert.IsFalse(PasswordHasher.Verify("test-password", "bad"));
        Assert.ThrowsException<CryptographicException>(() => new PasswordHasher(_ => throw new CryptographicException()).Hash("test-password"));
    }
    [TestMethod]
    public void TemporaryPasswordBytesAreClearedOnSuccessAndDerivationFailure()
    {
        byte[] bytes = "password"u8.ToArray();
        byte[] result = PasswordHasher.DeriveAndClear(bytes, "salt"u8.ToArray(), 1);
        Assert.AreEqual("120FB6CFFCF8B32C43E7225256C4F837A86548C92CCC35480805987CB70BE17B", Convert.ToHexString(result));
        CollectionAssert.AreEqual(new byte[8], bytes);
        byte[] invalid = "password"u8.ToArray();
        Assert.ThrowsException<ArgumentException>(() => PasswordHasher.DeriveAndClear(invalid, "salt"u8.ToArray(), 0));
        CollectionAssert.AreEqual(new byte[8], invalid);
    }

    [TestMethod]
    public void UnknownAccountHashIsValidSoLoginAlwaysDerives()
    {
        // Ein ungueltiger Dummy-Hash liesse Verify sofort abbrechen und wuerde Kontonamen wieder ueber die Zeit verraten.
        Assert.IsTrue(PasswordHasher.IsValid(AccountService.UnknownAccountHash));
    }

    [TestMethod]
    public void TightLoopMatchesBouncyCastleAndPlatformForAllLengthEdges()
    {
        // #1033: eigene Schleife statt BouncyCastle; Grenzen 0/55/56/63/64/65 Byte und lange UTF-8-Schluessel (bis 512 Byte).
        int[] passwordLengths = [0, 1, 12, 55, 56, 63, 64, 65, 127, 128, 512];
        int[] saltLengths = [0, 4, 16, 51, 52, 55, 56, 59, 60, 64, 119, 120, 130];
        var random = new Random(1033);
        foreach (int passwordLength in passwordLengths)
        foreach (int saltLength in saltLengths)
        foreach (int iterations in new[] { 1, 2, 3, 100 })
        {
            byte[] password = new byte[passwordLength];
            byte[] salt = new byte[saltLength];
            random.NextBytes(password);
            random.NextBytes(salt);
            var generator = new Pkcs5S2ParametersGenerator(new Sha256Digest());
            generator.Init(password, salt, iterations);
            byte[] reference = ((KeyParameter)generator.GenerateDerivedMacParameters(256)).GetKey();
            byte[] platform = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
            byte[] actual = PasswordHasher.DeriveAndClear((byte[])password.Clone(), salt, iterations);
            CollectionAssert.AreEqual(reference, actual, $"P={passwordLength} S={saltLength} c={iterations}");
            CollectionAssert.AreEqual(platform, actual, $"P={passwordLength} S={saltLength} c={iterations}");
        }
    }

    [TestMethod]
    public void TightLoopMatchesPublishedVectorAndExistingHashes()
    {
        // Vektor aus RFC 7914 Abschnitt 11 (PBKDF2-HMAC-SHA256, P="passwd", S="salt", c=1, dkLen 64: erste 32 Byte).
        CollectionAssert.AreEqual(Convert.FromHexString("55AC046E56E3089FEC1691C22544B605F94185216DDE0465E68B9D57C20DACBC"),
            PasswordHasher.DeriveAndClear("passwd"u8.ToArray(), "salt"u8.ToArray(), 1));
        // Ein mit BouncyCastle erzeugter Eintrag (600000 Iterationen, Format unveraendert) muss weiter passen.
        Assert.IsTrue(PasswordHasher.Verify("korrekt-pferd-batterie", ReferenceHash("korrekt-pferd-batterie")));
        Assert.IsFalse(PasswordHasher.Verify("korrekt-pferd-batteriE", ReferenceHash("korrekt-pferd-batterie")));
    }

    private static string ReferenceHash(string password)
    {
        byte[] salt = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var generator = new Pkcs5S2ParametersGenerator(new Sha256Digest());
        generator.Init(System.Text.Encoding.UTF8.GetBytes(password), salt, PasswordHasher.Iterations);
        byte[] derived = ((KeyParameter)generator.GenerateDerivedMacParameters(256)).GetKey();
        return $"pbkdf2-sha256${PasswordHasher.Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }
}
