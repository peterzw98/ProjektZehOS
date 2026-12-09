using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Virtual;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

/// <summary>Datei-Explorer im Stil von Dolphin/Windows 11: Verlauf, Orte, Detailspalten, Vorschau und einfache Dateiaktionen.</summary>
internal sealed partial class FileManagerApp : IApplication
{
    private const int MaximumHistory = 32;
    // Groessen werden je Eintrag einzeln abgefragt; grosse Ordner zeigen deshalb nur Namen.
    private const int MaximumSizedEntries = 256;
    private const string ReadOnlyMessage = "/proc, /sys und /dev sind nur lesbar.";
    private enum NameMode { None, NewFolder, Rename, NewFile }
    private enum Work { Load, Preview, Write }
    // Trash: Index des Papierkorbs, wenn der Ort sein Ordner ist (F4).
    private sealed record DirectoryView(string Location, FileEntry[] Entries, long[] Sizes, string Details, TrashEntry[]? Trash = null);
    private readonly FileService files;
    private readonly FileJob fileJob;
    private readonly Func<string, bool> edit;
    private readonly UiPainter painter;
    private readonly UiPanel panel = new();
    private readonly UiTextBox path;
    private readonly UiList places = new() { Framed = false, RowPadding = 12 };
    private readonly UiList list = new() { DoubleClick = true, RowPadding = 8 };
    private readonly UiTextBox preview;
    private readonly UiTextBox name;
    private readonly UiButton back;
    private readonly UiButton forward;
    private readonly UiButton up;
    private readonly UiButton open;
    private readonly UiButton editor;
    private readonly UiButton newFolder;
    private readonly UiButton rename;
    private readonly UiButton delete;
    private readonly string[] placePaths;
    // Orte, die Teilpakete anhaengen (etwa der Papierkorb); ihre Auswahl ruft LoadExtraPlace.
    private (string Label, string Id)[] extraPlaces = [];
    private readonly UiPopupMenu contextMenu;
    // Rueckfragen vor endgueltigem Loeschen (F4); bekommt vor allem anderen die Eingaben.
    private readonly UiConfirm confirm;
    // Strg und Umschalt aus KeyDown/KeyUp, fuer Tastenkuerzel und Umschalt+Entf; Reset loescht beides.
    private bool control;
    private bool shift;
    // Ursprung des Fensterinhalts beim letzten Zeichnen: Zeiger kommen relativ dazu, das Menue lebt in Bildschirmkoordinaten.
    private int originX;
    private int originY;
    private readonly List<string> history = [];
    private int historyIndex = -1;
    // Verlaufsstelle des laufenden oder vorgemerkten Ladens, damit zweimal Zurueck auch waehrenddessen zwei Schritte geht; sonst historyIndex.
    private int wantedIndex = -1;
    // Ort dazu: "Hoch" zaehlt ab hier, sonst ginge zweimal Hoch waehrend des Ladens nur eine Ebene.
    private string wantedLocation;
    // Stand des Pfadfelds beim Anfordern des Ladens; was seitdem getippt wurde, ueberschreibt das Ergebnis nicht.
    private int pathRevision;
    // Letzter angezeigter normaler Ort. FileService.CurrentDirectory gehoert dem Auftrag und kann nach einem Abbruch schon weiter sein.
    private string directory;
    // Art und Text des laufenden Auftrags; gelten nur, solange fileJob belegt ist.
    private Work running;
    private string runningText = "";
    // Genau eine vorgemerkte Aktion (#926): das letzte Navigationsziel oder ein Schreibauftrag, der auf eine Vorschau wartet.
    private (bool IsWrite, string Text, Action Start)? next;
    private bool previewWanted;
    // Ergebnis einer Schreibaktion; bleibt ueber das folgende Neuladen stehen.
    private string outcome = "";
    private bool redraw;
    private FileEntry[] entries = [];
    private long[] sizes = [];
    private string status = "";
    private string summary = "";
    private string? pendingDelete;
    private string? renameSource;
    private NameMode naming;
    private int listColumns;
    // Ort in /proc, /sys oder /dev; directory bleibt dabei der letzte normale Ort.
    private string? virtualLocation;
    private string header = "Name";
    private long now;
    private int width = 796;
    private int height = 526;

