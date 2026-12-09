using System;
using System.IO;
using ProjektZeh.Apps.FileManager;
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
    private readonly UiTextBox search;
    private readonly UiButton load;
    private readonly UiButton save;
    private readonly UiButton clear;
    private readonly UiButton keep;
    private readonly UiButton discard;
    private readonly UiButton saveClose;
    // Dateidialog (F10) auf dem FileJob des Editors, Rueckfrage vor dem Ersetzen einer vorhandenen Datei.
    private readonly FilePicker picker;
    private readonly UiConfirm overwrite;
    // Vorgeschlagener Pfad einer neuen Datei (Start ohne Pfad, "Neu"); solange das Pfadfeld ihn unveraendert zeigt, fragt Speichern per Dialog.
    private string? suggestedPath;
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
    private bool shift;
    private const byte KeyS = 31, KeyO = 24, KeyF = 33;
    /// <summary>Meldung fuer Speichern nach /proc, /sys oder /dev (FE Befund 2: sonst stand dort der Rohtext cause='ForeignMount').</summary>
    internal const string ReadOnlyMessage = "Nur lesbar: unter anderem Pfad speichern.";
    // Suchzeile (F9): bei geschlossener Zeile ohne Flaeche und deaktiviert, damit das Bedienfeld sie weder zeichnet noch anwaehlt.
    private bool searchOpen;
    private string searchStatus = "";
    // Text der Cursorposition, nur bei Aenderung neu gebaut: Ruhiges Zeichnen allokiert nicht (Apps_SteadyDrawing_...).
    private (int Line, int Column) shownPosition;
    private string positionText = "";
    private int lastWidth = 796, lastHeight = 526;
    private bool IsSaving => saving && fileJob.IsBusy;
    public bool IsCloseRequested => allowClose;
    // Nach "Verwerfen" schliesst das Fenster ohnehin; dann haelt es kein Abmelden mehr auf (Bedienbarkeit G1).
    public bool HasUnsavedWork => !allowClose && (IsDirty || IsSaving);
    public bool IsDirty => !string.Equals(document.Text, savedText, StringComparison.Ordinal);
    public bool CloseConfirmationVisible => closing;
    internal UiTextBox Document => document;
    internal UiTextBox SearchBox => search;
    internal bool SearchOpen => searchOpen;
    internal string SearchStatus => searchStatus;
    // Solange die Suchzeile offen ist, schliesst Esc sie statt den Desktop zu verlassen; die Rueckfrage beim Schliessen braucht kein Esc.
    public bool CapturesEscape => searchOpen && !closing || picker.IsOpen || overwrite.IsOpen;
    internal FilePicker Picker => picker;
    internal UiConfirm Overwrite => overwrite;
    internal string Status => status;
    // Das Ergebnis eines Auftrags kommt ohne Eingabe: ein Bild anfordern, statt bis zum naechsten Halbsekundentakt zu warten.
    public bool NeedsAnimation => redraw;

    public TextEditorApp(FileService files, UiPainter painter, string initialPath = "", BackgroundTaskService? fileTasks = null)
    {
        this.files = files;
        fileJob = new(files, fileTasks);
        this.painter = painter;
        path = new UiTextBox(1024, painter: painter);
        document = new UiTextBox(FileService.MaximumTextLength, true, painter: painter) { AlwaysShowSelection = true };
        search = new UiTextBox(128, painter: painter) { Enabled = false };
        path.SetText(initialPath);
        load = new("Oeffnen", OpenDialog);
        save = new("Speichern", () => Save());
        clear = new("Neu", New);
        keep = new("Zurueck", () => { closing = false; panel.Focus(document); });
        discard = new("Verwerfen", () => { allowClose = true; closing = false; });
        saveClose = new("Speichern", () => Save(close: true));
        foreach (var item in new UiControl[] { path, load, save, clear, search, document }) panel.Add(item);
        foreach (var item in new UiControl[] { keep, discard, saveClose }) confirmation.Add(item);
        picker = new FilePicker(files, fileJob, painter);
        overwrite = new UiConfirm(painter);
        path.Submitted = Load;
        search.Submitted = () => Find(shift);
        Layout(796, 526);
    }

    public void Start()
    {
        if (!string.IsNullOrEmpty(path.Text)) Load();
        else SuggestNewPath();
    }

    public void Handle(InputEvent value)
    {
        if (value.Type == InputEventType.Reset) control = shift = false;
        else if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp && value.KeyCode is (byte)PhysicalKey.LeftShift or (byte)PhysicalKey.RightShift)
            shift = value.Type == InputEventType.KeyDown;
        else if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp && value.KeyCode == (byte)PhysicalKey.Control)
            control = value.Type == InputEventType.KeyDown;
        if (closing)
        {
            // "Speichern" ist gewaehlt und nicht abbrechbar; nur losgelassene Tasten und Reset duerfen nicht verloren gehen.
            if (!fileJob.IsBusy || value.Type is InputEventType.KeyUp or InputEventType.Reset) confirmation.Handle(value);
            return;
        }
        // Offener Dialog oder offene Rueckfrage bekommt alles; Reset geht zusaetzlich an das Bedienfeld.
        if (picker.Handle(value) || overwrite.Handle(value)) return;
        // Beim Speichern bleibt nur das Dokument bedienbar: Ein neuer Pfad, dessen F3 abgelehnt wird, stuende sonst ueber dem alten Text.
        path.Enabled = !fileJob.IsBusy;
        document.Enabled = !fileJob.IsBusy || saving;
        if (value.Type == InputEventType.KeyDown && value.KeyCode == (byte)PhysicalKey.Escape && searchOpen)
        {
            CloseSearch();
            return;
        }
        if (value.Type == InputEventType.KeyDown && control && value.KeyCode == KeyF)
        {
            if (!value.IsRepeat) OpenSearch();
            return;
        }
        if (value.Type == InputEventType.KeyDown && control && value.KeyCode is KeyS or KeyO)
        {
            // Eine gehaltene Taste wiederholt nur KeyDown: genau ein Auftrag je Druck, und keine Wiederholung erreicht das Textfeld.
            if (value.IsRepeat) return;
            if (value.KeyCode == KeyS) Save();
            else OpenDialog();
        }
        else if (value.Type == InputEventType.KeyDown && !value.IsRepeat && value.KeyCode == (byte)PhysicalKey.F2) Save();
        else if (value.Type == InputEventType.KeyDown && !value.IsRepeat && value.KeyCode == (byte)PhysicalKey.F3) OpenDialog();
        else panel.Handle(value);
    }
    public void Update(long milliseconds)
    {
        if (fileJob.Poll()) redraw = true;
        picker.Update();
    }
    public void Resize(int width, int height) => Layout(width, height);

    private void OpenSearch()
    {
        searchOpen = true;
        search.Enabled = true;
        panel.Focus(search);
        search.SelectAll();
        Layout(lastWidth, lastHeight);
    }

    private void CloseSearch()
    {
        searchOpen = false;
        search.Enabled = false;
        searchStatus = "";
        panel.Focus(document);
        Layout(lastWidth, lastHeight);
    }

    /// <summary>Sucht ab dem Cursor des Dokuments (ohne Beachtung der Gross-/Kleinschreibung), am Ende von der anderen Seite weiter (F9).
    /// Ohne Suchtext oder Dokumenttext geschieht nichts; ohne Treffer bleiben Markierung und Cursor unveraendert.</summary>
    private void Find(bool backwards)
    {
        string needle = search.Text, text = document.Text;
        if (needle.Length == 0 || text.Length == 0) { searchStatus = ""; return; }
        var (selectionStart, selectionLength) = (document.SelectionStart, document.SelectionLength);
        int found;
        if (backwards)
        {
            found = text.AsSpan(0, selectionStart).LastIndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (found < 0) found = text.AsSpan().LastIndexOf(needle, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            int from = selectionStart + selectionLength;
            found = text.AsSpan(from).IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            found = found < 0 ? text.AsSpan().IndexOf(needle, StringComparison.OrdinalIgnoreCase) : found + from;
        }
        if (found < 0) { searchStatus = "Nicht gefunden"; return; }
        // Alle Treffer zaehlen (auch ueberlappende); i ist die Zahl der Treffer bis einschliesslich dieser Stelle.
        int total = 0, index = 0;
        for (int at = text.AsSpan().IndexOf(needle, StringComparison.OrdinalIgnoreCase), offset = 0; at >= 0;)
        {
            total++;
            if (offset + at <= found) index = total;
            offset += at + 1;
            at = offset >= text.Length ? -1 : text.AsSpan(offset).IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        }
        document.Select(found, needle.Length);
        searchStatus = $"Treffer {index} von {total}";
    }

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
            suggestedPath = null;
            string text = loaded.Result.Value!;
            newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            document.SetText(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            savedText = document.Text;
            status = files.IsVirtualPath(target) ? "Nur lesbar. Strg+O: andere Datei" : "Datei geoeffnet. Strg+S: speichern";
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

    /// <summary>Ordner der Datei im Pfadfeld, sonst das Arbeitsverzeichnis; nur Zeichenketten, kein Plattenzugriff auf der Schleife.</summary>
    private (string Directory, string Name) SplitPath()
    {
        try
        {
            string full = Path.GetFullPath(string.IsNullOrWhiteSpace(path.Text) ? files.CurrentDirectory : path.Text, files.CurrentDirectory);
            string? folder = Path.GetDirectoryName(full);
            return string.IsNullOrEmpty(folder) ? (full, "") : (folder, Path.GetFileName(full));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (files.CurrentDirectory, "");
        }
    }

    /// <summary>"Oeffnen", F3, Strg+O (F10): Dateidialog im Ordner der aktuellen Datei, die vorausgewaehlt ist. Enter im Pfadfeld laedt weiter direkt.</summary>
    private void OpenDialog()
    {
        if (RejectWhileBusy()) return;
        if (IsDirty) { status = "Ungespeichert: zuerst speichern oder Fenster schliessen."; return; }
        var (folder, name) = SplitPath();
        picker.Open(folder, false, name, null, chosen =>
        {
            path.SetText(chosen);
            Load();
        });
    }

    private void SuggestNewPath()
    {
        suggestedPath = Path.Combine(files.CurrentDirectory, "neu.txt");
        path.SetText(suggestedPath);
    }

    /// <summary>Speichermodus des Dialogs; eine vorhandene Datei ersetzt der Editor erst nach Rueckfrage. Die Pruefung laeuft als Auftrag.</summary>
    private void SaveDialog()
    {
        var (folder, name) = SplitPath();
        picker.Open(folder, true, name, null, chosen => SaveChecked(chosen, false));
    }

    /// <summary>Speichert unter target; liegt dort schon eine Datei, erst nach Rueckfrage. Die Pruefung laeuft als Auftrag.</summary>
    private void SaveChecked(string target, bool close)
    {
        if (files.IsVirtualPath(target)) { RejectReadOnly(close); return; }
        var started = fileJob.Start("Editor: Ziel pruefen", () => FileExists(target), exists =>
        {
            // Eine spaeter geoeffnete Schliessen-Rueckfrage entscheidet jetzt ueber den ungespeicherten Text.
            if (closing && !close) return;
            // Ohne Ordnerliste ist offen, ob die Datei schon da ist: nichts schreiben, die Meldung zeigen.
            if (!exists.IsOK()) { status = exists.Status.Message; return; }
            if (!exists.Value) { SaveTo(target, close); return; }
            // Die Rueckfrage beim Schliessen deckte die Frage sonst zu; "Abbrechen" laesst das Fenster offen und den Text ungespeichert.
            closing = false;
            overwrite.Ask("Datei ersetzen?", Path.GetFileName(target) + " ist schon vorhanden. Ersetzen?", "Ersetzen", () => SaveTo(target, close), danger: true);
        }, error => status = error.Message);
        if (!started.IsOK()) status = started.Message;
    }

    /// <summary>Ob im Ordner von target eine Datei dieses Namens steht, aus der Ordnerliste (F10-Review): Ein Fehler von GetFileSize
    /// unterscheidet nicht zwischen fehlend und unlesbar, im Gast meldet es fuer eine fehlende Datei "verweigert" (D8).
    /// Ein Ordner gleichen Namens zaehlt nicht; das Schreiben lehnt ihn mit der Meldung des FileService ab.
    /// Namen ohne Gross-/Kleinschreibung wie auf FAT; auf ext2 fragt das bei reinem Schreibunterschied vorsichtshalber nach.</summary>
    private ResultObject<bool> FileExists(string target)
    {
        // Nur Zeichenketten wie SplitPath: ResolvePath fragt den Pfadwaechter, und der meldet fuer eine fehlende Datei im Gast "Pfadkomponente fehlt".
        string full;
        try { full = Path.GetFullPath(target, files.CurrentDirectory); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        { return ResultObjectFactory.CreateFailure<bool>(ResultCode.InvalidArgument, exception.Message); }
        string? folder = Path.GetDirectoryName(full);
        string name = Path.GetFileName(full);
        if (string.IsNullOrEmpty(folder) || name.Length == 0) return ResultObjectFactory.CreateSuccess(false);
        var listed = files.ListDirectory(folder);
        if (!listed.IsOK()) return ResultObjectFactory.CreateFailure<bool>(listed.Status);
        foreach (var entry in listed.Value!)
            if (!entry.IsDirectory && string.Equals(Path.GetFileName(entry.Path), name, StringComparison.OrdinalIgnoreCase))
                return ResultObjectFactory.CreateSuccess(true);
        return ResultObjectFactory.CreateSuccess(false);
    }

    private void SaveTo(string target, bool close = false)
    {
        path.SetText(target);
        suggestedPath = null;
        Save(close);
    }

    private void New()
    {
        if (RejectWhileBusy()) return;
        if (IsDirty) { status = "Ungespeichert: zuerst speichern oder Fenster schliessen."; return; }
        document.SetText("");
        savedText = "";
        newline = "\n";
        SuggestNewPath();
        status = "Neue Datei. Speichern fragt nach dem Namen.";
        panel.Focus(document);
    }

    private void Save(bool close = false)
    {
        if (RejectWhileBusy()) return;
        if (files.IsVirtualPath(path.Text)) { RejectReadOnly(close); return; }
        // Neue Datei mit unveraendertem Vorschlag: erst Ort und Namen waehlen (F10). Beim Speichern-und-Schliessen bleibt der Vorschlag,
        // damit die Rueckfrage beim Schliessen nicht hinter einem Dialog haengt; eine vorhandene Datei ersetzt auch er nur nach Rueckfrage.
        if (suggestedPath != null && string.Equals(path.Text, suggestedPath, StringComparison.Ordinal))
        {
            if (close) SaveChecked(path.Text, true);
            else SaveDialog();
            return;
        }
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

    /// <summary>Lehnt Speichern in einen virtuellen Baum ab wie ein gescheitertes Speichern: Text bleibt, beim Schliessen bleibt das Fenster offen.</summary>
    private void RejectReadOnly(bool close)
    {
        closeAfterSave = close;
        FinishSave(ResultErr.CreateFailure(ResultCode.Failure, ReadOnlyMessage), document.Text);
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
        picker.Cancel();
        overwrite.Cancel();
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
        if (searchOpen)
        {
            int statusLeft = x + search.Bounds.X + search.Bounds.Width + 8;
            painter.Text(surface, searchStatus.Length > 0 ? searchStatus : "Enter: weiter | Umschalt+Enter: zurueck | Esc: schliessen",
                statusLeft, y + search.Bounds.Y + (search.Bounds.Height - painter.GlyphHeight) / 2, x + width - 8 - statusLeft);
        }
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
        picker.Draw(surface, x, y, width, height, active);
        overwrite.Draw(surface, x, y, width, height, active);
    }

    private void Layout(int width, int height)
    {
        path.Bounds = new(8, 8, width - 16, 44);
        UiLayout.Row(8, 60, width - 16, load, save, clear);
        lastWidth = width;
        lastHeight = height;
        // Suchzeile unter den Knoepfen; das Dokument rueckt dafuer nach unten. Geschlossen hat sie keine Flaeche.
        int searchHeight = searchOpen ? 44 : 0;
        int searchWidth = Math.Min(width - 16, Math.Max(120, (width - 16) * 2 / 5));
        search.Bounds = searchOpen ? new(8, 112, searchWidth, 36) : new(0, 0, 0, 0);
        document.Bounds = new(8, 112 + searchHeight, width - 16, Math.Max(48, height - 128 - searchHeight - 2 * painter.GlyphHeight));
        UiLayout.Row(16, 132, width - 32, keep, discard, saveClose);
    }

    public void Close()
    {
        control = shift = false;
        searchOpen = false;
        search.Enabled = false;
        search.SetText("");
        searchStatus = "";
        picker.Cancel();
        overwrite.Cancel();
        suggestedPath = null;
        // Ein angefordertes Speichern laeuft auch nach dem Schliessen (Abmeldung) zu Ende; abgebrochen wird nur das Oeffnen.
        if (!IsSaving) fileJob.Close();
        panel.Handle(new(InputEventType.Reset));
        confirmation.Handle(new(InputEventType.Reset));
        document.SetText("");
        path.SetText("");
        savedText = "";
    }
}
