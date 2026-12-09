using System;
using System.IO;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

/// <summary>
/// Dateiauswahl als Karte ueber dem Fensterinhalt (Bedienbarkeit F10); solange IsOpen gilt, bekommt nur sie Eingaben (der Besitzer
/// meldet CapturesEscape). Nutzt den FileService und den FileJob des Besitzers: Gelistet wird auf dessen Worker, und der Dialog aendert
/// das Arbeitsverzeichnis des Dienstes nicht (alle Pfade absolut). Zeigerkoordinaten wie bei UiConfirm relativ zum Fensterinhalt.
/// </summary>
internal sealed class FilePicker
{
    private const int Padding = 16;
    private readonly FileService files;
    private readonly FileJob job;
    private readonly UiPainter painter;
    private readonly UiPanel panel = new();
    private readonly UiButton up;
    private readonly UiList list = new() { DoubleClick = true };
    private readonly UiTextBox name;
    private readonly UiButton cancel;
    private readonly UiButton confirm;
    private bool save;
    private string? extension;
    private Action<string>? chosen;
    private string directory = "";
    private string title = "";
    private string error = "";
    private FileEntry[] entries = [];
    // Zaehlt jede Anfrage; ein Ergebnis fuer eine aeltere Anfrage (oder nach Cancel) wird verworfen.
    private int request;
    private int lastWidth = 796, lastHeight = 526;

    public bool IsOpen { get; private set; }
    internal string Directory => directory;
    internal string Error => error;
    internal bool Loading { get; private set; }
    internal UiList List => list;
    internal UiTextBox NameBox => name;
    internal UiButton ConfirmButton => confirm;
    internal UiButton CancelButton => cancel;
    /// <summary>Angezeigter Name des gewaehlten Eintrags (Ordner mit "/"), null ohne Auswahl.</summary>
    internal string? SelectedName => Selected is { } entry ? Path.GetFileName(entry.Path) + (entry.IsDirectory ? "/" : "") : null;
    /// <summary>Zuletzt gezeichnete Karte in Bildschirmkoordinaten.</summary>
    internal UiRect Card { get; private set; }

