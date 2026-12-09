using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Packages;
using ProjektZeh.Shared;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class PackageSourceTests
{
    private string work = "";

    [TestInitialize]
    public void Create() => work = Directory.CreateTempSubdirectory("zehos-source-").FullName;

    [TestCleanup]
    public void Delete() => Directory.Delete(work, true);

    [TestMethod]
    public void DirectorySourceCopiesFromOffset()
    {
        File.WriteAllBytes(Path.Combine(work, "blob"), [10, 11, 12, 13, 14]);
        var source = new DirectoryPackageSource(work);
        using var tail = new MemoryStream();
        Assert.IsTrue(source.Copy("blob", 5, tail, CancellationToken.None, 2).IsOK());
        CollectionAssert.AreEqual(new byte[] { 12, 13, 14 }, tail.ToArray());
        using var whole = new MemoryStream();
        Assert.IsTrue(source.Copy("blob", 5, whole, CancellationToken.None).IsOK());
        CollectionAssert.AreEqual(new byte[] { 10, 11, 12, 13, 14 }, whole.ToArray());
        foreach (long offset in new long[] { -1, 5, 6 })
        {
            using var none = new MemoryStream();
            var refused = source.Copy("blob", 5, none, CancellationToken.None, offset);
            Assert.AreEqual(ResultCode.InvalidArgument, refused.Code, offset.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("blob: Ungueltiger Versatz.", refused.Message);
            Assert.AreEqual(0, none.Length);
        }
        using var wrongSize = new MemoryStream();
        Assert.IsFalse(source.Copy("blob", 6, wrongSize, CancellationToken.None, 2).IsOK(), "Die Laenge der Datei muss weiter zum Manifest passen.");
    }
}
