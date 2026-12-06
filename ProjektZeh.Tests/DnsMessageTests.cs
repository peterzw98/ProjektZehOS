using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Network;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

/// <summary>
/// #948: Antworten echter Server (aufgezeichnet am 6.12.2026 über den Host-Resolver, Kennung 0x4a7b, Typ A). Vorher wartete
/// die Kernel-Auflösung auf NXDOMAIN wie auf eine ausbleibende Antwort 5 s und hielt damit alle folgenden Namen auf.
/// </summary>
[TestClass]
public sealed class DnsMessageTests
{
    private const ushort Id = 0x4a7b;

    // CNAME www.test.de -> proxy-live.test.de (Zeiger mitten in den Fragenamen), dann A 20.82.32.76.
    private const string WwwTestDe = "4a7b818000010002000000000377777704746573740264650000010001c00c000500010000009e000d0a70726f78792d6c697665c010c029000100010000016100041452204c";
    private const string WebCmpUsercentrics = "4a7b818000010001000000000377656203636d700c7573657263656e74726963730265750000010001c00c00010001000006d100042295fe0e";
    private const string TestDe = "4a7b8180000100010000000004746573740264650000010001c00c00010001000001f20004141f65a9";
    // NXDOMAIN mit SOA im Authority-Abschnitt; diesen Namen fragt test.de ab, er blockierte die übrigen.
    private const string Images1TestDe = "4a7b8183000100000001000007696d616765733104746573740264650000010001c014000600010000007a003f07616e7963617374056977656c74c0190c646f6d61696e6d6173746572086977656c742d6167036e65740078c400810000a8c000001c2000127500000000b4";

    [TestMethod]
    public void RecordedAnswersYieldTheAddressBehindCnameChains()
    {
        AssertAddress(WwwTestDe, "www.test.de", 0x1452204cu);
        AssertAddress(WebCmpUsercentrics, "web.cmp.usercentrics.eu", 0x2295fe0eu);
        AssertAddress(TestDe, "TEST.de", 0x141f65a9u);
    }

    [TestMethod]
    public void NxdomainIsAFinalAnswerNotSilence()
    {
        ResultObject<uint> result = DnsMessage.ParseResponse(Bytes(Images1TestDe), Id, "images1.test.de");
        Assert.AreEqual(ResultCode.NotFound, result.Status.Code);
    }

    [TestMethod]
    public void ServerErrorsAreFinalAnswers()
    {
        byte[] servFail = Bytes(TestDe);
        servFail[3] = 0x82;
        Assert.AreEqual(ResultCode.Failure, DnsMessage.ParseResponse(servFail, Id, "test.de").Status.Code);
    }

    [TestMethod]
    public void AnswerWithoutAddressRecordIsNotFound()
    {
        byte[] noData = Bytes(TestDe)[..25];
        noData[7] = 0; // ANCOUNT 0
        Assert.AreEqual(ResultCode.NotFound, DnsMessage.ParseResponse(noData, Id, "test.de").Status.Code);
    }

