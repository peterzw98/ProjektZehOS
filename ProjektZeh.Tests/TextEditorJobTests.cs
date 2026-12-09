using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Tests;

/// <summary>Texteditor mit Dateiauftraegen (#926): Der Pfadwaechter haelt den Worker an, solange <see cref="release"/> nicht gesetzt ist.</summary>
[TestClass]
[DoNotParallelize]
public sealed class TextEditorJobTests : IDisposable
{
    private readonly UiPainter painter = new(new byte[4096], 8, 16);
    private readonly BackgroundTaskService tasks = new();
    private readonly ManualResetEventSlim entered = new();
    private readonly ManualResetEventSlim release = new(true);
    private readonly WindowManager manager = new(1024, 712);
    private readonly string directory = Directory.CreateTempSubdirectory("zehos-editor-").FullName;
    private readonly string file;
    private bool failWrites;
    private int writes;

    public TextEditorJobTests()
    {
        file = Path.Combine(directory, "text.txt");
        File.WriteAllText(file, "alt");
    }

    public void Dispose()
    {
        release.Set();
        tasks.StopAll(5000);
        entered.Dispose();
        release.Dispose();
        Directory.Delete(directory, true);
    }

    [TestMethod]
    public void OpeningBlocksEditingAndSavingUntilTheTextArrives()
    {
        Hold();
        var editor = Open(file);
        Entered();
        Type(editor, "x");
        Key(editor, PhysicalKey.F2);
        Key(editor, PhysicalKey.F3);
        Click(editor, 620, 80); // "Neu"
        manager.Update(0);
        Assert.IsFalse(editor.IsDirty);
        Assert.IsFalse(editor.NeedsAnimation);

        Release(editor);
        Assert.IsTrue(editor.NeedsAnimation, "das Ergebnis muss ohne Eingabe sichtbar werden");
        editor.Draw(new PixelSurface(800, 560, new int[800 * 560]), 0, 0, 796, 526, true);
        Assert.IsFalse(editor.NeedsAnimation);
        Assert.IsFalse(editor.IsDirty);
        Assert.AreEqual("alt", File.ReadAllText(file));
        Type(editor, "neu ");
        Save(editor);
        Assert.AreEqual("neu alt", File.ReadAllText(file));
    }

    [TestMethod]
    public void TypingWhileSavingStaysUnsaved()
    {
        var editor = OpenLoaded();
        Type(editor, "a");
        Hold();
        Key(editor, PhysicalKey.F2);
        Entered();
        Type(editor, "b");
        Key(editor, PhysicalKey.F2); // laeuft schon: kein zweiter Auftrag
        Release(editor);
        Assert.AreEqual("aalt", File.ReadAllText(file));
        Assert.IsTrue(editor.IsDirty);
        Save(editor);
        Assert.AreEqual("abalt", File.ReadAllText(file));
        Assert.IsFalse(editor.IsDirty);
    }

    [TestMethod]
    public void PathIsLockedWhileSaving()
    {
        string other = Path.Combine(directory, "text.txt2");
        File.WriteAllText(other, "andere Datei");
        var editor = OpenLoaded();
        Type(editor, "a");
        Hold();
        Key(editor, PhysicalKey.F2);
        Entered();
        Click(editor, 780, 20);
        Type(editor, "2");
        Key(editor, PhysicalKey.F3);
        Release(editor);
        Save(editor);
        Assert.AreEqual("andere Datei", File.ReadAllText(other), "der alte Text darf nicht unter dem neuen Pfad landen");
        Assert.AreEqual("aalt", File.ReadAllText(file));
    }

