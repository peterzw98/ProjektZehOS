using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;

namespace ProjektZeh.Tests.Processes;

/// <summary>#966: Speicherwarnung vor dem Start eines nativen Pakets.</summary>
[TestClass]
public sealed class LinuxMemoryNoticeTests
{
    [TestMethod]
    public void Low_BelowRequirement_NamesBothValues()
    {
        string? notice = LinuxMemoryNotice.Low(421, 450);
        Assert.IsNotNull(notice);
        StringAssert.Contains(notice, "421");
        StringAssert.Contains(notice, "450");
    }

    [TestMethod]
    public void Low_ExactlyAtRequirement_NoNotice() => Assert.IsNull(LinuxMemoryNotice.Low(450, 450));

    [TestMethod]
    public void Low_OneBelowRequirement_Notice() => Assert.IsNotNull(LinuxMemoryNotice.Low(449, 450));

    [TestMethod]
    public void Low_AboveRequirement_NoNotice() => Assert.IsNull(LinuxMemoryNotice.Low(3900, 450));

    [TestMethod]
    public void Low_ManifestWithoutValue_NoNotice() => Assert.IsNull(LinuxMemoryNotice.Low(0, null));
}