    public FilePicker(FileService files, FileJob job, UiPainter painter)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(painter);
        this.files = files;
        this.job = job;
        this.painter = painter;
        up = new("Hoch", Up);
        name = new UiTextBox(255, painter: painter);
        cancel = new("Abbrechen", Cancel);
        confirm = new("Oeffnen", Confirm) { Primary = true };
        // Reihenfolge = Tab-Reihenfolge.
        foreach (var item in new UiControl[] { up, list, name, cancel, confirm }) panel.Add(item);
        list.Activated = () => Activate(Selected);
        name.Submitted = Confirm;
    }

    /// <param name="save">true: Namensfeld und „Speichern“; ob eine vorhandene Datei ersetzt wird, fragt der Besitzer.</param>
    /// <param name="suggestedName">Im Speichermodus der vorgeschlagene Name, beim Oeffnen der vorausgewaehlte Eintrag (falls vorhanden).</param>
    /// <param name="extension">z. B. ".bmp"; null zeigt alle Dateien. Ordner erscheinen immer.</param>
    public void Open(string directory, bool save, string suggestedName, string? extension, Action<string> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        panel.Handle(new(InputEventType.Reset));
        this.save = save;
        this.extension = extension;
        this.chosen = chosen;
        this.directory = directory;
        title = save ? "Speichern unter" : extension == null ? "Datei oeffnen" : "Datei oeffnen (" + extension + ")";
        confirm.Label = save ? "Speichern" : "Oeffnen";
        name.SetText(save ? suggestedName : "");
        name.Enabled = save;
        entries = [];
        list.SetItems([]);
        error = "";
        IsOpen = true;
        panel.Focus(save ? name : list);
        if (save) name.SelectAll();
        ListAt(directory, save ? null : suggestedName);
        Layout(lastWidth, lastHeight);
    }

    public void Cancel()
    {
        IsOpen = false;
        chosen = null;
        request++;
        Loading = false;
        panel.Handle(new(InputEventType.Reset));
    }

    /// <summary>Solange IsOpen gilt, true fuer jedes Ereignis; nur Reset geht auch an den Besitzer (false).</summary>
    public bool Handle(InputEvent value)
    {
        if (!IsOpen) return false;
        if (value.Type == InputEventType.Reset)
        {
            panel.Handle(value);
            return false;
        }
        if (value.Type == InputEventType.KeyDown && value.KeyCode == (byte)PhysicalKey.Escape)
        {
            if (!value.IsRepeat) Cancel();
            return true;
        }
        if (value.Type == InputEventType.KeyDown && !value.IsRepeat && value.KeyCode == (byte)PhysicalKey.Backspace && panel.Focused == list)
        {
            Up();
            return true;
        }
        panel.Handle(value);
        if (!IsOpen) return true;
        // Im Speichermodus uebernimmt eine angewaehlte Datei ihren Namen ins Namensfeld.
        // Nur bei Klick oder Taste in der Liste, nicht schon beim Tab hinein: Ein getippter Name bleibt sonst nicht stehen.
        if (save && (value.Type == InputEventType.PointerDown || value.Type == InputEventType.KeyDown && value.KeyCode != (byte)PhysicalKey.Tab) &&
            panel.Focused == list &&
            Selected is { IsDirectory: false } entry) name.SetText(Path.GetFileName(entry.Path));
        Refresh();
        return true;
    }

    /// <summary>Holt Ergebnisse des FileJob ab (Besitzer, die selbst pollen, schaden nicht: Poll liefert jedes Ergebnis genau einmal).</summary>
    public void Update() => job.Poll();

    private FileEntry? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < entries.Length ? entries[list.SelectedIndex] : null;

    private void Up()
    {
        if (Loading) return;
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory));
        // An der Wurzel liefert GetDirectoryName null: Der Dialog bleibt, wo er ist.
        if (string.IsNullOrEmpty(parent)) return;
        ListAt(parent, Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)));
    }

    private void Activate(FileEntry? entry)
    {
        if (Loading || entry is not { } selected) return;
        if (selected.IsDirectory) { ListAt(selected.Path, null); return; }
        Choose(selected.Path);
    }

    private void Confirm()
    {
        if (Loading) return;
        if (!save) { Activate(Selected); return; }
        string value = name.Text.Trim();
        if (value.Length == 0) return;
        string target;
        try { target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value, directory)); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "Ungueltiger Name.";
            return;
        }
        string current = Path.TrimEndingDirectorySeparator(directory);
        if (string.Equals(target, current, files.PathComparison)) return;
        if (string.Equals(target, Path.GetDirectoryName(current), files.PathComparison)) { Up(); return; }
        // Ein Ordner dieses Namens: hinein wechseln statt ihn als Datei zu waehlen.
        foreach (var entry in entries)
            if (entry.IsDirectory && string.Equals(entry.Path, target, StringComparison.Ordinal)) { ListAt(entry.Path, null); return; }
        Choose(target);
    }

    private void Choose(string path)
    {
        var callback = chosen;
        // Erst schliessen, dann melden: Der Rueckruf darf eine Rueckfrage oeffnen oder einen Auftrag starten.
        Cancel();
        callback?.Invoke(path);
    }

    /// <summary>Listet target auf dem Worker; bei Fehler bleiben Ort und Liste unveraendert und der Fehler steht in der Karte.</summary>
    private void ListAt(string target, string? select)
    {
        int current = ++request;
        Loading = true;
        error = "";
        var started = job.Start("Dateidialog: auflisten", () => files.ListDirectory(target), listed =>
        {
            if (current != request) return;
            Loading = false;
            if (!listed.IsOK()) { error = listed.Status.Message; Refresh(); return; }
            Show(target, listed.Value!, select);
        }, failure =>
        {
            if (current != request) return;
            Loading = false;
            error = failure.Message;
            Refresh();
        });
        if (!started.IsOK() && current == request)
        {
            Loading = false;
            error = started.Message;
        }
        Refresh();
    }

    private void Show(string target, FileEntry[] found, string? select)
    {
        directory = target;
        // ListDirectory liefert Ordner zuerst; der Filter laesst Ordner immer stehen.
        var kept = extension == null ? found : Array.FindAll(found, entry => entry.IsDirectory ||
            entry.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        entries = kept;
        var names = new string[kept.Length];
        int selectIndex = -1;
        for (int index = 0; index < kept.Length; index++)
        {
            string entryName = Path.GetFileName(kept[index].Path);
            names[index] = kept[index].IsDirectory ? entryName + "/" : entryName;
            if (select != null && string.Equals(entryName, select, StringComparison.Ordinal)) selectIndex = index;
        }
        list.SetItems(names);
        if (selectIndex >= 0) list.Select(selectIndex);
        Refresh();
    }

    private void Refresh()
    {
        up.Enabled = !Loading;
        list.Enabled = true;
        confirm.Enabled = !Loading && (save ? name.Text.Trim().Length > 0 : Selected != null);
    }

    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (!IsOpen) return;
        Layout(width, height);
        Refresh();
        var previous = surface.Clip;
        surface.IntersectClip(x, y, width, height);
        try
        {
            // Wie UiConfirm: PixelSurface kann nicht abdunkeln, eine Flaeche deckt den Inhalt dahinter ab.
            surface.FillRectangle(x, y, width, height, UiPainter.Panel);
            var card = CardRect(width, height);
            Card = new(x + card.X, y + card.Y, card.Width, card.Height);
            UiPainter.RoundFrame(surface, x + card.X, y + card.Y, card.Width, card.Height, 12, 1, UiPainter.Border, UiPainter.Background);
            int textWidth = Math.Max(0, card.Width - 2 * Padding);
            painter.Text(surface, title, x + card.X + Padding, y + card.Y + Padding, textWidth, UiPainter.Accent);
            int pathWidth = Math.Max(0, up.Bounds.X - card.X - Padding - UiLayout.Gap);
            painter.Text(surface, directory, x + card.X + Padding, y + up.Bounds.Y + (up.Bounds.Height - painter.GlyphHeight) / 2, pathWidth);
            panel.Draw(surface, painter, x, y, active);
            string message = error.Length > 0 ? error : Loading ? "Lade ..." : entries.Length == 0 ? "Keine passenden Eintraege." : "";
            int messageTop = cancel.Bounds.Y + (cancel.Bounds.Height - painter.GlyphHeight) / 2;
            int messageWidth = Math.Max(0, cancel.Bounds.X - card.X - Padding - UiLayout.Gap);
            painter.Text(surface, message, x + card.X + Padding, y + messageTop, messageWidth, error.Length > 0 ? UiPainter.Danger : UiPainter.Secondary);
        }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
    }

    private static UiRect CardRect(int width, int height)
    {
        int cardWidth = Math.Max(0, Math.Min(640, width - 32));
        int cardHeight = Math.Max(0, Math.Min(440, height - 32));
        return new((width - cardWidth) / 2, Math.Max(0, (height - cardHeight) / 2), cardWidth, cardHeight);
    }

    private void Layout(int width, int height)
    {
        lastWidth = width;
        lastHeight = height;
        var card = CardRect(width, height);
        int inner = Math.Max(1, card.Width - 2 * Padding);
        int left = card.X + Padding;
        int top = card.Y + Padding + painter.GlyphHeight + UiLayout.Gap;
        int control = painter.GlyphHeight + 16;
        int upWidth = Math.Min(120, inner / 3);
        up.Bounds = new(left + inner - upWidth, top, upWidth, control);
        int bottom = card.Y + card.Height - Padding - control;
        int buttonWidth = Math.Min(160, (inner - UiLayout.Gap) / 2);
        cancel.Bounds = new(left + inner - 2 * buttonWidth - UiLayout.Gap, bottom, buttonWidth, control);
        confirm.Bounds = new(left + inner - buttonWidth, bottom, buttonWidth, control);
        int nameTop = save ? bottom - UiLayout.Gap - control : bottom;
        name.Bounds = save ? new(left, nameTop, inner, control) : new(0, 0, 0, 0);
        int listTop = top + control + UiLayout.Gap;
        list.Bounds = new(left, listTop, inner, Math.Max(control, nameTop - UiLayout.Gap - listTop));
    }
}