    public FileManagerApp(FileService files, UiPainter painter, Func<string, bool> edit, BackgroundTaskService? fileTasks = null)
    {
        this.files = files;
        directory = wantedLocation = files.CurrentDirectory;
        fileJob = new(files, fileTasks);
        this.painter = painter;
        this.edit = edit;
        contextMenu = new(painter);
        confirm = new(painter);
        path = new UiTextBox(1024, painter: painter);
        preview = new UiTextBox(FileService.MaximumTextLength, true, true, painter);
        name = new UiTextBox(255, painter: painter) { Enabled = false };
        back = new("<", () => Navigate(-1));
        forward = new(">", () => Navigate(1));
        up = new("^", () => LoadDirectory("..", true));
        open = new("Oeffnen", OpenSelected) { Primary = true };
        editor = new("Bearbeiten", EditSelected);
        newFolder = new("Ordner neu", () => BeginNaming(NameMode.NewFolder));
        rename = new("Umbenennen", () => BeginNaming(NameMode.Rename));
        delete = new("Loeschen", DeleteSelected);
        placePaths = [directory, "/data", "/proc", "/sys", "/dev"];
        BuildPlaces();
        places.Activated = () =>
        {
            int index = places.SelectedIndex;
            if (index >= 0 && index < placePaths.Length) LoadDirectory(placePaths[index], true);
            else if (index >= placePaths.Length && index - placePaths.Length < extraPlaces.Length) LoadExtraPlace(extraPlaces[index - placePaths.Length].Id);
        };
        path.Submitted = () => LoadDirectory(path.Text, true);
        name.Submitted = CommitName;
        list.Activated = OpenSelected;
        list.GetMilliseconds = () => now;
        foreach (var item in new UiControl[] { path, back, forward, up, open, editor, newFolder, rename, delete, places, list, preview, name })
            panel.Add(item);
        Layout(width, height);
    }

    public void Start() => LoadDirectory(directory, true);

    /// <summary>Esc bricht das Laden ab, statt den Desktop zu verlassen.</summary>
    public bool CapturesEscape => Busy || contextMenu.IsOpen || confirm.IsOpen;
    /// <summary>Ein eingetroffenes Ergebnis sofort zeigen statt erst mit dem naechsten Halbsekundenbild.</summary>
    public bool NeedsAnimation => redraw;
    // Eine Vorschau allein sperrt nichts: Sie weicht jeder anderen Aktion.
    private bool Busy => fileJob.IsBusy && (running != Work.Preview || next != null);

