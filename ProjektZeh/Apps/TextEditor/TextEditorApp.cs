using System;
using System.IO;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.TextEditor;

internal sealed class TextEditorApp : IApplication
{
    private readonly FileService files;
    private readonly FileJob fileJob;
    private readonly UiPainter painter;
    private readonly UiPanel panel = new();
    private readonly UiPanel confirmation = new();
    private readonly UiTextBox path;
    private readonly UiTextBox document;
    private readonly UiButton load;
    private readonly UiButton save;
    private readonly UiButton clear;
    private readonly UiButton keep;
    private readonly UiButton discard;
    private readonly UiButton saveClose;
    private string savedText = "";
    // Datei, die nicht geladen werden konnte (kein UTF-8, zu gross, Auftrag abgebrochen): Speichern unter diesem Pfad wuerde sie leeren (#201).
    private string? unloadedPath;
    private string newline = "\n";
    private string status = "Strg+O: oeffnen | Strg+S: speichern | Tab: Fokus";
    private bool closing;
    private bool allowClose;
    // Art des letzten Auftrags; gilt nur zusammen mit fileJob.IsBusy, weil nach einem Kontowechsel kein Rueckruf kommt.
    private bool saving;
    private bool closeAfterSave;
    private bool redraw;
    // Strg merkt sich der Editor selbst (F7), wie UiPanel fuer G7; Strg+Buchstabe liefert nur KeyDown ohne Textzeichen.
    private bool control;
    private const byte KeyS = 31, KeyO = 24;
    // Text der Cursorposition, nur bei Aenderung neu gebaut: Ruhiges Zeichnen allokiert nicht (Apps_SteadyDrawing_...).
    private (int Line, int Column) shownPosition;
    private string positionText = "";
    private bool IsSaving => saving && fileJob.IsBusy;
    public bool IsCloseRequested => allowClose;
    // Nach "Verwerfen" schliesst das Fenster ohnehin; dann haelt es kein Abmelden mehr auf (Bedienbarkeit G1).
    public bool HasUnsavedWork => !allowClose && (IsDirty || IsSaving);
    public bool IsDirty => !string.Equals(document.Text, savedText, StringComparison.Ordinal);
    public bool CloseConfirmationVisible => closing;
    internal UiTextBox Document => document;
    // Das Ergebnis eines Auftrags kommt ohne Eingabe: ein Bild anfordern, statt bis zum naechsten Halbsekundentakt zu warten.
    public bool NeedsAnimation => redraw;

    public TextEditorApp(FileService files, UiPainter painter, string initialPath = "", BackgroundTaskService? fileTasks = null)
    {
        this.files = files;
        fileJob = new(files, fileTasks);
        this.painter = painter;
        path = new UiTextBox(1024, painter: painter);
        document = new UiTextBox(FileService.MaximumTextLength, true, painter: painter);
        path.SetText(initialPath);
        load = new("Oeffnen", Load);
        save = new("Speichern", () => Save());
        clear = new("Neu", New);
        keep = new("Zurueck", () => { closing = false; panel.Focus(document); });
        discard = new("Verwerfen", () => { allowClose = true; closing = false; });
        saveClose = new("Speichern", () => Save(close: true));
        foreach (var item in new UiControl[] { path, load, save, clear, document }) panel.Add(item);
        foreach (var item in new UiControl[] { keep, discard, saveClose }) confirmation.Add(item);
        path.Submitted = Load;
        Layout(796, 526);
    }

    public void Start()
    {
        if (!string.IsNullOrEmpty(path.Text)) Load();
        else path.SetText(Path.Combine(files.CurrentDirectory, "neu.txt"));
    }

