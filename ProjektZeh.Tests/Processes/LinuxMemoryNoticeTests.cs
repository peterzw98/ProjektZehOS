using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes;

namespace ProjektZeh.Tests.Processes;

/// <summary>#966: Speicherwarnung vor dem Start eines nativen Pakets.</summary>
[TestClass]
public sealed class LinuxMemoryNoticeTests
{
    [TestMethod]
    public void LowBelowRequirementNamesBothValues()
    {
        string? notice = LinuxMemoryNotice.Low(421, 450);
        Assert.IsNotNull(notice);
        StringAssert.Contains(notice, "421");
        StringAssert.Contains(notice, "450");
    }

    [TestMethod]
    public void LowExactlyAtRequirementNoNotice() => Assert.IsNull(LinuxMemoryNotice.Low(450, 450));

    [TestMethod]
    public void LowOneBelowRequirementNotice() => Assert.IsNotNull(LinuxMemoryNotice.Low(449, 450));

    [TestMethod]
    public void LowAboveRequirementNoNotice() => Assert.IsNull(LinuxMemoryNotice.Low(3900, 450));

    [TestMethod]
    public void LowManifestWithoutValueNoNotice() => Assert.IsNull(LinuxMemoryNotice.Low(0, null));
}