    [TestMethod]
    public void ClosePromptRemainsWhenAnEarlierSaveTargetCheckFinishes()
    {
        string target = Path.Combine(directory, "neu.txt");
        File.WriteAllText(target, "bestehend");
        var editor = Open("");
        Click(editor, 20, 130);
        Type(editor, "neu");
        Key(editor, PhysicalKey.F2);
        Assert.IsTrue(SpinWait.SpinUntil(() => { manager.Update(0); return !editor.Picker.Loading; }, 5000));
        Assert.IsTrue(editor.Picker.IsOpen);

        Hold();
        Key(editor, PhysicalKey.Enter);
        Entered();
        CloseWindow();
        Assert.IsTrue(editor.CloseConfirmationVisible);
        Release(editor);

        Assert.IsTrue(editor.CloseConfirmationVisible);
        Assert.IsFalse(editor.Overwrite.IsOpen);
        Assert.IsTrue(editor.IsDirty);
        Assert.AreEqual("bestehend", File.ReadAllText(target));
    }

    [TestMethod]
    public void SaveAndCloseClosesOnlyAfterTheWrite()
    {
        var editor = OpenLoaded();
        Type(editor, "a");
        CloseWindow();
        Assert.IsTrue(editor.CloseConfirmationVisible);
        Hold();
        Click(editor, 620, 150);
        Entered();
        Click(editor, 300, 150); // "Verwerfen" kommt zu spaet
        manager.Update(0);
        Assert.AreEqual(1, manager.Count);
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { manager.Update(0); return manager.Count == 0; }, 5000));
        Assert.AreEqual("aalt", File.ReadAllText(file));
    }

    [TestMethod]
    public void SaveAndCloseWithAnErrorKeepsWindowTextAndOriginal()
    {
        var editor = OpenLoaded();
        Type(editor, "a");
        CloseWindow();
        failWrites = true;
        Click(editor, 620, 150);
        Finish(editor);
        Assert.AreEqual(1, manager.Count);
        Assert.IsTrue(editor.CloseConfirmationVisible);
        Assert.IsTrue(editor.IsDirty);
        Assert.AreEqual("alt", File.ReadAllText(file));

        failWrites = false;
        Click(editor, 30, 150); // "Zurueck"
        Save(editor);
        Assert.AreEqual("aalt", File.ReadAllText(file));
        Assert.AreEqual(1, manager.Count, "der alte Schliesswunsch gilt nicht weiter");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ClosingWhileSavingWaitsAndAsksAgainForNewerText(bool typeMore)
    {
        var editor = OpenLoaded();
        Type(editor, "a");
        Hold();
        Key(editor, PhysicalKey.F2);
        Entered();
        CloseWindow();
        Assert.AreEqual(1, manager.Count);
        Assert.IsFalse(editor.CloseConfirmationVisible);
        if (typeMore) Type(editor, "b");
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => { manager.Update(0); return manager.Count == 0 || editor.CloseConfirmationVisible; }, 5000));
        Assert.AreEqual(typeMore ? 1 : 0, manager.Count);
        Assert.AreEqual("aalt", File.ReadAllText(file));
    }

    [TestMethod]
    public void FailedSaveOfUnchangedTextKeepsTheWindowOpen()
    {
        var editor = OpenLoaded();
        failWrites = true;
        Hold();
        Key(editor, PhysicalKey.F2);
        Entered();
        CloseWindow();
        Release(editor);
        Assert.AreEqual(1, manager.Count, "ohne Fenster bliebe der Fehler unbemerkt");
        Assert.IsFalse(editor.CloseConfirmationVisible);
        CloseWindow();
        Assert.AreEqual(0, manager.Count);
    }

    [TestMethod]
    public void ClosingWhileOpeningClosesAtOnce()
    {
        Hold();
        Open(file);
        Entered();
        CloseWindow();
        Assert.AreEqual(0, manager.Count);
        release.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => tasks.Snapshot()[0].State == BackgroundTaskState.Cancelled, 5000));
        Assert.AreEqual("alt", File.ReadAllText(file));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ForcedCloseOrShutdownDoesNotDropAQueuedSave(bool shutdown)
    {
        Thread? worker = null;
        var paused = new BackgroundTaskService(body =>
        {
            worker = new Thread(body) { IsBackground = true };
            return ResultObjectFactory.CreateSuccess(worker);
        });
        var session = new UserSession("u1", "anna", false, directory);
        string target = Path.Combine(directory, "entwurf.txt");
        var editor = new TextEditorApp(new FileService(directory, session: session), painter, target, paused);
        Click(editor, 20, 130);
        Type(editor, "Entwurf");
        Key(editor, PhysicalKey.F2);
        // Abmeldung: Der Desktop schliesst alle Fenster ohne Rueckfrage, bevor der Worker anlaeuft.
        if (shutdown) Assert.IsFalse(paused.StopAll(0), "Das Ausschalten wartet auf das Speichern.");
        else
        {
            session.Logout();
            editor.Close();
        }
        worker!.Start();
        Assert.IsTrue(SpinWait.SpinUntil(() => paused.Snapshot()[0].State is BackgroundTaskState.Completed or BackgroundTaskState.Cancelled, 5000));
        Assert.AreEqual("Entwurf", File.ReadAllText(target));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FileWhoseLoadNeverRanIsNotOverwritten(bool cancelled)
    {
        // Threadstart scheitert oder der Auftrag wird beim Ausschalten abgebrochen: Der Editor ist leer, die Datei nicht.
        Thread? worker = null;
        bool refuse = !cancelled;
        var limited = new BackgroundTaskService(body =>
        {
            if (refuse) return ResultObjectFactory.CreateFailure<Thread>(ResultCode.Failure, "kein Stack");
            worker = new Thread(body) { IsBackground = true };
            if (!cancelled) worker.Start();
            return ResultObjectFactory.CreateSuccess(worker);
        });
        var editor = Open(file, limited);
        if (cancelled)
        {
            limited.StopAll(0);
            worker!.Start();
            Finish(editor);
        }
        refuse = false;
        Click(editor, 20, 130);
        Type(editor, "x");
        Save(editor);
        Assert.IsTrue(editor.IsDirty);
        Assert.AreEqual("alt", File.ReadAllText(file));
    }

    [TestMethod]
    public void NewFileIsSavableAfterALoadThatNeverRan()
    {
        bool refuse = true;
        var limited = new BackgroundTaskService(body =>
        {
            if (refuse) return ResultObjectFactory.CreateFailure<Thread>(ResultCode.Failure, "kein Stack");
            var worker = new Thread(body) { IsBackground = true };
            worker.Start();
            return ResultObjectFactory.CreateSuccess(worker);
        });
        string target = Path.Combine(directory, "neu.txt");
        var editor = Open(target, limited);
        // F3 zeigt seit F10 den Dateidialog; Enter im Pfadfeld laedt weiter direkt.
        Click(editor, 20, 20);
        Key(editor, PhysicalKey.Enter);
        refuse = false;
        Key(editor, PhysicalKey.Enter);
        Finish(editor);
        Click(editor, 20, 130);
        Type(editor, "x");
        Save(editor);
        Assert.IsFalse(editor.IsDirty);
        Assert.AreEqual("x", File.ReadAllText(target));
    }

    // F7: Strg+S/Strg+O neben F2/F3; Strg+Buchstabe liefert nur KeyDown ohne Textzeichen (InputService, Befund G7).
    [TestMethod]
    public void CtrlS_Saves()
    {
        var editor = OpenLoaded();
        Type(editor, "neu ");
        Control(editor, 31);
        Finish(editor);
        Assert.IsFalse(editor.IsDirty);
        Assert.AreEqual("neu alt", File.ReadAllText(file));
    }

    [TestMethod]
    public void CtrlO_Loads()
    {
        var editor = OpenLoaded();
        File.WriteAllText(file, "von aussen");
        Control(editor, 24);
        // Strg+O zeigt den Dateidialog (F10) mit der aktuellen Datei vorausgewaehlt; Enter laedt sie.
        Finish(editor);
        Assert.IsTrue(editor.Picker.IsOpen);
        Key(editor, PhysicalKey.Enter);
        Finish(editor);
        Type(editor, "x");
        Assert.IsTrue(editor.IsDirty);
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        editor.Handle(new(InputEventType.KeyDown, KeyCode: 31));
        Finish(editor);
        Assert.AreEqual("xvon aussen", File.ReadAllText(file));
    }

    [TestMethod]
    public void CtrlS_KeyDownWithoutText_DoesNotInsertS()
    {
        var editor = OpenLoaded();
        Control(editor, 31);
        Finish(editor);
        int saved = writes;
        Assert.IsTrue(saved > 0);
        // Nach dem Loslassen von Strg ist S wieder ein gewoehnlicher Buchstabe und speichert nicht.
        editor.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
        editor.Handle(new(InputEventType.KeyDown, KeyCode: 31, IsTextKey: true));
        editor.Handle(new(InputEventType.Text, Character: 's'));
        Assert.AreEqual("salt", editor.Document.Text);
        Assert.AreEqual(saved, writes);
        Assert.IsTrue(editor.IsDirty);
    }

    [TestMethod]
    public void CtrlS_Repeat_SavesOnce()
    {
        var editor = OpenLoaded();
        Type(editor, "a");
        Control(editor, 31);
        Finish(editor);
        int saved = writes;
        Hold();
        for (int i = 0; i < 3; i++) editor.Handle(new(InputEventType.KeyDown, KeyCode: 31, IsRepeat: true));
        Assert.IsFalse(entered.Wait(200), "gehaltene Taste startet keinen weiteren Auftrag");
        release.Set();
        Assert.AreEqual(saved, writes);
        Assert.AreEqual("aalt", File.ReadAllText(file));
    }

    [TestMethod]
    public void Ctrl_ReleasedByReset_SIsTextAgain()
    {
        var editor = OpenLoaded();
        entered.Reset();
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        editor.Handle(new(InputEventType.Reset));
        editor.Handle(new(InputEventType.KeyDown, KeyCode: 31, IsTextKey: true));
        Assert.IsFalse(entered.Wait(200));
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public void CursorPosition_AfterTwoLines_IsLine3Column1()
    {
        var box = new UiTextBox(100, true);
        Assert.AreEqual((1, 1), box.CursorPosition);
        foreach (char character in "ab\ncd\n")
            box.Handle(character == '\n' ? new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Enter) : new(InputEventType.Text, Character: character));
        Assert.AreEqual((3, 1), box.CursorPosition);
        box.Handle(new(InputEventType.Text, Character: 'x'));
        Assert.AreEqual((3, 2), box.CursorPosition);
    }

    [TestMethod]
    public void CursorPosition_CountsTextLines_NotWrappedRows()
    {
        // 60 px breit: 6 Spalten; "abcdefghij" belegt zwei Umbruchzeilen, bleibt aber Textzeile 1.
        var box = new UiTextBox(100, true) { Bounds = new(0, 0, 60, 80) };
        box.SetText("abcdefghij\nz");
        box.Draw(new PixelSurface(60, 80, new int[4800]), painter, 0, 0, true);
        for (int i = 0; i < 8; i++) box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        Assert.AreEqual((1, 9), box.CursorPosition);
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.End));
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.End));
        Assert.AreEqual((2, 2), box.CursorPosition);
    }

    [TestMethod]
    public void CursorPosition_Cached_RecountsOnNewTextAtSameCursor()
    {
        // Review F7, P3: Die Position wird zwischengespeichert; neuer Text bei gleichem Cursorindex muss neu gezaehlt werden.
        var box = new UiTextBox(100, true);
        box.SetText("ab\ncd");
        for (int i = 0; i < 3; i++) box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        Assert.AreEqual((2, 1), box.CursorPosition);
        Assert.AreEqual((2, 1), box.CursorPosition);
        box.SetText("x\ny\nz");
        for (int i = 0; i < 3; i++) box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        Assert.AreEqual(3, box.Cursor);
        Assert.AreEqual((2, 2), box.CursorPosition);
        box.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Right));
        Assert.AreEqual((3, 1), box.CursorPosition);
    }

    // F8: Rueckgaengig bis zum gespeicherten Stand macht den Editor wieder unveraendert (Textvergleich in IsDirty).
    [TestMethod]
    public void Editor_UndoToSavedText_IsNotDirty()
    {
        var editor = OpenLoaded();
        Type(editor, "neu ");
        Assert.IsTrue(editor.IsDirty);
        Control(editor, 21);
        Assert.IsFalse(editor.IsDirty);
        Control(editor, 44);
        Assert.IsTrue(editor.IsDirty);
        Assert.AreEqual("neu alt", editor.Document.Text);
    }

    // Laden setzt den Text neu: Strg+Z holt den Inhalt vor dem Laden nicht zurueck.
    [TestMethod]
    public void Editor_Load_ClearsUndo()
    {
        var editor = OpenLoaded();
        Type(editor, "x");
        Save(editor);
        File.WriteAllText(file, "von aussen");
        Control(editor, 24);
        Finish(editor);
        Key(editor, PhysicalKey.Enter);
        Finish(editor);
        Control(editor, 21);
        Assert.AreEqual("von aussen", editor.Document.Text);
        Assert.IsFalse(editor.IsDirty);
    }

    private static void Control(TextEditorApp editor, byte key)
    {
        editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)PhysicalKey.Control));
        editor.Handle(new(InputEventType.KeyDown, KeyCode: key));
        editor.Handle(new(InputEventType.KeyUp, KeyCode: key));
        editor.Handle(new(InputEventType.KeyUp, KeyCode: (byte)PhysicalKey.Control));
    }

    private TextEditorApp Open(string path, BackgroundTaskService? service = null)
    {
        var files = new FileService(directory, (from, to, overwrite) =>
        {
            if (failWrites) throw new IOException("Schreibfehler");
            writes++;
            File.Move(from, to, overwrite);
        }, pathGuard: (_, _) =>
        {
            entered.Set();
            release.Wait(CancellationToken.None);
            return ResultErr.CreateSuccess();
        });
        var editor = new TextEditorApp(files, painter, path, service ?? tasks);
        manager.Add(new Window("Editor", 20, 20, 800, 560, editor));
        return editor;
    }

    private TextEditorApp OpenLoaded()
    {
        var editor = Open(file);
        Finish(editor);
        return editor;
    }

    private void Hold() { entered.Reset(); release.Reset(); }
    private void Entered() => Assert.IsTrue(entered.Wait(5000));
    private void Release(TextEditorApp editor) { release.Set(); Finish(editor); }

    // NeedsAnimation zeigt ein abgeholtes Ergebnis an und gilt bis zum naechsten Zeichnen.
    private void Finish(TextEditorApp editor)
    {
        editor.Draw(new PixelSurface(800, 560, new int[800 * 560]), 0, 0, 796, 526, true);
        Assert.IsTrue(SpinWait.SpinUntil(() => { manager.Update(0); return editor.NeedsAnimation; }, 5000));
    }

    private void Save(TextEditorApp editor) { Key(editor, PhysicalKey.F2); Finish(editor); }
    private void CloseWindow() => manager.RequestClose(manager.GetWindow(0));
    private static void Key(TextEditorApp editor, PhysicalKey key) => editor.Handle(new(InputEventType.KeyDown, KeyCode: (byte)key));
    private static void Type(TextEditorApp editor, string text)
    { foreach (char character in text) editor.Handle(new(InputEventType.Text, Character: character)); }
    private static void Click(TextEditorApp editor, int x, int y)
    {
        editor.Handle(new(InputEventType.PointerDown, X: x, Y: y, Button: PointerButtons.Left));
        editor.Handle(new(InputEventType.PointerUp, X: x, Y: y, Button: PointerButtons.Left));
    }
}