    public void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset) control = false;
        else if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp && value.KeyCode == (byte)PhysicalKey.Control)
            control = value.Type == InputEventType.KeyDown;
        if (closing)
        {
            // "Speichern" ist gewaehlt und nicht abbrechbar; nur losgelassene Tasten und Reset duerfen nicht verloren gehen.
            if (!fileJob.IsBusy || value.Type is InputEventType.KeyUp or InputEventType.Reset) confirmation.Handle(value);
            return;
        }
        // Beim Speichern bleibt nur das Dokument bedienbar: Ein neuer Pfad, dessen F3 abgelehnt wird, stuende sonst ueber dem alten Text.
        path.Enabled = !fileJob.IsBusy;
        document.Enabled = !fileJob.IsBusy || saving;
        if (value.Type == InputEventType.KeyDown && control && value.KeyCode is KeyS or KeyO)
        {
            // Eine gehaltene Taste wiederholt nur KeyDown: genau ein Auftrag je Druck, und keine Wiederholung erreicht das Textfeld.
            if (value.IsRepeat) return;
            if (value.KeyCode == KeyS) Save();
            else Load();
        }
        else if (value.Type == InputEventType.KeyDown && !value.IsRepeat && value.KeyCode == (byte)PhysicalKey.F2) Save();
        else if (value.Type == InputEventType.KeyDown && !value.IsRepeat && value.KeyCode == (byte)PhysicalKey.F3) Load();
        else panel.Handle(value);
    }
    public void Update(long milliseconds) { if (fileJob.Poll()) redraw = true; }
    public void Resize(int width, int height) => Layout(width, height);

    private void Load()
    {
        if (RejectWhileBusy()) return;
        if (IsDirty) { status = "Ungespeichert: zuerst speichern oder Fenster schliessen."; return; }
        string target = path.Text;
        string? previous = unloadedPath;
        // Schon vor dem Auftrag: Auch wenn er nicht startet oder abgebrochen wird, ist der Inhalt der Datei nicht im Editor.
        unloadedPath = target;
        saving = false;
        status = "Oeffne ...";
        var started = fileJob.Start("Editor: oeffnen", () =>
        {
            // Virtuelle Dateien (Oeffnen aus dem Dateimanager) aus dem Erzeuger; Speichern dorthin lehnt FileService ab.
            var result = files.ReadTextOrVirtual(target);
            return (Result: result, Exists: result.IsOK() || files.GetFileSize(target).IsOK());
        }, loaded =>
        {
            if (!loaded.Result.IsOK())
            {
                // Die Sperre eines frueheren, nicht gelaufenen Oeffnens derselben Datei ist damit erledigt: Es gibt nichts zu leeren.
                if (!loaded.Exists) unloadedPath = previous == target ? null : previous;
                status = loaded.Result.Status.Message;
                return;
            }
            unloadedPath = null;
            string text = loaded.Result.Value!;
            newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            document.SetText(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            savedText = document.Text;
            status = "Datei geoeffnet. Strg+S: speichern";
            panel.Focus(document);
        }, error => status = error.Message);
        if (!started.IsOK()) status = started.Message;
    }

    private bool RejectWhileBusy()
    {
        if (!fileJob.IsBusy) return false;
        status = saving ? "Speichern laeuft noch ..." : "Oeffnen laeuft noch ...";
        return true;
    }

    private void New()
    {
        if (RejectWhileBusy()) return;
        if (IsDirty) { status = "Ungespeichert: zuerst speichern oder Fenster schliessen."; return; }
        document.SetText("");
        savedText = "";
        newline = "\n";
        path.SetText(Path.Combine(files.CurrentDirectory, "neu.txt"));
        status = "Neue Datei. Pfad vor dem Speichern pruefen.";
        panel.Focus(document);
    }

    private void Save(bool close = false)
    {
        if (RejectWhileBusy()) return;
        // Auf der Schleife festhalten: Waehrend des Speicherns darf weitergetippt werden.
        string target = path.Text;
        string text = document.Text;
        string ending = newline;
        string? unloaded = unloadedPath;
        saving = true;
        closeAfterSave = close;
        status = "Speichere ...";
        var started = fileJob.Start("Editor: speichern", () =>
        {
            // Aufgeloest und ohne Gross-/Kleinschreibung (FAT): ./datei oder ein absoluter Pfad umgehen die Sperre nicht.
            // Auf ext2 sperrt das auch eine andere Datei, die sich nur in der Schreibung unterscheidet; das ist gewollt vorsichtig.
            if (unloaded != null && files.ResolvePath(target).Value is { } resolved &&
                string.Equals(resolved, files.ResolvePath(unloaded).Value, StringComparison.OrdinalIgnoreCase))
                return ResultErr.CreateFailure(ResultCode.Failure, "Datei wurde nicht geladen und bleibt unveraendert; unter anderem Pfad speichern.");
            return files.WriteText(target, ending == "\n" ? text : text.Replace("\n", ending, StringComparison.Ordinal));
        }, result => FinishSave(result, text), error => FinishSave(error, text), cancellable: false);
        if (!started.IsOK()) FinishSave(started, text);
    }

    private void FinishSave(ResultErr result, string text)
    {
        if (result.IsOK()) savedText = text;
        status = !result.IsOK() ? result.Message
            : IsDirty ? "Gespeichert; neuere Aenderungen noch nicht. Strg+S: speichern" : "Gespeichert. Strg+O: erneut oeffnen";
        if (!closeAfterSave) return;
        closeAfterSave = false;
        // Fragt bei ungespeichertem Text (Fehler oder weitergetippt) nach; nach einem Fehler bleibt das Fenster immer offen.
        if (RequestClose() && result.IsOK()) allowClose = true;
    }

    public bool RequestClose()
    {
        if (allowClose) return true;
        if (IsSaving)
        {
            closeAfterSave = true;
            status = "Speichere ... Das Fenster schliesst danach.";
            return false;
        }
        if (!IsDirty) return true;
        panel.Handle(new(InputEventType.Reset));
        closing = true;
        confirmation.Focus(keep);
        return false;
    }

    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active)
    {
        redraw = false;
        Layout(width, height);
        surface.FillRectangle(x, y, width, height, UiPainter.Background);
        if (closing)
        {
            painter.Text(surface, "Ungespeicherte Aenderungen", x + 16, y + 24, width - 32, UiPainter.Accent);
            painter.Text(surface, "Speichern oder verwerfen?", x + 16, y + 24 + painter.GlyphHeight + 8, width - 32);
            confirmation.Draw(surface, painter, x, y, active);
            painter.Text(surface, status, x + 16, y + 200, width - 32);
            return;
        }
        panel.Draw(surface, painter, x, y, active);
        // Zeile und Spalte rechts in der Zeile des Speicherstands (F7); dort ist Platz, die Statusmeldung darunter bleibt ungekuerzt.
        var current = document.CursorPosition;
        if (current != shownPosition || positionText.Length == 0)
        {
            shownPosition = current;
            positionText = $"Zeile {current.Line}, Spalte {current.Column}";
        }
        string position = positionText;
        int positionWidth = position.Length * painter.GlyphWidth;
        int stateTop = y + height - 2 * painter.GlyphHeight - 12;
        painter.Text(surface, IsDirty ? "* Ungespeichert" : "Gespeicherter Stand", x + 8, stateTop, Math.Max(0, width - 32 - positionWidth), UiPainter.Accent);
        painter.Text(surface, position, x + width - 8 - positionWidth, stateTop, positionWidth);
        painter.Text(surface, status, x + 8, y + height - painter.GlyphHeight - 6, width - 16);
    }

    private void Layout(int width, int height)
    {
        path.Bounds = new(8, 8, width - 16, 44);
        UiLayout.Row(8, 60, width - 16, load, save, clear);
        document.Bounds = new(8, 112, width - 16, Math.Max(48, height - 128 - 2 * painter.GlyphHeight));
        UiLayout.Row(16, 132, width - 32, keep, discard, saveClose);
    }

    public void Close()
    {
        control = false;
        // Ein angefordertes Speichern laeuft auch nach dem Schliessen (Abmeldung) zu Ende; abgebrochen wird nur das Oeffnen.
        if (!IsSaving) fileJob.Close();
        panel.Handle(new(InputEventType.Reset));
        confirmation.Handle(new(InputEventType.Reset));
        document.SetText("");
        path.SetText("");
        savedText = "";
    }
}
