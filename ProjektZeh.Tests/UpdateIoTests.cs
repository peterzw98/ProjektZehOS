using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Storage;
using ProjektZeh.Update;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class UpdateIoTests
{
    [TestMethod]
    public void BinaryReplace_PreservesPreviousKernelAndRotatesBackup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "boot"));
        try
        {
            var files = new FileService(root);
            string path = Path.Combine(root, "boot/ProjektZeh.elf");
            File.WriteAllBytes(path, [1]);
            File.WriteAllBytes(path + ".bak", [0]);
            var target = new FileUpdateTarget(root);
            Assert.IsTrue(target.ReplaceKernel([2], true).IsOK());
            Assert.IsTrue(target.WriteVersion("0.2.0").IsOK());
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(path + ".bak"));
            CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(path));
            Assert.AreEqual("0.2.0\n", File.ReadAllText(Path.Combine(root, "boot/zehos-version.txt")));
            Assert.AreEqual(3, Directory.GetFiles(Path.Combine(root, "boot")).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void BinaryReplace_RenameFailureRestoresKernelAndExistingBackup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "kernel");
            File.WriteAllBytes(path, [1]);
            File.WriteAllBytes(path + ".bak", [0]);
            var files = new FileService(root, (source, destination, overwrite) =>
            {
                if (source.EndsWith(".tmp", StringComparison.Ordinal)) throw new IOException("Testfehler");
                File.Move(source, destination, overwrite);
            });
            Assert.IsFalse(files.WriteBytes(path, [2], true).IsOK());
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(new byte[] { 0 }, File.ReadAllBytes(path + ".bak"));
            Assert.AreEqual(2, Directory.GetFiles(root).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void HttpResponse_RejectsTruncationAndUnboundedOrEncodedBodies()
    {
        using var valid = Response("HTTP/1.0 200 OK\r\nContent-Length: 3\r\n\r\nabc");
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("abc"), HttpUpdateResponse.Read(valid, 3));
        foreach (string text in new[]
        {
            "HTTP/1.0 404 Missing\r\nContent-Length: 0\r\n\r\n",
            "HTTP/1.0 200 OK\r\n\r\n",
            "HTTP/1.0 200 OK\r\nContent-Length: 4\r\n\r\nabc",
            "HTTP/1.0 200 OK\r\nContent-Length: 5\r\n\r\nabcde",
            "HTTP/1.0 200 OK\r\nContent-Length: 1\r\nContent-Length: 1\r\n\r\na",
            "HTTP/1.0 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n",
            "HTTP/1.0 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: 1\r\n\r\na",
            "HTTP/1.0 200 OK\r\nX: " + new string('a', 8192) + "\r\nContent-Length: 0\r\n\r\n",
            "HTTP/1.0 200 OK\r\nX: \0\r\nContent-Length: 0\r\n\r\n"
        })
        {
            using var stream = Response(text);
            try
            {
                HttpUpdateResponse.Read(stream, 4);
                Assert.Fail("Ungueltige HTTP-Antwort wurde akzeptiert.");
            }
            catch (IOException) { }
        }
        // 404 eigens (PKG-B: fehlender catalog2 ist "keine nativen Pakete"), andere Ablehnungen nicht.
        using var missing = Response("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n");
        Assert.ThrowsException<FileNotFoundException>(() => HttpUpdateResponse.Read(missing, 4));
        using var denied = Response("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n");
        Assert.AreEqual(typeof(IOException), Assert.ThrowsException<IOException>(() => HttpUpdateResponse.Read(denied, 4)).GetType());
    }

    [TestMethod]
    public void HttpRangeResponse_AcceptsOnlyTheRequestedTail()
    {
        static MemoryStream Response(string head, string body) => new(Encoding.ASCII.GetBytes(head + "\r\n\r\n" + body));

        var valid = Response("HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/5\r\nContent-Length: 3", "cde");
        HttpUpdateResponse.ReadRangeHeader(valid, 2, 5);
        Assert.AreEqual('c', valid.ReadByte(), "Der Body bleibt im Strom.");

        var full = Response("HTTP/1.1 200 OK\r\nContent-Length: 5", "abcde");
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(full, 2, 5)).Message, "keine Teilabrufe");

        foreach (string head in new[]
        {
            "HTTP/1.1 206 Partial Content\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 1-4/5\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-3/5\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/6\r\nContent-Length: 3",
            "HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/*\r\nContent-Length: 3",
        })
            StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(Response(head, "cde"), 2, 5)).Message,
                "Content-Range passt nicht", head);

        var wrongLength = Response("HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/5\r\nContent-Length: 2", "cd");
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(wrongLength, 2, 5)).Message, "Laenge des Teilabrufs");

        var missing = Response("HTTP/1.1 404 Not Found\r\nContent-Length: 0", "");
        Assert.ThrowsException<FileNotFoundException>(() => HttpUpdateResponse.ReadRangeHeader(missing, 2, 5));
        var rangeError = Response("HTTP/1.1 416 Range Not Satisfiable\r\nContent-Length: 0", "");
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => HttpUpdateResponse.ReadRangeHeader(rangeError, 2, 5)).Message, "HTTP-Download abgelehnt");

        Assert.ThrowsException<ArgumentOutOfRangeException>(() => HttpUpdateResponse.ReadRangeHeader(new MemoryStream(), 0, 5));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => HttpUpdateResponse.ReadRangeHeader(new MemoryStream(), 5, 5));

        // Ohne Range bleibt alles beim Alten: 206 ist dann ein Fehler.
        var unexpected = Response("HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 2-4/5\r\nContent-Length: 3", "cde");
        Assert.ThrowsException<IOException>(() => HttpUpdateResponse.Read(unexpected, 5));
    }

    [TestMethod]
    public void Endpoint_RejectsRequestsAndInvalidPorts()
    {
        Assert.IsTrue(UpdateEndpoint.TryParse("mirror.example:8080", out var endpoint));
        Assert.AreEqual("mirror.example:8080", endpoint!.ToString());
        foreach (string invalid in new[] { "http://mirror", "mirror/path", "mirror:0", "mirror:65536", "mirror\r\nHost:x", "-mirror", "mirror:", "a..b" })
            Assert.IsFalse(UpdateEndpoint.TryParse(invalid, out _));
    }

    private static MemoryStream Response(string text) => new(Encoding.ASCII.GetBytes(text));
}
