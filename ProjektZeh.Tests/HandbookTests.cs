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
    public void VirtualDoc_ContainsNoLocalPaths()
    {
        // Release-Pfadpruefung (check-release-paths.py): keine Home-Pfade eines Autors im eingebetteten Handbuch.
        foreach (string name in HandbookFiles.Names)
        {
            string text = HandbookFiles.Read(HandbookFiles.Directory + "/" + name)!;
            foreach (string muster in new[] { "/home/", "/Users/", "/root/", "C:\\Users\\" })
                Assert.IsFalse(text.Contains(muster, StringComparison.OrdinalIgnoreCase), $"{name}: enthaelt {muster}");
        }
    }

    [TestMethod]
    public void VirtualDoc_WithinTextLimit_InBytes()
    {
        // ReadVirtual prueft Bytes (UTF-8, Umlaute zaehlen doppelt), nicht Zeichen: sonst scheitert der Editor erst im Gast.
        foreach (string name in HandbookFiles.Names)
        {
            string text = HandbookFiles.Read(HandbookFiles.Directory + "/" + name)!;
            int bytes = Encoding.UTF8.GetByteCount(text);
            Assert.IsTrue(bytes <= FileService.MaximumTextLength, $"{name}: {bytes} Bytes > {FileService.MaximumTextLength}");
        }
    }

    [TestMethod]
    public void Replace_Table_KeepsUmlautsAndMapsRest()
    {
        Assert.AreEqual("äöüÄÖÜß", HandbookFiles.Replace("äöüÄÖÜß"));
        Assert.AreEqual("\"\"\"--...×->^v[]EUR?", HandbookFiles.Replace("„“”–—…×→↑↓□€☃"));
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
        var service = Service();
        // Eltern vorhanden: das Verzeichnis ist lesbar, abgelehnt wird allein das Schreiben.
        Assert.IsTrue(service.ListVirtual(HandbookFiles.Directory).IsOK());
        var write = service.WriteText(HandbookFiles.Directory + "/bedienung.md", "x");
        Assert.IsFalse(write.IsOK());
        Assert.AreNotEqual(ResultCode.NotFound, write.Code);
        Assert.IsTrue(service.ReadVirtual(HandbookFiles.Directory + "/bedienung.md").Value!.Length > 100);
    }

    [TestMethod]
    public void Write_IntoVirtualTree_NamesReadOnly_NotMount()
    {
        // FE Befund 2: im Gast kam sonst cause='ForeignMount' vom Pfadwaechter; auf dem Host landete nichts unter der Wurzel.
        var service = Service();
        foreach (string path in new[] { HandbookFiles.Directory + "/bedienung.md", "/sys/doc/neu.md", "/proc/neu" })
        {
            var write = service.WriteText(path, "x");
            Assert.IsFalse(write.IsOK(), path);
            StringAssert.StartsWith(write.Message, "cause='VirtualReadOnly'", path);
            Assert.IsFalse(service.WriteBytes(path, new byte[] { 1 }).IsOK(), path);
        }
    }

    [TestMethod]
    public void Editor_SaveInSysDoc_ShowsReadOnlyMessage_KeepsText()
    {
        var painter = new ProjektZeh.UI.UiPainter(new byte[4096], 8, 16);
        var editor = new TextEditorApp(Service(), painter, HandbookFiles.Directory + "/bedienung.md");
        editor.Start();
        Assert.IsTrue(editor.Document.Text.Length > 100);
        StringAssert.Contains(editor.Status, "Nur lesbar");
        Assert.IsFalse(editor.Status.Contains("Strg+S", StringComparison.Ordinal), editor.Status);
        editor.Document.SetText("geaendert");
        editor.Handle(new(ProjektZeh.Input.InputEventType.KeyDown, KeyCode: (byte)ProjektZeh.Input.PhysicalKey.F2));
        Assert.AreEqual(TextEditorApp.ReadOnlyMessage, editor.Status);
        Assert.AreEqual("geaendert", editor.Document.Text);
        Assert.IsTrue(editor.IsDirty);
        // Schliessen fragt nach; die Rueckfrage selbst prueft TextEditorJobTests.
        Assert.IsFalse(editor.RequestClose());
    }
}