    [TestMethod]
    public void ForeignOrBrokenRepliesAreIgnored()
    {
        // Andere Kennung, anderer Name, keine Antwort (QR fehlt): nicht unsere, weiter warten.
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(Bytes(TestDe), 0x1234, "test.de").Status.Code);
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(Bytes(TestDe), Id, "www.test.de").Status.Code);
        byte[] query = Bytes(TestDe);
        query[2] = 0x01;
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(query, Id, "test.de").Status.Code);

        // Jede Abschneidung der aufgezeichneten Antworten ist unbrauchbar, nie eine Ausnahme oder falsche Adresse.
        foreach (string hex in new[] { WwwTestDe, WebCmpUsercentrics, TestDe })
        {
            byte[] full = Bytes(hex);
            for (int length = 0; length < full.Length; length++)
            {
                Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(full.AsSpan(0, length), Id, NameOf(hex)).Status.Code, hex + " bis " + length);
            }
        }
    }

    [TestMethod]
    public void CompressionPointerLoopsAndForwardPointersAreRejected()
    {
        // Antwortname zeigt auf sich selbst (Offset 25) bzw. nach vorn auf die Adressdaten.
        byte[] selfLoop = Bytes(TestDe);
        selfLoop[25] = 0xc0;
        selfLoop[26] = 25;
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(selfLoop, Id, "test.de").Status.Code);
        byte[] forward = Bytes(TestDe);
        forward[26] = 37;
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(forward, Id, "test.de").Status.Code);
    }

    [TestMethod]
    public void TruncatedAnswerFailsWithoutAddressButYieldsOne()
    {
        byte[] withAddress = Bytes(TestDe);
        withAddress[2] |= 0x02;
        AssertAddressOf(withAddress, "test.de", 0x141f65a9u);
        byte[] noData = Bytes(TestDe)[..25];
        noData[2] |= 0x02;
        noData[7] = 0;
        ResultObject<uint> result = DnsMessage.ParseResponse(noData, Id, "test.de");
        Assert.AreEqual(ResultCode.Failure, result.Status.Code);
        StringAssert.Contains(result.Status.Message, "DnsTruncated");
    }

    [TestMethod]
    public void CnameLoopOverSeveralRecordsEndsWithoutAddress()
    {
        // a.de -> b.de -> a.de (Namen unkomprimiert), kein A-Satz.
        byte[] a = { 1, (byte)'a', 2, (byte)'d', (byte)'e', 0 }, b = { 1, (byte)'b', 2, (byte)'d', (byte)'e', 0 };
        var message = new System.Collections.Generic.List<byte> { 0x4a, 0x7b, 0x81, 0x80, 0, 1, 0, 2, 0, 0, 0, 0 };
        message.AddRange(a);
        message.AddRange(new byte[] { 0, 1, 0, 1 });
        foreach (var (owner, target) in new[] { (a, b), (b, a) })
        {
            message.AddRange(owner);
            message.AddRange(new byte[] { 0, 5, 0, 1, 0, 0, 0, 60, 0, (byte)target.Length });
            message.AddRange(target);
        }

        Assert.AreEqual(ResultCode.NotFound, DnsMessage.ParseResponse(message.ToArray(), Id, "a.de").Status.Code);
    }

    [TestMethod]
    public void RdlengthBeyondPacketEndIsIgnored()
    {
        byte[] bad = Bytes(TestDe);
        bad[36] = 0x10; // RDLENGTH 4 -> 16, Paket endet früher
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(bad, Id, "test.de").Status.Code);
    }

    [TestMethod]
    public void NamesOver253CharactersAreIgnored()
    {
        // Frage aus 5 Labels zu 62 Zeichen (> 253), sonst wohlgeformte Antwort ohne Sätze.
        var message = new System.Collections.Generic.List<byte> { 0x4a, 0x7b, 0x81, 0x80, 0, 1, 0, 0, 0, 0, 0, 0 };
        for (int i = 0; i < 5; i++)
        {
            message.Add(62);
            message.AddRange(System.Linq.Enumerable.Repeat((byte)'a', 62));
        }

        message.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        string host = string.Join(".", System.Linq.Enumerable.Repeat(new string('a', 62), 5));
        Assert.AreEqual(ResultCode.InvalidArgument, DnsMessage.ParseResponse(message.ToArray(), Id, host).Status.Code);
    }

    [TestMethod]
    public void QueryIsExactlyHeaderAndOneQuestion()
    {
        byte[] query = DnsMessage.CreateQuery(Id, "web.cmp.usercentrics.eu");
        CollectionAssert.AreEqual(Bytes("4a7b010000010000000000000377656203636d700c7573657263656e74726963730265750000010001"), query);
    }

    private static void AssertAddress(string hex, string host, uint expected) => AssertAddressOf(Bytes(hex), host, expected);

    private static void AssertAddressOf(byte[] packet, string host, uint expected)
    {
        ResultObject<uint> result = DnsMessage.ParseResponse(packet, Id, host);
        Assert.IsTrue(result.IsOK(), result.Status.Message);
        Assert.AreEqual(expected, result.Value);
    }

    private static string NameOf(string hex) => hex == WwwTestDe ? "www.test.de" : hex == TestDe ? "test.de" : "web.cmp.usercentrics.eu";

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex);
}