    public void Handle(InputEvent value)
    {
        TrackModifiers(value);
        if (confirm.Handle(value)) { redraw = true; return; }
        // Ein offenes Menue bekommt alles, auch Esc (CapturesEscape); Reset geht danach zusaetzlich an die Steuerelemente.
        if (value.Type != InputEventType.Reset && HandleMenu(value)) return;
        if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Right)
        {
            // Vor dem Panel: Es reicht Rechtsklicks sonst an das Steuerelement mit Fokus (etwa das Pfadfeld) weiter.
            if (OpenContextMenu(value)) return;
        }
        if (value.Type == InputEventType.KeyDown && !value.IsTextKey)
        {
            if (HandleShortcut(value, control, shift)) return;
            switch ((PhysicalKey)value.KeyCode)
            {
                case PhysicalKey.Escape when Busy: Abort(); return;
                case PhysicalKey.F5: if (!Busy) LoadDirectory(Location, false); return;
                case PhysicalKey.F2 when naming == NameMode.None && panel.Focused == list: BeginNaming(NameMode.Rename); return;
                // Nur neue Tastendruecke: Eine in einem Textfeld gehaltene Taste wirkt sonst auf die Liste, sobald ein Auftrag den Fokus dorthin
                // gibt, und gehaltenes Entf bestaetigte seine eigene Rueckfrage.
                case PhysicalKey.Delete or PhysicalKey.Backspace when value.IsRepeat && panel.Focused == list: return;
                case PhysicalKey.Delete when naming == NameMode.None && panel.Focused == list: DeleteSelected(); return;
                case PhysicalKey.Backspace when panel.Focused == list: LoadDirectory("..", true); return;
                case PhysicalKey.Escape when naming != NameMode.None: EndNaming("Abgebrochen."); return;
            }
        }
        int previous = list.SelectedIndex;
        panel.Handle(value);
        if (list.SelectedIndex == previous) return;
        // Eine geaenderte Auswahl hebt Loeschrueckfrage und offene Namenseingabe auf; Esc erreicht die App im Desktop nicht.
        pendingDelete = null;
        if (naming != NameMode.None) EndNaming("Abgebrochen.");
        ShowPreview();
    }

    private void TrackModifiers(InputEvent value)
    {
        if (value.Type == InputEventType.Reset) { control = shift = false; contextMenu.Close(); redraw = true; return; }
        if (value.Type is not (InputEventType.KeyDown or InputEventType.KeyUp)) return;
        bool down = value.Type == InputEventType.KeyDown;
        if (value.KeyCode == (byte)PhysicalKey.Control) control = down;
        else if (value.KeyCode is (byte)PhysicalKey.LeftShift or (byte)PhysicalKey.RightShift) shift = down;
    }

    // Zeiger kommen relativ zum Fensterinhalt, UiPopupMenu rechnet in Bildschirmkoordinaten (Ursprung aus dem letzten Draw).
    private bool HandleMenu(InputEvent value)
    {
        if (!contextMenu.IsOpen) return false;
        if (value.Type is InputEventType.PointerDown or InputEventType.PointerMove or InputEventType.PointerUp)
            value = value with { X = value.X + originX, Y = value.Y + originY };
        contextMenu.Handle(value);
        redraw = true;
        return true;
    }

    private bool OpenContextMenu(InputEvent value)
    {
        if (!list.Bounds.Contains(value.X, value.Y)) return false;
        int index = list.IndexAt(value.X, value.Y);
        int previous = list.SelectedIndex;
        // Ein Rechtsklick auf freie Flaeche hebt die Auswahl auf, damit das Menue keine Aktion auf einen anderen Eintrag bezieht.
        list.Select(index);
        panel.Focus(list);
        if (list.SelectedIndex != previous)
        {
            pendingDelete = null;
            if (naming != NameMode.None) EndNaming("Abgebrochen.");
            ShowPreview();
        }
        var items = ContextItems();
        MenuLabels = Array.ConvertAll(items, item => item.Label);
        var content = new UiRect(originX, originY, width, height);
        contextMenu.Open(items, value.X + originX, value.Y + originY, content);
        redraw = true;
        return true;
    }

    // Dieselben Sperren wie RefreshActions: Was dort ausgegraut waere, fehlt im Menue.
    private (string Label, Action Run)[] ContextItems()
    {
        var items = new List<(string Label, Action Run)>();
        bool writable = virtualLocation == null && !Busy;
        if (Selected != null)
        {
            items.Add(("Oeffnen", OpenSelected));
            if (virtualLocation == null) items.Add(("Bearbeiten", EditSelected));
            if (writable)
            {
                items.Add(("Umbenennen", () => BeginNaming(NameMode.Rename)));
                items.Add(("Loeschen", DeleteSelected));
            }
        }
        if (writable) items.Add(("Ordner neu", () => BeginNaming(NameMode.NewFolder)));
        if (writable) items.Add(("Neue Datei", () => BeginNaming(NameMode.NewFile)));
        items.Add(("Aktualisieren", () => { if (!Busy) LoadDirectory(Location, false); }));
        MoreContextItems(items);
        TrashContextItems(items);
        return [.. items];
    }

    private void BuildPlaces()
    {
        extraPlaces = ExtraPlaces();
        var labels = new string[placePaths.Length + extraPlaces.Length];
        string[] fixedLabels = ["Persoenlich", "Laufwerk", "System (/proc)", "System (/sys)", "Geraete (/dev)"];
        Array.Copy(fixedLabels, labels, fixedLabels.Length);
        for (int index = 0; index < extraPlaces.Length; index++) labels[placePaths.Length + index] = extraPlaces[index].Label;
        places.SetItems(labels);
        var icons = new AppIcon[labels.Length];
        Array.Fill(icons, AppIcon.Files);
        places.Icons = icons;
    }

    public void Update(long milliseconds)
    {
        now = milliseconds;
        if (imageRetryAt != 0 && now >= imageRetryAt) redraw = true;
        if (!fileJob.IsBusy) return;
        bool delivered = fileJob.Poll();
        // Laeuft noch, oder der Rueckruf hat schon den naechsten Auftrag gestartet.
        if (fileJob.IsBusy) { redraw |= delivered; return; }
        redraw = true;
        var pending = next;
        next = null;
        // Verfallen (Kontowechsel): Vorgemerktes stammt ebenfalls vom alten Konto.
        if (!delivered) { previewWanted = false; outcome = ""; }
        else if (pending != null) pending.Value.Start();
        else if (previewWanted) ShowPreview();
        RefreshActions();
    }

    public void Resize(int newWidth, int newHeight)
    {
        contextMenu.Close();
        Layout(newWidth, newHeight);
    }

    private void Navigate(int direction)
    {
        int target = wantedIndex + direction;
        if (target >= 0 && target < history.Count) LoadDirectory(history[target], false, target);
    }

    /// <summary>Angezeigter Ort (virtuell oder normal), Statuszeile und Vorschau, fuer Tests.</summary>
    internal string Location => virtualLocation ?? directory;
    internal string Status => !Busy ? status : next?.Text ?? runningText;
    internal string PreviewText => preview.Text;
    internal string? SelectedPath => Selected?.Path;
    internal bool IsMenuOpen => contextMenu.IsOpen;
    internal bool ConfirmOpen => confirm.IsOpen;
    /// <summary>Beschriftungen des zuletzt geoeffneten Kontextmenues, fuer Tests.</summary>
    internal string[] MenuLabels { get; private set; } = [];
    /// <summary>Umriss des offenen Kontextmenues (nach Klemmung), fuer Tests.</summary>
    internal UiRect MenuBounds => contextMenu.Bounds;

    /// <param name="index">Stelle im Verlauf, zu der Zurueck/Vor fuehrt; sonst die angezeigte.</param>
    internal void LoadDirectory(string destination, bool remember, int index = -1)
    {
        // Die Rueckfrage verschwindet mit der Statuszeile, also gilt sie auch nach einem Abbruch nicht mehr.
        pendingDelete = null;
        pathRevision = path.Revision;
        int place = index >= 0 ? index : historyIndex;
        string origin = destination == ".." ? wantedLocation : Location;
        // Hostpfade wie C:\... (Windows-Tests) sind nie virtuell und verlassen den Baum direkt.
        bool rooted = Path.IsPathRooted(destination);
        if ((virtualLocation != null || !string.IsNullOrWhiteSpace(destination)) && (!rooted || destination.StartsWith('/')))
        {
            string target = VirtualTree.Normalize(destination, origin);
            if (VirtualTree.IsVirtualPath(target))
            {
                Request(false, $"Lade {target} ...", () => LoadVirtual(target, remember, place), place, target);
                return;
            }
        }
        // Relativ aus einem Baum heraus (etwa "Hoch" an /proc): zurueck zum letzten normalen Ort. Sonst schon jetzt aufloesen, weil das
        // Arbeitsverzeichnis des Dienstes bis zum Start ein anderes sein kann; die leere Eingabe meldet der Dienst.
        if (!rooted) destination = VirtualTree.IsVirtualPath(origin) ? directory : string.IsNullOrWhiteSpace(destination) ? "" : Path.GetFullPath(destination, origin);
        string text = $"Lade {destination} ... (Esc bricht ab)";
        var trash = CurrentTrash;
        Request(false, text, () => Run(Work.Load, text, () => FetchTrash(trash, destination) ?? Fetch(destination), view =>
        {
            // Ist schon das naechste Ziel vorgemerkt, gewinnt es; diese Ansicht erscheint nicht mehr.
            if (next != null) return;
            if (view.IsOK()) Apply(view.Value!, false, remember, place);
            else LoadFailed(view.Status);
        }, LoadFailed), place, destination.Length == 0 ? origin : destination);
    }

    /// <summary>Startet sofort oder merkt die Aktion hinter dem laufenden Auftrag vor; ein neues Ziel ersetzt das vorgemerkte.</summary>
    private void Request(bool isWrite, string text, Action start, int place, string location)
    {
        // Ein vorgemerktes Schreiben wurde schon bestaetigt und darf nicht durch einen Ordnerwechsel verschwinden.
        if (next is { IsWrite: true }) return;
        wantedIndex = place;
        wantedLocation = location;
        if (fileJob.IsBusy)
        {
            next = (isWrite, text, start);
            StopReading();
        }
        else start();
        RefreshActions();
    }

    private void StopReading()
    {
        if (running == Work.Write) return;
        // Scheitert die Aktion, die die Vorschau verdraengt, wird sie nachgeholt.
        if (running == Work.Preview) previewWanted = true;
        fileJob.Cancel();
    }

    /// <summary>Esc: Vorgemerktes verfaellt, Lesen endet; begonnenes Schreiben laeuft zu Ende.</summary>
    private void Abort()
    {
        next = null;
        wantedLocation = Location;
        status = "Abgebrochen.";
        if (running == Work.Load) runningText = "Wird abgebrochen ...";
        StopReading();
        RefreshActions();
    }

    private void Run<T>(Work kind, string text, Func<T> work, Action<T> done, Action<ResultErr> failed)
    {
        running = kind;
        runningText = text;
        var started = fileJob.Start("Dateimanager", work, done, failed);
        if (!started.IsOK()) failed(started);
        RefreshActions();
    }

    private void RefreshActions()
    {
        if (!Busy)
        {
            wantedIndex = historyIndex;
            wantedLocation = Location;
        }
        back.Enabled = wantedIndex > 0;
        forward.Enabled = wantedIndex < history.Count - 1;
        editor.Enabled = virtualLocation == null;
        newFolder.Enabled = rename.Enabled = delete.Enabled = virtualLocation == null && !Busy;
        if (trashed != null) newFolder.Enabled = rename.Enabled = false;
    }

    /// <summary>Laeuft auf dem Worker und fasst deshalb ausser dem Dateidienst nichts an.</summary>
    private ResultObject<DirectoryView> Fetch(string destination)
    {
        var changed = files.ChangeDirectory(destination);
        if (!changed.IsOK()) return ResultObjectFactory.CreateFailure<DirectoryView>(changed);
        var listed = files.ListDirectory(".");
        if (!listed.IsOK()) return ResultObjectFactory.CreateFailure<DirectoryView>(listed.Status);
        var found = listed.Value!;
        var lengths = new long[found.Length];
        for (int index = 0; index < found.Length; index++)
        {
            lengths[index] = -1;
            if (found[index].IsDirectory || found.Length > MaximumSizedEntries) continue;
            var size = files.GetFileSize(found[index].Path);
            if (size.IsOK()) lengths[index] = size.Value;
        }
        return ResultObjectFactory.CreateSuccess(new DirectoryView(files.CurrentDirectory, found, lengths, FreeSpace()));
    }

    /// <summary>Virtueller Ort ohne Plattenzugriff, deshalb direkt: keine Groessen (Snapshots melden 0), alle Schreibaktionen aus.</summary>
    private void LoadVirtual(string target, bool remember, int place)
    {
        var listed = files.ListVirtual(target);
        if (!listed.IsOK()) { LoadFailed(listed.Status); return; }
        var lengths = new long[listed.Value!.Length];
        Array.Fill(lengths, -1);
        Apply(new(target, listed.Value, lengths, " | nur lesbar"), true, remember, place);
    }

    private void LoadFailed(ResultErr error)
    {
        if (next != null) return;
        selectAfterLoad = null;
        status = (outcome + " " + Describe(error)).Trim();
        outcome = "";
    }

    private static string Describe(ResultErr error) => ReferenceEquals(error, FileJob.Cancelled) ? "Abgebrochen." : error.Message;

    private void Apply(DirectoryView view, bool isVirtual, bool remember, int place)
    {
        // Ein Ordnerwechsel beendet jede offene Namenseingabe, sonst landete Umbenennen ungefragt im neuen Ordner.
        if (naming != NameMode.None) EndNaming("");
        // Neu geladen: Die Auswahl bleibt, auch eine waehrend des Auftrags getroffene; sonst traefe Entf oder Enter den ersten Eintrag.
        string? selected = string.Equals(Location, view.Location, StringComparison.Ordinal) ? Selected?.Path : null;
        if (selectAfterLoad != null) { selected = selectAfterLoad; selectAfterLoad = null; }
        virtualLocation = isVirtual ? view.Location : null;
        trashed = view.Trash;
        if (!isVirtual) directory = view.Location;
        historyIndex = place;
        if (remember && (historyIndex < 0 || !string.Equals(history[historyIndex], view.Location, StringComparison.Ordinal)))
        {
            history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
            history.Add(view.Location);
            if (history.Count > MaximumHistory) history.RemoveAt(0);
            historyIndex = history.Count - 1;
        }
        if (path.Revision == pathRevision) path.SetText(view.Location);
        entries = view.Entries;
        sizes = view.Sizes;
        OrderEntries(ref entries, ref sizes);
        int folders = Array.FindAll(entries, entry => entry.IsDirectory).Length;
        pendingDelete = null;
        listColumns = -1;
        RefreshLabels();
        list.Select(Math.Max(Array.FindIndex(entries, entry => string.Equals(entry.Path, selected, StringComparison.Ordinal)), entries.Length == 0 ? -1 : 0));
        summary = $"{folders} Ordner, {entries.Length - folders} Dateien" + view.Details;
        status = outcome;
        outcome = "";
        RefreshActions();
        ShowPreview();
    }

    private string FreeSpace()
    {
        var space = files.GetDiskSpace(".");
        return space.IsOK() ? $" | frei: {FormatSize(space.Value.AvailableBytes)}" : "";
    }

    // Feste Kultur, damit Host und Kernel dieselbe Darstellung liefern.
    internal static string FormatSize(long bytes) => bytes switch
    {
        < 0 => "",
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):0.#} GB")
    };

    // Detailspalten als feste Zeichenbreiten, damit die vorhandene Bitmapschrift sauber ausgerichtet bleibt.
    private void RefreshLabels()
    {
        int columns = Math.Max(12, (list.Bounds.Width - 52) / painter.GlyphWidth);
        if (columns == listColumns) return;
        listColumns = columns;
        header = trashed != null ? Columns("Name, alter Ordner", "Geloescht", "", columns) : Columns("Name", "Groesse", "Typ", columns);
        var labels = new string[entries.Length];
        for (int index = 0; index < entries.Length; index++) labels[index] = trashed != null ? TrashRow(entries[index], columns) : Row(entries[index], sizes[index], columns);
        int selected = list.SelectedIndex;
        list.SetItems(labels);
        var icons = new AppIcon[entries.Length];
        for (int index = 0; index < entries.Length; index++) icons[index] = entries[index].IsDirectory ? AppIcon.Files : AppIcon.Editor;
        list.Icons = icons;
        if (selected < entries.Length) list.Select(selected);
    }

    internal static string Row(FileEntry entry, long size, int columns)
    {
        string title = Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Path));
        string kind = entry.IsDirectory ? "Ordner" : Path.GetExtension(title).TrimStart('.').ToUpperInvariant();
        if (kind.Length == 0) kind = "Datei";
        return Columns(title, FormatSize(size), kind, columns);
    }

    // Kopfzeile und Eintraege teilen dieselbe Aufteilung: Name links, Groesse rechtsbuendig, Typ hoechstens sechs Zeichen.
    private static string Columns(string title, string size, string kind, int columns)
    {
        if (kind.Length > 6) kind = kind[..6];
        string detail = $"{size,9} {kind,-6}";
        int nameColumns = columns - detail.Length - 1;
        if (nameColumns < 4) return title;
        if (title.Length > nameColumns) title = title[..(nameColumns - 1)] + "~";
        return title.PadRight(nameColumns) + " " + detail;
    }

    private FileEntry? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < entries.Length ? entries[list.SelectedIndex] : null;

    private void ShowPreview()
    {
        ClearPreviewImage();
        preview.SetText("");
        previewWanted = false;
        // Ohne sichtbare Vorschau keine Plattenarbeit in der gemeinsamen Ereignisschleife.
        if (!preview.Enabled || Selected is not { IsDirectory: false } entry) return;
        if (TryShowImage(entry)) return;
        if (sizes[list.SelectedIndex] > FileService.MaximumTextLength) return;
        // Geraete haben keinen Vorschauinhalt; /dev/zero wuerde je Auswahl 64 KiB lesen und mit dem Grenzfehler enden.
        if (virtualLocation != null && VirtualTree.Find(entry.Path)?.Kind == VirtualKind.CharacterDevice) return;
        if (fileJob.IsBusy)
        {
            // Nur die letzte Auswahl zaehlt; Laden und Schreiben haben Vorrang.
            previewWanted = true;
            if (running == Work.Preview) fileJob.Cancel();
            return;
        }
        if (virtualLocation != null) Show(files.ReadTextOrVirtual(entry.Path));
        else Run(Work.Preview, "", () => files.ReadTextOrVirtual(entry.Path), Show, _ => { });

        void Show(ResultObject<string> result)
        {
            if (!result.IsOK() || !string.Equals(Selected?.Path, entry.Path, StringComparison.Ordinal)) return;
            preview.SetText(result.Value!.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
        }
    }

    /// <summary>Anlegen, Umbenennen, Loeschen: danach neu laden, ausser es ist schon ein anderes Ziel vorgemerkt.</summary>
    private void Write(string text, string success, Func<ResultErr> work)
    {
        Request(true, text, () => Run(Work.Write, text, work, Finish, Finish), historyIndex, Location);

        void Finish(ResultErr result)
        {
            if (result.IsOK() && naming != NameMode.None) EndNaming("");
            outcome = result.IsOK() ? success : Describe(result);
            if (next != null) return;
            if (result.IsOK())
            {
                LoadDirectory(directory, false);
                // Der Ort bleibt gleich; ein waehrend des Schreibens getippter Pfad bleibt deshalb immer stehen.
                pathRevision = -1;
                return;
            }
            status = outcome;
            outcome = "";
        }
    }

    private void OpenSelected()
    {
        if (Selected is not { } entry) { status = "Kein Eintrag ausgewaehlt."; return; }
        if (entry.IsDirectory) { LoadDirectory(entry.Path, true); return; }
        if (!edit(entry.Path)) status = "Kein weiteres Fenster moeglich.";
    }

    private void EditSelected()
    {
        if (virtualLocation != null) { status = ReadOnlyMessage; return; }
        if (Selected is not { IsDirectory: false } entry) { status = "Eine Textdatei auswaehlen."; return; }
        if (!edit(entry.Path)) status = "Kein weiteres Fenster moeglich.";
    }

    private void BeginNaming(NameMode mode)
    {
        if (virtualLocation != null) { status = ReadOnlyMessage; return; }
        if (trashed != null) { status = "Im Papierkorb nur Wiederherstellen oder Loeschen (Rechtsklick)."; return; }
        if (Busy) return;
        // Die Namenseingabe ueberschreibt die Loeschrueckfrage in der Statuszeile, also gilt diese nicht mehr.
        pendingDelete = null;
        // Ein zweiter Klick auf dieselbe Schaltflaeche bricht ab.
        if (naming == mode) { EndNaming("Abgebrochen."); panel.Focus(list); return; }
        if (mode == NameMode.Rename && Selected is not { IsDirectory: false }) { status = "Eine Datei zum Umbenennen auswaehlen."; return; }
        renameSource = mode == NameMode.Rename ? Selected!.Value.Path : null;
        naming = mode;
        name.Enabled = true;
        name.SetText(renameSource != null ? Path.GetFileName(renameSource) : mode == NameMode.NewFile ? "Neue Datei.txt" : "Neuer Ordner");
        name.SelectAll();
        panel.Focus(name);
        status = mode == NameMode.Rename ? "Neuer Name, Enter uebernimmt, erneuter Klick bricht ab."
            : mode == NameMode.NewFile ? "Dateiname, Enter legt an, erneuter Klick bricht ab." : "Ordnername, Enter legt an, erneuter Klick bricht ab.";
        Layout(width, height);
    }

    private void EndNaming(string message)
    {
        naming = NameMode.None;
        renameSource = null;
        name.Enabled = false;
        // Das Ende kann von einem Auftrag kommen, waehrend der Benutzer schon im Pfadfeld tippt.
        if (panel.Focused == name) panel.Focus(list);
        Layout(width, height);
        status = message;
    }

    private void CommitName()
    {
        if (Busy) return;
        string value = name.Text.Trim();
        if (value.Length == 0 || value.IndexOfAny(['/', '\\']) >= 0) { status = "Ungueltiger Name."; return; }
        string target = Path.Combine(directory, value);
        string? source = renameSource;
        if (naming == NameMode.NewFile) CommitNewFile(target);
        else if (source == null) Write("Lege Ordner an ...", "Ordner angelegt: " + value, () => files.CreateDirectory(target));
        else Write("Benenne um ...", "Umbenannt in " + value, () => files.MoveFile(source, target));
    }

    // Zweistufig statt Dialogfenster: der erste Klick fragt nach, erst der zweite loescht denselben Eintrag.
    private void DeleteSelected()
    {
        if (virtualLocation != null) { status = ReadOnlyMessage; return; }
        if (Busy) return;
        if (Selected is not { } entry) { status = "Kein Eintrag ausgewaehlt."; return; }
        if (TryDeleteToTrash(entry, shift) || TryDeleteTree(entry)) return;
        if (!string.Equals(pendingDelete, entry.Path, StringComparison.Ordinal))
        {
            pendingDelete = entry.Path;
            status = $"\"{Path.GetFileName(entry.Path)}\" wirklich loeschen? Erneut Loeschen waehlen.";
            return;
        }
        pendingDelete = null;
        string title = Path.GetFileName(entry.Path);
        Write($"Loesche {title} ...", "Geloescht: " + title, () => entry.IsDirectory ? files.DeleteDirectory(entry.Path) : files.DeleteFile(entry.Path));
    }

    public void Draw(PixelSurface surface, int x, int y, int drawWidth, int drawHeight, bool active)
    {
        redraw = false;
        // Wandert der Inhalt (Fenster verschoben) oder aendert sich die Groesse, passt das offene Menue nicht mehr.
        if (contextMenu.IsOpen && (x != originX || y != originY || drawWidth != width || drawHeight != height)) contextMenu.Close();
        originX = x;
        originY = y;
        Layout(drawWidth, drawHeight);
        RefreshLabels();
        surface.FillRectangle(x, y, drawWidth, drawHeight, UiPainter.Background);
        int body = UiLayout.ToolbarHeight * 2 + 24;
        // Seitenleiste wie in Dolphin: eigene Flaeche mit Ueberschrift.
        surface.FillRectangle(x, y + body, places.Bounds.Width + 12, drawHeight - body, UiPainter.Panel);
        painter.Text(surface, "Orte", x + 12, y + body + 4, places.Bounds.Width, UiPainter.Secondary);
        painter.Text(surface, header, x + list.Bounds.X + 44, y + body + 4, list.Bounds.Width - 52, UiPainter.Secondary);
        panel.Draw(surface, painter, x, y, active);
        if (preview.Enabled) DrawPreviewImage(surface, new(x + preview.Bounds.X, y + preview.Bounds.Y, preview.Bounds.Width, preview.Bounds.Height));
        int statusTop = y + drawHeight - painter.GlyphHeight - 8;
        surface.FillRectangle(x, statusTop - 6, drawWidth, painter.GlyphHeight + 14, UiPainter.Panel);
        string line = Status.Length > 0 ? Status : summary;
        painter.Text(surface, line, x + 12, statusTop, drawWidth - 24, pendingDelete != null ? UiPainter.Danger : UiPainter.Secondary);
        // Zuletzt, damit das Menue ueber allem liegt; es bleibt im Fensterinhalt (FE8).
        var previous = surface.Clip;
        surface.IntersectClip(x, y, drawWidth, drawHeight);
        try { contextMenu.Draw(surface); }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
        confirm.Draw(surface, x, y, drawWidth, drawHeight, active);
    }

    private void Layout(int newWidth, int newHeight)
    {
        width = newWidth;
        height = newHeight;
        int bar = UiLayout.ToolbarHeight;
        back.Bounds = new(8, 8, bar, bar);
        forward.Bounds = new(8 + bar + 6, 8, bar, bar);
        up.Bounds = new(8 + 2 * (bar + 6), 8, bar, bar);
        int pathLeft = 8 + 3 * (bar + 6) + 4;
        path.Bounds = new(pathLeft, 8, Math.Max(1, width - pathLeft - 8), bar);
        UiLayout.Row(8, 16 + bar, width - 16, open, editor, newFolder, rename, delete);
        int body = 2 * bar + 24;
        int header = painter.GlyphHeight + 8;
        int status = painter.GlyphHeight + 16;
        int naming = this.naming == NameMode.None ? 0 : bar + 8;
        int bodyHeight = Math.Max(48, height - body - header - status - naming - 8);
        int side = Math.Clamp(14 * painter.GlyphWidth + 44, 120, Math.Max(120, width / 4));
        places.Bounds = new(4, body + header, side, bodyHeight);
        int content = side + 20;
        // Die Vorschau erst bei breiten Fenstern, damit Dateinamen in der Gastschrift lesbar bleiben.
        int previewWidth = width >= 1400 ? (width - content) * 2 / 5 : 0;
        list.Bounds = new(content, body + header, Math.Max(48, width - content - previewWidth - (previewWidth > 0 ? 16 : 8)), bodyHeight);
        preview.Bounds = previewWidth > 0 ? new(width - previewWidth - 8, body + header, previewWidth, bodyHeight) : default;
        bool previewShown = preview.Enabled;
        preview.Enabled = previewWidth > 0;
        if (preview.Enabled != previewShown) ShowPreview();
        name.Bounds = this.naming != NameMode.None ? new(content, body + header + bodyHeight + 8, width - content - 8, bar) : default;
    }

    public void Close()
    {
        next = null;
        fileJob.Close();
        panel.Handle(new(InputEventType.Reset));
        contextMenu.Close();
        confirm.Cancel();
        trashed = null;
        entries = [];
        sizes = [];
        list.SetItems([]);
        preview.SetText("");
        path.SetText("");
        history.Clear();
    }
}
