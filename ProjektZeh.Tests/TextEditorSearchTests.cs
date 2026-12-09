using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Suchzeile des Texteditors (Bedienbarkeit F9).</summary>
[TestClass]
public sealed class TextEditorSearchTests
{
    private readonly UiPainter painter = new(new byte[4096], 8, 16);

    private TextEditorApp Editor(string text)
    {
        var editor = new TextEditorApp(new FileService(Path.GetTempPath()), painter, "", new BackgroundTaskService());
        editor.Document.SetText(text);
        return editor;
    }

    private static void Press(TextEditorApp editor, byte key) { editor.Handle(new(InputEventType.KeyDown, KeyCode: key)); editor.Handle(new(InputEventType.KeyUp, KeyCode: key)); }
    private static void Chord(TextEditorApp editor, byte modifier, byte key)
    {
        editor.Handle(new(InputEventType.KeyDown, KeyCode: modifier));
        Press(editor, key);
        editor.Handle(new(InputEventType.KeyUp, KeyCode: modifier));
    }
    private static void Type(TextEditorApp editor, string text) { foreach (char c in text) editor.Handle(new(InputEventType.Text, Character: c)); }
    private static TextEditorApp Search(TextEditorApp editor, string needle)
    {
        Chord(editor, (byte)PhysicalKey.Control, 33);
        Type(editor, needle);
        return editor;
    }
    private static void Enter(TextEditorApp editor) => Press(editor, (byte)PhysicalKey.Enter);
    private static string Marked(TextEditorApp editor) => editor.Document.SelectedText;

    [TestMethod]
    public void CtrlF_OpensSearchRow()
    {
        var editor = Editor("abc");
        Assert.IsFalse(editor.SearchOpen);
        Assert.IsFalse(editor.CapturesEscape);
        Chord(editor, (byte)PhysicalKey.Control, 33);
        Assert.IsTrue(editor.SearchOpen);
        Assert.IsTrue(editor.CapturesEscape);
        Type(editor, "b");
        Assert.AreEqual("b", editor.SearchBox.Text);
        Assert.AreEqual("abc", editor.Document.Text);
    }

    [TestMethod]
    public void Enter_SelectsFirstMatchAfterCursor()
    {
        var editor = Editor("xa1 a2 a3");
        editor.Document.Select(3, 0);
        Enter(Search(editor, "a"));
        Assert.AreEqual("a", Marked(editor));
        Assert.AreEqual(4, editor.Document.SelectionStart);
        Assert.AreEqual("Treffer 2 von 3", editor.SearchStatus);
    }

    [TestMethod]
    public void Enter_Again_NextMatch_ThenWraps()
    {
        var editor = Editor("a1 a2");
        Search(editor, "a");
        Enter(editor);
        Assert.AreEqual(0, editor.Document.SelectionStart);
        Enter(editor);
        Assert.AreEqual(3, editor.Document.SelectionStart);
        Enter(editor);
        Assert.AreEqual(0, editor.Document.SelectionStart);
        Assert.AreEqual("Treffer 1 von 2", editor.SearchStatus);
    }

    [TestMethod]
    public void ShiftEnter_SearchesBackwards()
    {
        var editor = Editor("a1 a2 a3");
        Search(editor, "a");
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.LeftShift));
        Enter(editor);
        Assert.AreEqual(6, editor.Document.SelectionStart, "von vorn: Umbruch zum letzten Treffer");
        Enter(editor);
        Assert.AreEqual(3, editor.Document.SelectionStart);
        editor.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.LeftShift));
    }

    [TestMethod]
    public void Search_IgnoresCase()
    {
        var editor = Editor("Hallo WELT");
        Enter(Search(editor, "welt"));
        Assert.AreEqual("WELT", Marked(editor));
    }

    [TestMethod]
    public void Search_NotFound_ShowsMessage_KeepsCursor()
    {
        var editor = Editor("abc");
        editor.Document.Select(1, 0);
        Enter(Search(editor, "z"));
        Assert.AreEqual("Nicht gefunden", editor.SearchStatus);
        Assert.AreEqual(1, editor.Document.Cursor);
        Assert.IsFalse(editor.Document.HasSelection);
    }

    [TestMethod]
    public void HandleEscape_ClosesSearch_NotDesktop()
    {
        var editor = Editor("abc");
        Search(editor, "a");
        Assert.IsTrue(editor.CapturesEscape);
        Press(editor, (byte)PhysicalKey.Escape);
        Assert.IsFalse(editor.SearchOpen);
        Assert.IsFalse(editor.CapturesEscape);
        Assert.IsTrue(editor.Document.Focused);
        Type(editor, "x");
        Assert.AreEqual("xabc", editor.Document.Text);
    }

    [TestMethod]
    public void Search_EmptyText_DoesNothing()
    {
        var editor = Editor("");
        Enter(Search(editor, "a"));
        Assert.AreEqual("", editor.SearchStatus);
        Assert.IsFalse(editor.Document.HasSelection);
        Assert.AreEqual(0, editor.Document.Cursor);
    }
}
