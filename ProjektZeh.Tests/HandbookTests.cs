using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Virtual;

namespace ProjektZeh.Tests;

/// <summary>Handbuch im System (F12): /sys/doc mit bedienung.md und apps.md.</summary>
[TestClass]
public sealed class HandbookTests
{
    private static readonly UserSession User = new("2", "bob", false, "/home/bob");

    private static FileService Service() => new(Path.GetTempPath(), session: User, virtualSource: path =>
        HandbookFiles.Read(path) is { } text
            ? ResultObjectFactory.CreateSuccess(Encoding.UTF8.GetBytes(text))
            : ResultObjectFactory.CreateFailure<byte[]>(ResultCode.NotFound, "Keine Systemdatei."));

    [TestMethod]
    public void VirtualDoc_Listed_UnderSysDoc()
    {
        CollectionAssert.AreEqual(HandbookFiles.Names, new System.Collections.Generic.List<string>(VirtualTree.List(HandbookFiles.Directory).Value!));
        CollectionAssert.Contains(new System.Collections.Generic.List<string>(VirtualTree.List("/sys").Value!), "doc");
    }

    [TestMethod]
    public void VirtualDoc_ReadableByNormalUser()
    {
        foreach (string name in HandbookFiles.Names)
        {
            var text = Service().ReadVirtual(HandbookFiles.Directory + "/" + name);
            Assert.IsTrue(text.IsOK(), name);
            Assert.IsTrue(text.Value!.Length > 100, name);
        }
    }

    [TestMethod]
    public void VirtualDoc_ContainsNoCharacterAbove255()
    {
        foreach (string name in HandbookFiles.Names)
            foreach (char c in HandbookFiles.Read(HandbookFiles.Directory + "/" + name)!) Assert.IsTrue(c <= 255, $"{name}: U+{(int)c:X4}");
    }

    [TestMethod]
    public void VirtualDoc_WithinTextLimit()
    {
        foreach (string name in HandbookFiles.Names)
            Assert.IsTrue(HandbookFiles.Read(HandbookFiles.Directory + "/" + name)!.Length <= FileService.MaximumTextLength, name);
    }

    [TestMethod]
    public void Read_UnknownPath_IsNull() => Assert.IsNull(HandbookFiles.Read("/sys/doc/nichts.md"));

    [TestMethod]
    public void HelpEntry_OpensEditorWithHandbook()
    {
        using var scenario = new DesktopScenario();
        scenario.Key(ProjektZeh.Input.PhysicalKey.LeftWin);
        scenario.Text("Hilfe");
        scenario.Key(ProjektZeh.Input.PhysicalKey.Enter);
        Assert.IsInstanceOfType<TextEditorApp>(scenario.Desktop.Windows.ActiveWindow?.Application);
    }

    [TestMethod]
    public void Save_IntoSysDoc_Fails()
    {
        Assert.IsFalse(Service().WriteText(HandbookFiles.Directory + "/bedienung.md", "x").IsOK());
    }
}
