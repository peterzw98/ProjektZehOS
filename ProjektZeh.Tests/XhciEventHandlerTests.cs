using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Runtime;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class XhciEventHandlerTests
{
    [TestMethod]
    public void EmptyInterruptLeavesHandlerBusy() =>
        Assert.IsTrue(XhciEventHandler.IsLeftBusy(0x1234_0698, 0x1234_0698));

    [TestMethod]
    [DataRow(0x1234_0698u, 0x1234_06A0u)] // Ereignis verarbeitet, Cosmos hat EHB geloescht
    [DataRow(0x1234_0698u, 0x1234_06A8u)] // danach schon der naechste Interrupt: dessen EHB stehen lassen
    [DataRow(0x1234_0690u, 0x1234_0690u)] // EHB war nie gesetzt
    public void LeavesNormalInterruptAlone(uint before, uint after) =>
        Assert.IsFalse(XhciEventHandler.IsLeftBusy(before, after));
}
