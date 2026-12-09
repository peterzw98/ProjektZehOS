using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Dateidialog im Texteditor (Bedienbarkeit F10). Ohne Hintergrunddienst laufen die Auftraege synchron.</summary>
[TestClass]
public sealed class TextEditorDialogTests : IDisposable
{
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private readonly string directory = Directory.CreateTempSubdirectory("zehos-editor-dialog-").FullName;

    public TextEditorDialogTests()
    {
        File.WriteAllText(Path.Combine(directory, "a.txt"), "erste");
        File.WriteAllText(Path.Combine(directory, "b.txt"), "zweite");
    }

    public void Dispose() => Directory.Delete(directory, true);

    private TextEditorApp Editor(string path = "")
    {
        var editor = new TextEditorApp(new FileService(directory), painter, path);
        editor.Start();
        return editor;
    }

    private static void Key(TextEditorApp editor, PhysicalKey key)
    {
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));
        editor.Handle(new(InputEventType.KeyUp, KeyCode: (byte)key));
    }

    private static void Type(TextEditorApp editor, string text)
    {
        foreach (char character in text) editor.Handle(new(InputEventType.Text, Character: character));
    }

    [TestMethod]
    public void Open_ViaDialog_LoadsChosenFile()
    {
        var editor = Editor(Path.Combine(directory, "a.txt"));
        Assert.AreEqual("erste", editor.Document.Text);
        Key(editor, PhysicalKey.F3);
        Assert.IsTrue(editor.Picker.IsOpen);
        Assert.AreEqual(directory, editor.Picker.Directory);
        Assert.AreEqual("a.txt", editor.Picker.SelectedName, "die aktuelle Datei ist vorausgewaehlt");
        Key(editor, PhysicalKey.Down);
        Key(editor, PhysicalKey.Enter);
        Assert.IsFalse(editor.Picker.IsOpen);
        Assert.AreEqual("zweite", editor.Document.Text);
        Assert.IsFalse(editor.IsDirty);
    }

    [TestMethod]
    public void CtrlO_OpensDialog_EnterReloadsCurrentFile()
    {
        string file = Path.Combine(directory, "a.txt");
        var editor = Editor(file);
        File.WriteAllText(file, "von aussen");
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        Key(editor, (PhysicalKey)24);
        editor.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
        Assert.IsTrue(editor.Picker.IsOpen);
        Key(editor, PhysicalKey.Enter);
        Assert.AreEqual("von aussen", editor.Document.Text);
    }

    [TestMethod]
    public void OpenDialog_WhileDirty_Refused()
    {
        var editor = Editor(Path.Combine(directory, "a.txt"));
        editor.Document.SetText("geaendert");
        Key(editor, PhysicalKey.F3);
        Assert.IsFalse(editor.Picker.IsOpen);
        StringAssert.StartsWith(editor.Status, "Ungespeichert");
    }

    [TestMethod]
    public void Dialog_Open_CapturesEscape()
    {
        var editor = Editor(Path.Combine(directory, "a.txt"));
        Assert.IsFalse(editor.CapturesEscape);
        Key(editor, PhysicalKey.F3);
        Assert.IsTrue(editor.CapturesEscape);
        Type(editor, "x");
        Assert.AreEqual("erste", editor.Document.Text, "solange der Dialog offen ist, bekommt das Dokument nichts");
        Key(editor, PhysicalKey.Escape);
        Assert.IsFalse(editor.Picker.IsOpen);
        Assert.IsFalse(editor.CapturesEscape);
        Assert.AreEqual("erste", editor.Document.Text);
    }

    [TestMethod]
    public void SaveNew_AsksForName_ThenSaves()
    {
        var editor = Editor();
        editor.Document.SetText("neu");
        Key(editor, PhysicalKey.F2);
        Assert.IsTrue(editor.Picker.IsOpen);
        Assert.AreEqual("neu.txt", editor.Picker.NameBox.Text);
        Assert.IsFalse(File.Exists(Path.Combine(directory, "neu.txt")), "erst nach der Wahl speichern");
        Type(editor, "c.txt");
        Key(editor, PhysicalKey.Enter);
        Assert.IsFalse(editor.Overwrite.IsOpen);
        Assert.AreEqual("neu", File.ReadAllText(Path.Combine(directory, "c.txt")));
        Assert.IsFalse(editor.IsDirty);
        // Danach speichert Strg+S/F2 direkt unter dem gewaehlten Pfad.
        editor.Document.SetText("neu 2");
        Key(editor, PhysicalKey.F2);
        Assert.IsFalse(editor.Picker.IsOpen);
        Assert.AreEqual("neu 2", File.ReadAllText(Path.Combine(directory, "c.txt")));
    }

    [TestMethod]
    public void SaveNew_ExistingTarget_AsksBeforeOverwrite()
    {
        var editor = Editor();
        editor.Document.SetText("ersetzt");
        Key(editor, PhysicalKey.F2);
        Type(editor, "b.txt");
        Key(editor, PhysicalKey.Enter);
        Assert.IsTrue(editor.Overwrite.IsOpen);
        Assert.IsTrue(editor.CapturesEscape);
        Assert.AreEqual("zweite", File.ReadAllText(Path.Combine(directory, "b.txt")));
        Key(editor, PhysicalKey.Escape);
        Assert.IsFalse(editor.Overwrite.IsOpen);
        Assert.AreEqual("zweite", File.ReadAllText(Path.Combine(directory, "b.txt")), "Abbrechen ersetzt nichts");
        Assert.IsTrue(editor.IsDirty);

        Key(editor, PhysicalKey.F2);
        Type(editor, "b.txt");
        Key(editor, PhysicalKey.Enter);
        Key(editor, PhysicalKey.Tab); // von "Abbrechen" zu "Ersetzen"
        Key(editor, PhysicalKey.Enter);
        Assert.AreEqual("ersetzt", File.ReadAllText(Path.Combine(directory, "b.txt")));
        Assert.IsFalse(editor.IsDirty);
    }

    [TestMethod]
    public void SaveWithChangedPath_SavesDirectly()
    {
        var editor = Editor(Path.Combine(directory, "a.txt"));
        editor.Document.SetText("direkt");
        Key(editor, PhysicalKey.F2);
        Assert.IsFalse(editor.Picker.IsOpen);
        Assert.AreEqual("direkt", File.ReadAllText(Path.Combine(directory, "a.txt")));
    }

    [TestMethod]
    public void DrawWithOpenDialog_DrawsCard()
    {
        var editor = Editor(Path.Combine(directory, "a.txt"));
        Key(editor, PhysicalKey.F3);
        var surface = new PixelSurface(800, 560, new int[800 * 560]);
        editor.Draw(surface, 0, 0, 796, 526, true);
        Assert.AreEqual(new UiRect(78, 43, 640, 440), editor.Picker.Card);
    }
}
