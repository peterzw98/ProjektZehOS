using System;
using System.Collections.Generic;
using ProjektZeh.Apps;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Apps.Packages;
using ProjektZeh.Apps.Pong;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Apps.TaskManager;
using ProjektZeh.Apps.Terminal;
using ProjektZeh.Apps.TextEditor;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;
using ProjektZeh.Storage.Virtual;
using ProjektZeh.SystemServices;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

// Teildateien Desktop.*.cs fuellen die Einhaengepunkte der Gruppe D (Bedienbarkeit D0); nur D0 aendert diese Datei.
internal sealed partial class Desktop
{
    public const int MaximumWindows = 8;
    public const int BarHeight = 56;
    // Taskleiste wie Windows 11: Start, angeheftete und offene Apps als gleich breite Symbolfelder.
    private const int Slot = 48;
    private const int PagerSlot = 20;
    private static readonly string[] DefaultShortcuts = ["Terminal", "Dateien", "Texteditor", "Einstellungen"];
    /// <summary>Angeheftete Apps ohne gespeicherte Wahl (S10).</summary>
    internal static readonly string[] DefaultPins = ["Dateien", "Terminal", "Einstellungen"];
    /// <summary>Unter dieser Breite zeigt die Leiste hoechstens <see cref="NarrowPins"/> Starter, damit acht Fenster links der Arbeitsflaechen bleiben.</summary>
    internal const int NarrowPinsWidth = 1024;
    internal const int NarrowPins = 3;
    private readonly byte[] font;
    private readonly int glyphWidth;
    private readonly int glyphHeight;
    private readonly Func<ShellService> createShell;
    private readonly Func<FileService> createFiles;
    private readonly BackgroundTaskService? fileTasks;
    private readonly ProjektZeh.Audio.AudioService? audio;
    private readonly DisplaySettings? display;
    private readonly TaskManagerSection[] systemSections;
    private readonly UiPainter painter;
    private readonly UiPanel menu = new();
    private readonly UiTextBox search;
    private readonly UiTileGrid appList = new();
    private readonly UiTileGrid desktopIcons = new() { ColumnMajor = true, Transparent = true };
    private readonly List<ApplicationEntry> shortcuts = [];
    private readonly List<Window> tasks = [];
    private readonly UiButton power;
    private readonly (string Label, Action Run)[] powerItems;
    // Kleines Auswahlmenue ueber dem Startmenue: Ein/Aus-Aktionen oder Kontextmenue einer Kachel.
    private readonly UiPopupMenu popup;
    private readonly List<ApplicationEntry> matches = [];
    private readonly ApplicationEntry[] applications;
    // Angeheftete Starter (S10): aus Preferences.Settings.Pins, neu gebaut bei anderer Revision, anderen Paket-Apps oder Breitenwechsel.
    private ApplicationEntry[] pinned = [];
    private DesktopPreferences? pinnedSource;
    private int pinnedRevision = -1;
    private ApplicationEntry[]? pinnedExternal;
    private bool pinnedNarrow;
    private readonly Func<ExternalApplication[]>? listExternal;
    private ApplicationEntry[] external = [];
    private int width;
    private int height;
    private UiRect menuBounds;
    public const int PointerWidth = 9;
    public const int PointerHeight = 16;
    private int[] wallpaper = [];
    private int[] scene = [];
    private PixelSurface? sceneSurface;
    private bool sceneDirty = true;
    private int pointerLeft;
    private int pointerTop;
    private int wallpaperRevision = -1;
    private long now;
    private long clockNextRead = long.MinValue;
    private string clock = "";
    private string longDate = "";
    private string menuStatus = "";
    private readonly DesktopSession? session;
    // Dienste der Einstellungsseiten vom Kernel (Bedienbarkeit S0); null im Installer und in Tests ohne Kernel.
    private readonly SettingsServices? settings;
    private readonly LoginScreen? login;
    /// <summary>Einstellungen des Anmeldebildschirms (fuer die Einstellungsseite); null ohne Sitzung.</summary>
    public LoginPreferences? LoginPreferences { get; }
    // Bedienbarkeit D: Meldungen, Tooltip und Einfuehrung; der Zeiger fuer den Tooltip kommt nur ueber PointerMove.
    private readonly DesktopNotices notices;
    private readonly DesktopTooltip tooltip;

    /// <summary>Fuer Tests: der Tooltip der Taskleiste.</summary>
    internal DesktopTooltip Tooltip => tooltip;
    private readonly Func<int, int, string?> labelAt;
    private readonly bool introduce;
    private int hoverX = -1, hoverY = -1;
    private bool wallpaperIsLogin;
    private int generation;
    private int sequence;
    private bool menuOpen;
    private bool alt;
    private bool control;
    private bool leftShift;
    private bool rightShift;
    private readonly Func<NetworkStatus>? getNetwork;
    private readonly Func<DateTime> getUtcNow;
    private NetworkStatus networkStatus;
    private string? networkAddress;
    private long networkSample = -1;
    private bool networkFlyoutOpen;
    // AUD-7: Lautstaerkefeld ueber dem Lautsprechersymbol; Wert wirkt sofort, gespeichert wird nach der Geste.
    private readonly DeferredSave? deferredSave;
    private int preferenceSaves;
    private bool volumeOpen, volumeDirty, volumeSyncing;
    private readonly UiSlider volumeSlider = new();
    private readonly UiButton volumeMute;
    public WindowManager Windows { get; }
    public DesktopMetrics Metrics { get; } = new();
    public SystemMetrics System { get; } = new();
    public DesktopPreferences Preferences { get; private set; }
    private bool restoreDisplay = true;
    // Gesperrt zeigt nur das Anmeldebild Bewegung (Muenzwurf); die Fenster sind dann geschlossen.
    public bool NeedsAnimation => IsLocked ? login!.NeedsAnimation : !menuOpen && Windows.ActiveWindow?.Application.NeedsAnimation == true;
    internal LoginScreen? Login => login;

    private sealed record ApplicationEntry(string Name, AppIcon Icon, Func<bool> Launch);

    public Desktop(int width, int height, byte[] font, int glyphWidth, int glyphHeight,
        Func<ShellService> createShell, Func<FileService> createFiles,
        DisplaySettings? display = null, TaskManagerSection[]? systemSections = null, DesktopSession? session = null,
        Func<ExternalApplication[]>? listExternal = null, Func<NetworkStatus>? getNetwork = null,
        Func<DateTime>? getUtcNow = null, BackgroundTaskService? fileTasks = null,
        ProjektZeh.Audio.AudioService? audio = null, SettingsServices? settings = null, bool introduce = false,
        DeferredSave? deferredSave = null)
    {
        this.deferredSave = deferredSave;
        this.introduce = introduce;
        this.settings = settings;
        this.fileTasks = fileTasks;
        volumeMute = new("Stumm", ToggleVolumeMute);
        this.audio = audio;
        this.getUtcNow = getUtcNow ?? (() => ProjektZeh.SystemServices.SystemClock.UtcNow);
        this.getNetwork = getNetwork;
        this.listExternal = listExternal;
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 640);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 400 + BarHeight);
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(createShell);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(glyphWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(glyphHeight);
        this.width = width;
        this.height = height;
        this.font = font;
        this.glyphWidth = glyphWidth;
        this.glyphHeight = glyphHeight;
        this.createShell = createShell;
        ArgumentNullException.ThrowIfNull(createFiles);
        this.createFiles = createFiles;
        this.display = display;
        this.systemSections = systemSections ?? [];
        Preferences = new DesktopPreferences(createFiles(), deferredSave);
        volumeSlider.Changed = value => { if (!volumeSyncing) { audio?.Apply(value, Preferences.Settings.Muted); volumeDirty = true; } };
        ApplySavedVolume();
        painter = new(font, glyphWidth, glyphHeight);
        popup = new(painter);
        notices = new(painter, this.getUtcNow);
        tooltip = new(painter);
        // Einmal gebunden, damit Update je Bild keinen Delegaten anlegt.
        labelAt = LabelAt;
        Windows = new WindowManager(width, height - BarHeight, height);
        applications =
        [
            new("Terminal", AppIcon.Terminal, OpenTerminal),
            new("Dateien", AppIcon.Files, OpenFiles),
            new("Texteditor", AppIcon.Editor, () => OpenEditor()),
            new("Einstellungen", AppIcon.Settings, () => OpenSettings()),
            new("Taskmanager", AppIcon.Tasks, OpenTaskManager),
            new("Pong", AppIcon.Pong, OpenPong),
            new("Einführung", AppIcon.Menu, OpenIntro),
            new("Hilfe", AppIcon.Menu, () => OpenEditor(HandbookFiles.Directory + "/bedienung.md")),
            // Programm „Apps“ (S6) nur mit Paketdienst: nicht in Recovery, Sicherheits-Recovery, Installer und Hosttests ohne Dienst.
            .. (settings?.Packages != null ? new ApplicationEntry[] { new("Apps", AppIcon.Packages, OpenPackages) } : []),
        ];
        search = new(64, painter: painter);
        power = new("Ein/Aus", OpenPowerMenu) { Icon = AppIcon.Power };
        appList.GetMilliseconds = desktopIcons.GetMilliseconds = () => now;
        appList.GlyphWidth = desktopIcons.GlyphWidth = glyphWidth;
        appList.GlyphHeight = desktopIcons.GlyphHeight = glyphHeight;
        desktopIcons.Activated = () => { if (desktopIcons.SelectedIndex >= 0) shortcuts[desktopIcons.SelectedIndex].Launch(); };
        if (session != null)
        {
            this.session = session;
            LoginPreferences = new LoginPreferences(session.Accounts);
            LoginPreferences.Load();
            login = new(session, painter, width, height, this.getUtcNow, LoginPreferences,
                () => getNetwork == null ? null : networkStatus);
            generation = session.Identity.Generation;
        }
        // Energieaktionen wie in Windows 11 gesammelt hinter dem Ein/Aus-Symbol; Abmelden nur mit Benutzersitzung.
        powerItems = login == null
            ? [("Neu starten", () => RunPower("reboot")), ("Herunterfahren", () => RunPower("shutdown"))]
            : [("Abmelden", () => RequestLogout()), ("Neu starten", () => RunPower("reboot")),
                ("Herunterfahren", () => RunPower("shutdown"))];
        search.Submitted = LaunchSelected;
        appList.Activated = LaunchSelected;
        // Reihenfolge bestimmt den Tab-Fokus: Suche, Kacheln, Ein/Aus.
        foreach (var control in new UiControl[] { search, appList, power }) menu.Add(control);
        LayoutMenu();
        LayoutIcons();
        RefreshExternal();
    }

    public void Resize(int newWidth, int newHeight)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(newWidth, 640);
        ArgumentOutOfRangeException.ThrowIfLessThan(newHeight, 400 + BarHeight);
        CloseMenu();
        width = newWidth;
        height = newHeight;
        Windows.Resize(width, height - BarHeight, height);
        login?.Resize(width, height);
        LayoutMenu();
        LayoutIcons();
        wallpaperRevision = -1;
        sceneDirty = true;
    }

    public bool OpenTerminal()
    {
        // Terminals passen auch auf 640 px; nur das Fensterlimit gilt.
        if (!CanOpenWindow(needsArea: false)) return false;
        Windows.Reset();
        sceneDirty = true;
        int offset = sequence % 4 * 40;
        // Anteilige Groesse, damit kaskadierte Terminals auch bei 1024 x 768 versetzt sichtbar bleiben.
        int windowWidth = Math.Clamp(width * 3 / 4, 640, 1100);
        int windowHeight = Math.Clamp((height - BarHeight) * 3 / 5, 400, 600);
        var terminal = new TerminalWorkspaceApp(createShell, font, glyphWidth, glyphHeight);
        Windows.Add(new Window($"Terminal {++sequence}", 72 + offset, 72 + offset, windowWidth, windowHeight, terminal, 320, 200)
            { Icon = AppIcon.Terminal });
        return true;
    }

    public bool OpenFiles() => CanOpenWindow() && OpenApplication("Dateien", AppIcon.Files,
        new FileManagerApp(createFiles(), painter, path => OpenEditor(path), fileTasks), 640, 440, 1100, 700);
    public bool OpenEditor(string path = "") => CanOpenWindow() && OpenApplication("Texteditor", AppIcon.Editor,
        new TextEditorApp(createFiles(), painter, path, fileTasks), 640, 440);
    public bool OpenPong() => CanOpenWindow() && OpenApplication("Pong", AppIcon.Pong, new PongApp(painter),
        680, Math.Max(480, Window.TitleHeight + 34 + 2 * glyphHeight + PongGame.Height));
    // Installierte Paket-Apps: ein offenes Fenster derselben App wird nach vorn geholt statt eine zweite Instanz zu starten.
    private bool OpenExternal(ExternalApplication app)
    {
        if (app.Launch != null)
        {
            // N3-F: natives Programm; seine Fenster stellt Update auf, sobald es ein Bild zeigt (NativeWindows).
            string? error = app.Launch(NativeWindows);
            // Vom Desktopsymbol aus ist das Menü zu und die Meldung bliebe unsichtbar (#966).
            if (error != null && !menuOpen) ToggleMenu();
            SetMenuStatus(error ?? "");
            if (error != null) Notify(error, error: true);
            return error == null;
        }
        for (int index = 0; index < Windows.Count; index++)
        {
            Window window = Windows.GetWindow(index);
            if (window.Title != app.Name) continue;
            if (window != Windows.ActiveWindow || window.IsMinimized) Windows.ToggleTask(window);
            sceneDirty = true;
            return true;
        }
        if (!CanOpenWindow()) return false;
        var created = app.Create(painter);
        if (created == null)
        {
            SetMenuStatus("Es läuft bereits eine Paket-App; zuerst beenden.");
            Notify("Es läuft bereits eine Paket-App; zuerst beenden.", error: true);
            return false;
        }
        return OpenApplication(app.Name, AppIcon.Pong, created, 640, 400 + Window.TitleHeight, 680, 440 + Window.TitleHeight);
    }
    /// <summary>
    /// Oeffnet die Einstellungen auf der Seite page (ohne Angabe „Anzeige“); ein offenes Fenster kommt nach vorn und wechselt nur
    /// dann die Seite, wenn page genannt ist. Unbekannte oder unsichtbare Seiten lassen die Auswahl unveraendert.
    /// </summary>
    public bool OpenSettings(string? page = null)
    {
        if (ActivateExisting<SettingsApp>())
        {
            if (page != null) (Windows.ActiveWindow?.Application as SettingsApp)?.Select(page);
            sceneDirty = true;
            return true;
        }
        return CanOpenWindow() && OpenApplication("Einstellungen", AppIcon.Settings,
            new SettingsApp(painter, Preferences, display, () => now, CreateSettingsServices(), page), 640, 440, 1200, 820);
    }

    /// <summary>Programm „Apps“ (S6) wie OpenSettings: ein offenes Fenster kommt nach vorn; false ohne Paketdienst.</summary>
    public bool OpenPackages()
    {
        if (settings?.Packages is not { } packages) return false;
        if (ActivateExisting<PackageManagerApp>()) { sceneDirty = true; return true; }
        return CanOpenWindow() && OpenApplication("Apps", AppIcon.Packages,
            new PackageManagerApp(painter, packages, CreateSettingsServices()), 640, 440, 800, 560);
    }

    // Der Kernel liefert die Dienste, der Desktop ergaenzt, was nur er kennt: Energie, Abmelden, Fenster, Ton und Konto.
    private SettingsServices CreateSettingsServices() => (settings ?? new()) with
    {
        Accounts = settings?.Accounts ?? session?.Accounts,
        Actor = settings?.Actor ?? session?.Identity,
        Login = LoginPreferences,
        RunPower = RunPower,
        Logout = RequestLogout,
        RequestCloseAll = Windows.RequestCloseAll,
        Audio = audio,
        Konto = CreateKonto(),
        TaskbarApps = PinCandidates,
    };
    /// <summary>Seite „Konto“: Arbeit laeuft ueber die Shell-Sitzung, also im Kennwort-Worker mit dessen Grenzen und Fehlertexten.</summary>
    private KontoDienst? CreateKonto()
    {
        if (session is not { Identity.UserId: not null } s) return null;
        var line = new LastLine();
        return new KontoDienst(() => s.Accounts.OwnName(s.Identity), () => s.Accounts.OwnHome(s.Identity), s.Identity.IsAdministrator,
            (old, next) => s.Accounts.ChangeOwnPasswordWork(s.Identity, old, next), (name, pw) => s.Accounts.RenameSelfWork(s.Identity, name, pw),
            work =>
            {
                s.Shell.BeginSecretInput(_ => work);
                var started = s.Shell.ExecuteLine("", line);
                if (!started.IsOK()) s.Shell.CancelSecretInput();
                else { kontoPoll = () => PollKonto(s, line); kontoResult = null; }
                return started;
            },
            () => { var r = kontoResult; kontoResult = null; return r; },
            // Wie Abmelden im Startmenue: erst ungespeicherte Arbeit erfragen (Bedienbarkeit G1).
            () => RequestLogout());
    }

    // Der Desktop pollt, solange ein Auftrag offen ist, auch wenn das Einstellungsfenster geschlossen wurde.
    private Func<ResultErr?>? kontoPoll;
    private ResultErr? kontoResult;

    private static ResultErr? PollKonto(DesktopSession s, LastLine line)
    {
        line.Text = null;
        s.Shell.Poll(line);
        return line.Text == null ? null : line.Text == "Vorgang abgeschlossen." ? ResultErr.CreateSuccess() : ResultErr.CreateFailure(ResultCode.Failure, line.Text);
    }

    internal void PollKontoJob()
    {
        if (kontoPoll == null || kontoPoll() is not { } r) return;
        kontoResult = r;
        kontoPoll = null;
        sceneDirty = true;
    }

    private sealed class LastLine : ITextOutput
    {
        public string? Text;
        public void WriteLine(string text) => Text = text;
        public void Clear() { }
    }

    public bool OpenTaskManager() => ActivateExisting<TaskManagerApp>() || CanOpenWindow() && OpenApplication("Taskmanager",
        AppIcon.Tasks, new TaskManagerApp(painter, Windows, System, Metrics, systemSections), 640, 440, 1200, 860);

    private bool ActivateExisting<T>() where T : IApplication
    {
        for (int index = 0; index < Windows.Count; index++)
        {
            Window window = Windows.GetWindow(index);
            if (window.Application is not T) continue;
            if (window != Windows.ActiveWindow || window.IsMinimized) Windows.ToggleTask(window);
            sceneDirty = true;
            return true;
        }
        return false;
    }

    private bool OpenApplication(string title, AppIcon icon, IApplication application, int minimumWidth, int minimumHeight,
        int preferredWidth = 800, int preferredHeight = 560)
    {
        int area = height - BarHeight;
        // Stille Sicherung; die Meldung gibt CanOpenWindow vorher, native Fenster melden in ShowNativeWindows.
        if (Windows.Count >= MaximumWindows || !HasWindowArea) return false;
        Windows.Reset();
        sceneDirty = true;
        int windowWidth = Math.Clamp(preferredWidth, 800, width - 16);
        int windowHeight = Math.Clamp(preferredHeight, 560, area - 16);
        int offset = sequence++ % 3 * 28;
        int x = preferredWidth > 800 ? (width - windowWidth) / 2 : 32 + offset;
        int y = preferredHeight > 560 ? (area - windowHeight) / 2 : 80 + offset;
        Windows.Add(new Window(title, x, y, windowWidth, windowHeight, application, minimumWidth, minimumHeight) { Icon = icon });
        return true;
    }

    private bool HasWindowArea => width >= 800 && height - BarHeight >= 560;

    /// <summary>Prueft Fensterlimit und (ausser fuer Terminals) Mindestflaeche vor dem Oeffnen und meldet den Grund (Bedienbarkeit D0).</summary>
    private bool CanOpenWindow(bool needsArea = true)
    {
        string? reason = Windows.Count >= MaximumWindows ? "Es sind schon acht Fenster offen. Bitte zuerst eines schließen."
            : needsArea && !HasWindowArea ? "Der Bildschirm ist für weitere Fenster zu klein." : null;
        if (reason != null) Notify(reason, error: true);
        return reason == null;
    }

    /// <summary>Kurze Meldung unten rechts; bis Bedienbarkeit D7 nur weitergereicht.</summary>
    public void Notify(string text, bool error = false)
    {
        NoticeCount++;
        LastNotice = text;
        notices.Add(text, error);
    }

    // Fuer Hosttests: Anzahl und Text der Meldungen, unabhaengig von der Anzeige.
    internal int NoticeCount { get; private set; }
    internal string? LastNotice { get; private set; }

    public bool CloseMenu()
    {
        if (!menuOpen) return false;
        menuOpen = false;
        popup.Close();
        sceneDirty = true;
        menu.Handle(new(InputEventType.Reset));
        Windows.Reset();
        return true;
    }

    public bool HandleEscape(InputEvent value)
    {
        // Ein gehaltenes Esc darf nach der Zeigerfreigabe keinen zweiten Wechsel ausloesen.
        if (value.IsRepeat) return true;
        if (IsLocked) return login!.HandleEscape();
        if (CloseNetworkFlyout()) return true;
        if (CloseOverlays()) return true;
        if (ClosePopup() || CloseMenu()) return true;
        if (Windows.ActiveWindow?.Application.CapturesEscape == true) { Windows.Handle(value); return true; }
        if (!Windows.HasAppPointerCapture) return false;
        Windows.Handle(value);
        return true;
    }

    public void Suspend()
    {
        // #831 Paket 6: Esc und F4 führen über die Textshell aus dem Vollbild; zurück im Desktop steht das Fenster wieder im Rahmen.
        Windows.ExitFullscreen();
        display?.Revert();
        Handle(new(InputEventType.Reset));
    }

    private void ToggleMenu()
    {
        CloseNetworkFlyout();
        if (CloseMenu()) return;
        // Das Menü läge unter dem Vollbild verborgen.
        Windows.ExitFullscreen();
        Windows.Reset();
        menu.Handle(new(InputEventType.Reset));
        menu.Focus(search);
        // Jede Suche beginnt leer; sonst haengt neuer Text an die letzte Suche an und findet nichts.
        search.SetText("");
        SetMenuStatus("");
        menuOpen = true;
        RefreshExternal();
    }

    // Beim Oeffnen des Menues neu lesen, damit pkg install/remove ohne Neustart sichtbar wird.
    private void RefreshExternal()
    {
        var apps = listExternal?.Invoke() ?? [];
        var entries = new List<ApplicationEntry>(apps.Length);
        foreach (var app in apps)
        {
            var shown = app;
            entries.Add(new(shown.Name, AppIcon.Pong, () => OpenExternal(shown)));
        }
        external = [.. entries];
        FilterApplications();
        RebuildShortcuts();
    }

    /// <summary>G8: Gespeicherte Desktopsymbole und angeheftete Apps aus der Zeit vor den Umlauten tragen noch den alten Namen; er gilt wie der neue.</summary>
    internal static string CurrentName(string name) =>
        string.Equals(name, "Einfuehrung", StringComparison.OrdinalIgnoreCase) ? "Einführung" : name;

    internal static bool SameName(string a, string b) =>
        string.Equals(CurrentName(a), CurrentName(b), StringComparison.OrdinalIgnoreCase);

    // Suche in beiden Schreibweisen: "einfuehrung" findet "Einführung", "ü" tippen geht auch.
    internal static bool NameMatches(string name, string search) =>
        name.Contains(search, StringComparison.OrdinalIgnoreCase) || Fold(name).Contains(Fold(search), StringComparison.OrdinalIgnoreCase);

    private static string Fold(string text) =>
        text.Replace("ä", "ae", StringComparison.Ordinal).Replace("ö", "oe", StringComparison.Ordinal).Replace("ü", "ue", StringComparison.Ordinal)
            .Replace("Ä", "Ae", StringComparison.Ordinal).Replace("Ö", "Oe", StringComparison.Ordinal).Replace("Ü", "Ue", StringComparison.Ordinal)
            .Replace("ß", "ss", StringComparison.Ordinal);

    private ApplicationEntry? FindApplication(string name)
    {
        name = CurrentName(name);
        foreach (var app in applications) if (string.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase)) return app;
        foreach (var app in external) if (string.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase)) return app;
        return null;
    }

    private ApplicationEntry[] Pinned
    {
        get
        {
            // Kein Neubau je Bild: LabelAt und die Leiste lesen das je Bild und sollen nichts anlegen.
            bool narrow = width < NarrowPinsWidth;
            if (pinnedSource == Preferences && pinnedRevision == Preferences.Revision && pinnedExternal == external && pinnedNarrow == narrow)
                return pinned;
            var entries = new List<ApplicationEntry>(DesktopSettings.MaximumPins);
            // Nicht installierte Paket-Apps bleiben gespeichert und erscheinen nach erneuter Installation wieder.
            foreach (string name in Preferences.Settings.Pins ?? DefaultPins)
            {
                if (narrow && entries.Count >= NarrowPins) break;
                if (FindApplication(name) is { } app && !entries.Contains(app)) entries.Add(app);
            }
            pinned = [.. entries];
            (pinnedSource, pinnedRevision, pinnedExternal, pinnedNarrow) = (Preferences, Preferences.Revision, external, narrow);
            return pinned;
        }
    }

    /// <summary>Namen aller Programme und installierten Paket-Apps fuer die Seite „Desktop & Taskleiste“.</summary>
    internal string[] PinCandidates()
    {
        RefreshExternal();
        var names = new string[applications.Length + external.Length];
        for (int index = 0; index < applications.Length; index++) names[index] = applications[index].Name;
        for (int index = 0; index < external.Length; index++) names[applications.Length + index] = external[index].Name;
        return names;
    }

    /// <summary>Fuer Tests: Namen der angezeigten Starter in Reihenfolge.</summary>
    internal string[] PinnedNames() => Array.ConvertAll(Pinned, app => app.Name);

    private string[] ShortcutNames => Preferences.Settings.Shortcuts ?? DefaultShortcuts;

    // Nicht mehr installierte Paket-Apps bleiben gespeichert, erscheinen aber erst nach erneuter Installation wieder.
    private void RebuildShortcuts()
    {
        shortcuts.Clear();
        foreach (string name in ShortcutNames)
            if (FindApplication(name) is { } app && !shortcuts.Contains(app)) shortcuts.Add(app);
        var names = new string[shortcuts.Count];
        var icons = new AppIcon[shortcuts.Count];
        for (int index = 0; index < shortcuts.Count; index++) (names[index], icons[index]) = (shortcuts[index].Name, shortcuts[index].Icon);
        desktopIcons.SetItems(names);
        desktopIcons.Icons = icons;
        sceneDirty = true;
    }

    private bool IsPinned(string name)
    {
        foreach (string item in ShortcutNames) if (SameName(item, name)) return true;
        return false;
    }

    // Kontextmenue der gewaehlten Kachel (Rechtsklick oder Umschalt+F10) ersetzt die fruehere Schaltflaeche.
    private void OpenTileMenu(int x, int y)
    {
        if (appList.SelectedIndex < 0) return;
        string label = IsPinned(matches[appList.SelectedIndex].Name) ? "Vom Desktop entfernen" : "Auf Desktop legen";
        OpenPopup([(label, TogglePinned)], x, y);
    }

    private void OpenPowerMenu()
    {
        SetMenuStatus("");
        var (popupWidth, popupHeight) = popup.Measure(powerItems);
        OpenPopup(powerItems, power.Bounds.X + power.Bounds.Width - popupWidth, power.Bounds.Y - popupHeight - 8);
    }

    // Das Menue darf ueber Fenster und Startmenue ragen, aber nicht in die Taskleiste.
    private void OpenPopup((string Label, Action Run)[] items, int x, int y)
    {
        popup.Open(items, x, y, new(0, 0, width, height - BarHeight));
        sceneDirty = true;
    }

    private bool ClosePopup()
    {
        if (!popup.Close()) return false;
        sceneDirty = true;
        return true;
    }

    private void TogglePinned()
    {
        if (appList.SelectedIndex >= 0) ToggleShortcut(matches[appList.SelectedIndex].Name);
    }

    /// <summary>Legt die App auf den Desktop oder nimmt sie herunter; auch fuer Kontextmenues ausserhalb des Startmenues (D4).</summary>
    private void ToggleShortcut(string name)
    {
        var names = new List<string>(ShortcutNames);
        int existing = names.FindIndex(item => SameName(item, name));
        if (existing >= 0) names.RemoveAt(existing);
        // Das Trennzeichen der Einstellungsdatei darf nicht im Namen stehen; mehr Symbole als Plaetze waeren unsichtbar.
        else if (name.Contains('|', StringComparison.Ordinal)) { SetMenuStatus("Dieser Name kann nicht auf den Desktop gelegt werden."); return; }
        else if (shortcuts.Count >= Math.Min(DesktopSettings.MaximumShortcuts, desktopIcons.Capacity)) { SetMenuStatus("Kein freier Platz für weitere Desktopsymbole."); return; }
        else names.Add(name);
        // Apply speichert sofort; ohne Laufwerk gilt die Auswahl nur fuer die Sitzung und der Grund wird angezeigt.
        var result = Preferences.Apply(Preferences.Settings with { Shortcuts = [.. names] });
        SetMenuStatus(result.IsOK() ? "" : Preferences.Status);
        RebuildShortcuts();
    }

    public void Handle(InputEvent value)
    {
        // Reine Zeigerbewegung ohne Ziehen veraendert die Szene nicht; nur der Zeiger wird neu gesetzt.
        if (value.Type != InputEventType.PointerMove || Windows.HasPointerCapture) sceneDirty = true;
        if (value.Type == InputEventType.PointerMove) { hoverX = value.X; hoverY = value.Y; }
        // Bedienbarkeit D3: jede Taste und jeder Klick nimmt den Tooltip weg; sceneDirty ist fuer diese Ereignisse schon gesetzt.
        if (value.Type is InputEventType.KeyDown or InputEventType.PointerDown) tooltip.Hide();
        HandleInput(value);
    }

    private void HandleInput(InputEvent value)
    {
        if (value.Type == InputEventType.Reset)
        {
            alt = control = leftShift = rightShift = false;
            CloseMenu();
            Windows.Reset();
            ResetOverlays();
            return;
        }
        SyncSession();
        if (IsLocked)
        {
            login!.Handle(value);
            return;
        }
        if (HandleWinKey(value)) return;
        if (value.Type is InputEventType.KeyDown or InputEventType.KeyUp)
        {
            bool down = value.Type == InputEventType.KeyDown;
            if (value.KeyCode == (byte)PhysicalKey.Alt)
            {
                alt = down;
                if (!menuOpen || !down) Windows.HandleNativeAlt(value);
                return;
            }
            if (value.KeyCode == (byte)PhysicalKey.Control) control = down;
            if (alt && control && down && WorkspaceShortcut(value.KeyCode)) return;
            if (alt && control && down && HandleScreenshotKey(value)) return;
            if (value.KeyCode == (byte)PhysicalKey.LeftShift) leftShift = down;
            if (value.KeyCode == (byte)PhysicalKey.RightShift) rightShift = down;
            if (alt && down && value.KeyCode == (byte)PhysicalKey.F1 && !value.IsRepeat) { CloseContext(); ToggleMenu(); return; }
            if (alt && down && value.KeyCode == (byte)PhysicalKey.Tab)
            {
                CloseContext();
                CloseMenu();
                desktopIcons.Focused = false;
                Windows.Cycle(leftShift || rightShift);
                return;
            }
            if (down && value.KeyCode == (byte)PhysicalKey.Escape && (ClosePopup() || CloseMenu())) return;
            if (alt && !control && !leftShift && !rightShift && Windows.HasNativeAlt
                && value.KeyCode is (byte)PhysicalKey.Left or (byte)PhysicalKey.Right)
            {
                Windows.Handle(value);
                return;
            }
        }
        if (alt && value.Type is InputEventType.KeyDown or InputEventType.Text) return;
        // #831 Paket 6: Im Vollbild gibt es keine Taskleiste, kein Menü und keine Symbole; alles geht an das Fenster.
        if (Windows.FullscreenWindow != null) { Windows.Handle(value); return; }
        if (Windows.HasPointerCapture && value.Type is InputEventType.PointerMove or InputEventType.PointerDown or InputEventType.PointerUp or InputEventType.PointerScroll)
        {
            Windows.Handle(value);
            return;
        }
        if (HandleContext(value)) return;
        if (volumeOpen && HandleVolume(value)) return;
        if (value.Type == InputEventType.PointerDown && SpeakerWidth > 0 && SpeakerBounds.Contains(value.X, value.Y))
        {
            bool wasOpen = volumeOpen;
            CloseMenu();
            CloseNetworkFlyout();
            if (value.Button == PointerButtons.Right) OpenSoundSettings();
            else if (value.Button == PointerButtons.Left && !wasOpen) OpenVolume();
            return;
        }
        if (HandleTray(value)) return;
        if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Left)
        {
            TaskWindows();
            if (MenuButtonBounds.Contains(value.X, value.Y)) { ToggleMenu(); return; }
            for (int index = 0; index < Pinned.Length; index++)
                if (PinnedBounds(index).Contains(value.X, value.Y)) { CloseMenu(); Pinned[index].Launch(); return; }
            for (int index = 0; index < WindowManager.WorkspaceCount; index++)
                if (PagerBounds(index).Contains(value.X, value.Y)) { CloseMenu(); Windows.SwitchWorkspace(index); return; }
        }
        if (menuOpen)
        {
            if (popup.Handle(value))
            {
                // Nur Tasten, Klicks und Mausrad aendern Auswahl oder Zustand; Zeigerbewegungen loesen kein neues Bild aus.
                if (value.Type is InputEventType.KeyDown or InputEventType.PointerDown or InputEventType.PointerScroll) sceneDirty = true;
                return;
            }
            if (value.Type == InputEventType.PointerDown && !menuBounds.Contains(value.X, value.Y)) { CloseMenu(); return; }
            if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Right)
            {
                int index = appList.IndexAt(value.X, value.Y);
                if (index >= 0) { menu.Focus(appList); appList.Select(index); OpenTileMenu(value.X, value.Y); }
                return;
            }
            if (value.Type == InputEventType.KeyDown && value.KeyCode == (byte)PhysicalKey.F10 && (leftShift || rightShift) &&
                menu.Focused == appList)
            {
                OpenTileMenu(appList.Bounds.X + appList.Bounds.Width / 2, appList.Bounds.Y + appList.Bounds.Height / 3);
                return;
            }
            string previous = search.Text;
            menu.Handle(value);
            if (!string.Equals(previous, search.Text, StringComparison.Ordinal)) FilterApplications();
            return;
        }
        if (value.Type is InputEventType.PointerDown or InputEventType.PointerUp or InputEventType.PointerMove && value.Y >= height - BarHeight)
        {
            if (value.Type == InputEventType.PointerDown && value.Button == PointerButtons.Left)
            {
                for (int index = 0; index < tasks.Count; index++)
                    if (TaskBounds(index).Contains(value.X, value.Y)) { Windows.ToggleTask(tasks[index]); break; }
            }
            return;
        }
        if (value.Type == InputEventType.PointerDown)
        {
            // Freie Desktopflaeche: Verknuepfungen waehlen und per Doppelklick starten.
            bool onIcon = value.Button == PointerButtons.Left && Windows.HitTest(value.X, value.Y) == null &&
                desktopIcons.IndexAt(value.X, value.Y) >= 0;
            desktopIcons.Focused = onIcon;
            if (onIcon) { Windows.Handle(value); desktopIcons.Handle(value); return; }
        }
        if (desktopIcons.Focused && Windows.ActiveWindow == null && value.Type == InputEventType.KeyDown) { desktopIcons.Handle(value); return; }
        Windows.Handle(value);
    }

    // Strg+Alt+Pfeil wechselt den Desktop, mit Umschalt nimmt es das aktive Fenster mit; Strg+Alt+1..4 waehlt direkt.
    private bool WorkspaceShortcut(byte key)
    {
        int current = Windows.CurrentWorkspace, count = WindowManager.WorkspaceCount;
        int target = key switch
        {
            (byte)PhysicalKey.Left => (current + count - 1) % count,
            (byte)PhysicalKey.Right => (current + 1) % count,
            >= 2 and <= 5 => key - 2,
            _ => -1
        };
        if (target < 0) return false;
        CloseContext();
        CloseMenu();
        if (leftShift || rightShift) Windows.MoveActiveToWorkspace(target);
        else Windows.SwitchWorkspace(target);
        return true;
    }

    // Fuellt die wiederverwendete Liste, damit das Zeichnen der Leiste nichts allokiert.
    private List<Window> TaskWindows()
    {
        tasks.Clear();
        for (int index = 0; index < Windows.Count; index++)
            if (Windows.GetWindow(index).Workspace == Windows.CurrentWorkspace) tasks.Add(Windows.GetWindow(index));
        return tasks;
    }

    private void LaunchSelected()
    {
        if (appList.SelectedIndex >= 0 && matches[appList.SelectedIndex].Launch()) CloseMenu();
    }

    /// <summary>
    /// Abmelden mit Rückfrage; false, wenn ein Fenster ungespeicherte Arbeit hat (dann bleibt die Sitzung und das Fenster zeigt
    /// seine Rückfrage) oder es keine Anmeldung gibt. Läuft vor Identity.Logout, damit der Editor noch speichern kann (GE1).
    /// </summary>
    public bool RequestLogout()
    {
        CloseMenu();
        if (login == null) return false;
        if (!Windows.RequestCloseAll()) { sceneDirty = true; return false; }
        login.Logout();
        return true;
    }

    /// <summary>Energieaktion mit Rueckfrage (G1); false, wenn ein Fenster ablehnt oder der Befehl nicht ausgefuehrt wurde.</summary>
    private bool RunPower(string command)
    {
        // Erst fragen, dann vorbereiten: Die Rückfrage des Fensters ist die Meldung, das Startmenü darf sie nicht verdecken.
        if (!Windows.RequestCloseAll())
        {
            CloseMenu();
            sceneDirty = true;
            return false;
        }
        // Die Shellbefehle haengen das Datenlaufwerk vorher aus und brechen bei Fehlern ab.
        var output = new TerminalBuffer(120);
        var shell = createShell();
        try
        {
            var result = shell.ExecuteLiteralCommand(command, output);
            SetMenuStatus(result.IsOK() ? "Energieaktion wurde nicht ausgeführt." : result.Message);
        }
        catch (Exception error)
        {
            SetMenuStatus("Energieaktion fehlgeschlagen: " + error.Message);
        }
        finally { shell.Close(); }
        // Aus den Einstellungen gerufen ist das Startmenue zu; die Meldung zeigt den Grund trotzdem (Bedienbarkeit D0).
        Notify(menuStatus, error: true);
        return false;
    }

    private void FilterApplications()
    {
        matches.Clear();
        foreach (var app in applications)
            if (NameMatches(app.Name, search.Text)) matches.Add(app);
        foreach (var app in external)
            if (NameMatches(app.Name, search.Text)) matches.Add(app);
        var names = new string[matches.Count];
        var icons = new AppIcon[matches.Count];
        for (int index = 0; index < matches.Count; index++) (names[index], icons[index]) = (matches[index].Name, matches[index].Icon);
        appList.SetItems(names);
        appList.Icons = icons;
    }

    private const int FooterHeight = 64;

    // Eine lange Meldung bricht auf zwei Zeilen um und nimmt dem Kachelraster dafuer eine Zeile; deshalb neu anordnen.
    private void SetMenuStatus(string value)
    {
        if (value == menuStatus) return;
        menuStatus = value;
        LayoutMenu();
    }

    internal UiRect MenuListBounds => appList.Bounds;
    internal string MenuStatus => menuStatus;
    internal int MenuHintTop => HintTop;
    internal int MenuSelectedIndex => appList.SelectedIndex;
    internal int MenuTileAt(int x, int y) => appList.IndexAt(x, y);

    private void LayoutMenu()
    {
        // Mittig ueber der Taskleiste wie in Windows 11; unten nur Benutzer und Ein/Aus.
        int menuWidth = Math.Min(600, width - 16);
        int menuHeight = Math.Min(640, height - BarHeight - 16);
        menuBounds = new((width - menuWidth) / 2, height - BarHeight - 8 - menuHeight, menuWidth, menuHeight);
        int left = menuBounds.X + 24, inner = menuWidth - 48, footerTop = menuBounds.Y + menuHeight - FooterHeight;
        search.Bounds = new(left, menuBounds.Y + 24, inner, Math.Max(40, glyphHeight + 12));
        power.Bounds = new(menuBounds.X + menuWidth - 24 - 44, footerTop + (FooterHeight - 44) / 2, 44, 44);
        int listTop = AppsHeaderTop + glyphHeight + 8;
        appList.Bounds = new(left, listTop, inner, Math.Max(48, HintTop - 8 - listTop));
        // Schrumpft das Raster (zweizeilige Meldung), darf die Kachel, die sie ausgeloest hat, nicht aus dem Bild rutschen.
        appList.EnsureSelectedVisible();
    }

    private void LayoutIcons() => desktopIcons.Bounds = new(8, 8, Math.Max(1, width - 16), Math.Max(1, height - BarHeight - 16));

    private int AppsHeaderTop => search.Bounds.Y + search.Bounds.Height + 20;
    private int StatusLines => UiTileGrid.Wrap(menuStatus, Math.Max(1, (menuBounds.Width - 48) / glyphWidth)).Item2.Length > 0 ? 2 : 1;
    private int HintTop => menuBounds.Y + menuBounds.Height - FooterHeight - 12 - StatusLines * glyphHeight;
    private int ClockWidth => 5 * glyphWidth + 32;
    private int TrayWidth => getNetwork == null ? 0 : 40;
    private int SpeakerWidth => audio?.IsAvailable == true ? 40 : 0;
    internal UiRect SpeakerBounds => new(width - ClockWidth - TrayWidth - SpeakerWidth, height - 48, SpeakerWidth - 4, 40);
    public UiRect VolumeBounds => new(Math.Max(8, SpeakerBounds.X + SpeakerBounds.Width - 288), height - BarHeight - 120, 288, 112);
    internal UiRect TrayBounds => new(width - ClockWidth - TrayWidth, height - 48, TrayWidth - 4, 40);
    internal UiRect ClockBounds => new(width - ClockWidth, height - 48, ClockWidth - 8, 40);

    /// <summary>
    /// Text unter dem Zeiger fuer den Tooltip: „Start“, Name eines Starters, Fenstertitel, „Arbeitsfläche n“, Netzwerkzustand,
    /// langes Datum ueber der Uhr; null ausserhalb der Leiste, gesperrt und im Vollbild (Bedienbarkeit D0).
    /// </summary>
    internal string? LabelAt(int x, int y)
    {
        if (IsLocked || Windows.FullscreenWindow != null || y < height - BarHeight || y >= height) return null;
        TaskWindows();
        if (MenuButtonBounds.Contains(x, y)) return "Start";
        for (int index = 0; index < Pinned.Length; index++) if (PinnedBounds(index).Contains(x, y)) return Pinned[index].Name;
        for (int index = 0; index < tasks.Count; index++) if (TaskBounds(index).Contains(x, y)) return tasks[index].Title;
        for (int index = 0; index < WindowManager.WorkspaceCount; index++)
            if (PagerBounds(index).Contains(x, y)) return PagerLabels[index];
        if (getNetwork != null && TrayBounds.Contains(x, y)) return networkStatus.Text;
        if (ClockBounds.Contains(x, y)) return longDate;
        return null;
    }

    // Feste Texte: LabelAt kann je Bild laufen und soll nichts anlegen; das Datum entsteht mit der Uhr einmal je Minute.
    private static readonly string[] PagerLabels = ["Arbeitsfläche 1", "Arbeitsfläche 2", "Arbeitsfläche 3", "Arbeitsfläche 4"];
    private int FixedSlots => (1 + Pinned.Length) * Slot;
    // Fensterfelder werden schmaler, bevor die Gruppe Arbeitsflaechen, Netz und Uhr erreicht (640 px, acht Terminals).
    private int TaskSlot
    {
        get
        {
            int open = Windows.CountOn(Windows.CurrentWorkspace);
            return open == 0 ? Slot : Math.Clamp((PagerBounds(0).X - 16 - FixedSlots) / open, AppIcons.Size + 6, Slot);
        }
    }
    // Mittig wie in Windows 11, aber nie in Arbeitsflaechen, Netz und Uhr hinein.
    private int GroupLeft
    {
        get
        {
            int groupWidth = FixedSlots + Windows.CountOn(Windows.CurrentWorkspace) * TaskSlot - 4;
            return Math.Max(8, Math.Min((width - groupWidth) / 2, PagerBounds(0).X - 8 - groupWidth));
        }
    }
    internal UiRect MenuButtonBounds => new(GroupLeft, height - 48, Slot - 4, 40);
    internal UiRect PinnedBounds(int index) => new(GroupLeft + (1 + index) * Slot, height - 48, Slot - 4, 40);
    internal UiRect TaskBounds(int index) => new(GroupLeft + FixedSlots + index * TaskSlot, height - 48, TaskSlot - 4, 40);
    internal UiRect PagerBounds(int index) =>
        new(width - ClockWidth - TrayWidth - SpeakerWidth - (WindowManager.WorkspaceCount - index) * PagerSlot - 8, height - 46, PagerSlot, 36);

    /// <summary>N3-F: Fensterhost für <c>/dev/zehos</c>; native Programme dieses Desktops legen ihre Fenster hier an.</summary>
    public Apps.Native.NativeWindowHost NativeWindows { get; } = new();

    // Fenster nativer Programme, die seit dem letzten Durchlauf ihr erstes Bild gezeigt haben. Ohne Platz gilt das Fenster für das
    // Programm als geschlossen (POLLHUP), statt dass sein Present ewig auf ein Zeichnen wartet.
    private void ShowNativeWindows()
    {
        foreach (Apps.Native.NativeWindowApp app in NativeWindows.TakePending())
        {
            if (app.IsCloseRequested) continue;
            if (!OpenApplication(app.Title, AppIcon.Pong, app, 320, 240 + Window.TitleHeight, app.Width, app.Height + Window.TitleHeight))
            {
                menuStatus = "Kein Platz für ein weiteres Fenster.";
                Notify(menuStatus, error: true);
                app.Refuse();
            }
        }
    }

    public void Update(long milliseconds)
    {
        ShowNativeWindows();
        if (Preferences.BackgroundSaves is var saves && saves != preferenceSaves) { preferenceSaves = saves; sceneDirty = true; }
        if (getNetwork != null && milliseconds / 500 != networkSample)
        {
            networkSample = milliseconds / 500;
            var status = getNetwork();
            if (status != networkStatus)
            {
                NetworkChanged(networkStatus, status);
                networkStatus = status;
                networkAddress = status.Address == null ? null : "IPv4 " + status.Address;
            }
            sceneDirty = true;
        }
        SyncSession();
        PollKontoJob();
        if (!IsLocked && Processes.LinuxMemoryNotice.TakeEnded() is string ended) Notify(ended, error: true); // gesperrt bleibt sie vorgemerkt
        if (notices.Update(milliseconds)) sceneDirty = true;
        if (screenshotJob?.Poll() == true) sceneDirty = true;
        if (tooltip.Update(milliseconds, hoverX, hoverY, labelAt)) sceneDirty = true;
        if (IsLocked)
        {
            // Nur abgeschlossene Kennwortpruefungen veraendern die Anzeige; Eingaben invalidieren bereits Handle.
            if (login!.Update(milliseconds)) sceneDirty = true;
            SyncSession();
        }
        if (!IsLocked && restoreDisplay)
        {
            restoreDisplay = false;
            var saved = Preferences.Settings;
            var mode = new DisplayMode(saved.Width, saved.Height);
            if (display != null && saved.DisplayConfirmed && mode != display.Current && Array.IndexOf(display.Modes, mode) >= 0)
            {
                display.Apply(mode, milliseconds);
                if (display.Pending) OpenSettings(SettingsApp.DefaultPage);
            }
            ShowIntroIfNeeded();
        }
        // Apps aktualisieren Uhr, Cursor, Messwerte und Spiele zeitgesteuert; dann die Szene neu zeichnen.
        if (milliseconds / 500 != now / 500 || NeedsAnimation) sceneDirty = true;
        now = milliseconds;
        int count = Windows.Count;
        // Eine gesperrte Sitzung zeigt die Anmeldung; ein Vollbild dahinter endet (#831 Paket 6).
        if (IsLocked) Windows.ExitFullscreen();
        Window? fullscreen = Windows.FullscreenWindow;
        Windows.Update(milliseconds);
        if (count != Windows.Count || fullscreen != Windows.FullscreenWindow) sceneDirty = true;
        if (Windows.FullscreenWindow != null && fullscreen == null)
        {
            // Menü und Ausklapper lägen sonst unsichtbar unter dem Vollbild und fingen Esc ab.
            CloseNetworkFlyout();
            CloseMenu();
            CloseContext();
            notices.CloseHistory();
            desktopIcons.Focused = false;
        }
    }

    private bool IsLocked => session != null && session.Identity.UserId == null;

    // Auch ein Identitaetswechsel aus der Textshell beendet Fenster und eigene Terminalsitzungen.
    // Gespeicherte Lautstaerke des angemeldeten Benutzers (Anmeldung und Start) auf den Mischer anwenden.
    private void ApplySavedVolume() => audio?.Apply(Preferences.Settings.Volume, Preferences.Settings.Muted);

    private void SyncSession()
    {
        if (session == null || session.Identity.Generation == generation) return;
        generation = session.Identity.Generation;
        kontoPoll = null; kontoResult = null; // Alt-Auftrag darf keine Shell-Ausgabe der neuen Sitzung schlucken
        ClearOverlays();
        CloseNetworkFlyout();
        CloseMenu();
        Windows.CloseAll();
        desktopIcons.Focused = false;
        ProjektZeh.Apps.DesktopClipboard.Clear();
        login!.Reset();
        LoginPreferences!.Load();
        display?.Revert();
        // Erst fertig speichern: Meldet sich derselbe Benutzer wieder an, liest er sonst den alten Stand.
        Preferences.Flush();
        Preferences = new DesktopPreferences(createFiles(), deferredSave);
        preferenceSaves = 0;
        // Abgemeldet bleibt die Lautstaerke des letzten Benutzers, statt auf die Vorgaben des gesperrten Kontos zu fallen.
        if (!IsLocked) ApplySavedVolume();
        RebuildShortcuts();
        wallpaperRevision = -1;
        restoreDisplay = true;
        sceneDirty = true;
    }

    /// <summary>
    /// Zeichnet das Bild und liefert die Position des wiederhergestellten alten Zeigers, wenn sich ausser beiden
    /// Zeigerflaechen nichts geaendert hat; <see langword="null"/> bedeutet ein vollstaendig neu gezeichnetes Bild.
    /// </summary>
    public (int X, int Y)? Render(PixelSurface surface, long milliseconds, int pointerX, int pointerY, PointerButtons buttons)
    {
        SyncSession();
        (int X, int Y)? previousPointer = (pointerLeft, pointerTop);
        if (sceneDirty || surface != sceneSurface || scene.Length != width * height)
        {
            surface.ResetClip();
            if (IsLocked)
            {
                var look = LoginPreferences!.Settings;
                UiPainter.SetTheme(look.Dark, look.Accent);
                PrepareLoginWallpaper(look);
                surface.DrawPixels(wallpaper, 0, 0, width, height);
                login!.Render(surface, milliseconds);
            }
            else
            {
                if (Windows.FullscreenWindow != null)
                    // #831 Paket 6: nur der Fensterinhalt über den ganzen Bildschirm, ohne Hintergrund, Symbole und Taskleiste.
                    Windows.Render(surface, font, glyphWidth, glyphHeight);
                else
                {
                    PrepareWallpaper();
                    surface.DrawPixels(wallpaper, 0, 0, width, height);
                    desktopIcons.Draw(surface, painter, 0, 0, Windows.ActiveWindow == null);
                    Windows.Render(surface, font, glyphWidth, glyphHeight, !menuOpen);
                    RenderTaskbar(surface, milliseconds);
                    if (menuOpen) RenderMenu(surface);
                    if (networkFlyoutOpen) RenderNetworkFlyout(surface);
                    if (volumeOpen) RenderVolume(surface);
                    if (!screenshotPending) RenderOverlays(surface);
                }
            }
            if (scene.Length != width * height) scene = new int[width * height];
            surface.CopyTo(scene);
            sceneSurface = surface;
            sceneDirty = false;
            // Nach dem Zuruecksetzen: Das Foto setzt sceneDirty selbst, damit das naechste Bild die Ueberlagerungen wieder zeigt.
            FinishScreenshot();
            previousPointer = null;
        }
        else
        {
            // Nur den Bereich unter dem zuletzt gezeichneten Zeiger aus der unveraenderten Szene herstellen.
            surface.SetClip(pointerLeft, pointerTop, PointerWidth, PointerHeight);
            surface.DrawPixels(scene, 0, 0, width, height);
            surface.ResetClip();
        }
        pointerLeft = pointerX;
        pointerTop = pointerY;
        // Eine App mit eingefangenem Zeiger (Mouselook) zeichnet selbst; der Desktopzeiger bliebe sonst im Bild stehen.
        if (!Windows.HasAppPointerCapture) DrawPointer(surface, pointerX, pointerY, buttons);
        return previousPointer;
    }

    internal static void DrawPointer(PixelSurface surface, int pointerX, int pointerY, PointerButtons buttons)
    {
        int color = buttons == PointerButtons.None ? -1 : UiPainter.Accent;
        for (int row = 0; row < 15; row++) surface.FillRectangle(pointerX, pointerY + row, row / 2 + 1, 1, unchecked((int)0xff000000));
        surface.DrawLine(pointerX, pointerY, pointerX, pointerY + 14, color);
        surface.DrawLine(pointerX, pointerY, pointerX + 7, pointerY + 14, color);
        surface.DrawLine(pointerX, pointerY + 14, pointerX + 7, pointerY + 14, color);
    }

    // Der Hintergrund wird nur bei Aenderungen berechnet; pro Bild bleibt eine Pufferkopie.
    private void PrepareLoginWallpaper(LoginSettings look)
    {
        // Eigener Schluessel: Revisionen des Anmelde- und des Benutzerhintergrunds zaehlen unabhaengig.
        int revision = LoginPreferences!.Revision;
        if (wallpaperIsLogin && wallpaperRevision == revision && wallpaper.Length == width * height) return;
        if (wallpaper.Length != width * height) wallpaper = new int[width * height];
        WallpaperImage.Create(wallpaper, width, height, look.Wallpaper, look.Dark, UiPainter.Accent);
        wallpaperIsLogin = true;
        wallpaperRevision = revision;
    }

    private void PrepareWallpaper()
    {
        if (wallpaperIsLogin) { wallpaperIsLogin = false; wallpaperRevision = -1; }
        if (wallpaperRevision == Preferences.Revision && wallpaper.Length == width * height) return;
        if (wallpaper.Length != width * height) wallpaper = new int[width * height];
        var settings = Preferences.Settings;
        if (settings.Wallpaper == DesktopSettings.CustomWallpaper && Preferences.CustomImage is { } image)
            image.Fit(wallpaper, width, height);
        else
            WallpaperImage.Create(wallpaper, width, height, Math.Min(settings.Wallpaper, 3), settings.Dark, UiPainter.Accent);
        wallpaperRevision = Preferences.Revision;
    }

    private void RenderTaskbar(PixelSurface surface, long milliseconds)
    {
        int top = height - BarHeight;
        // Abgerundete Schaltflaechen auf ruhiger Leiste, angelehnt an KDE Plasma und Windows 11.
        surface.FillRectangle(0, top, width, BarHeight, UiPainter.Panel);
        surface.FillRectangle(0, top, width, 1, UiPainter.Border);
        TaskWindows();
        // Nur Symbole ohne Flaechen; hinterlegt sind allein das offene Menue und das aktive Fenster.
        var menuButton = MenuButtonBounds;
        if (menuOpen) UiPainter.RoundRect(surface, menuButton.X, menuButton.Y, menuButton.Width, menuButton.Height, 8, UiPainter.Muted);
        AppIcons.Draw(surface, AppIcon.Menu, menuButton.X + (menuButton.Width - AppIcons.Size) / 2, menuButton.Y + 10, UiPainter.Accent);
        for (int index = 0; index < Pinned.Length; index++)
        {
            var bounds = PinnedBounds(index);
            AppIcons.Draw(surface, Pinned[index].Icon, bounds.X + (bounds.Width - AppIcons.Size) / 2, bounds.Y + 10, UiPainter.Foreground);
        }
        for (int index = 0; index < tasks.Count; index++)
        {
            Window window = tasks[index];
            UiRect bounds = TaskBounds(index);
            bool active = window == Windows.ActiveWindow;
            if (active) UiPainter.RoundRect(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 8, UiPainter.Muted);
            AppIcons.Draw(surface, window.Icon ?? AppIcon.Terminal, bounds.X + (bounds.Width - AppIcons.Size) / 2, bounds.Y + 9,
                window.IsMinimized ? UiPainter.Secondary : UiPainter.Foreground);
            // Aktiv: langer Akzentbalken; offen: kurzer Balken; minimiert: kein Balken, gedaempftes Symbol.
            if (active) UiPainter.RoundRect(surface, bounds.X + bounds.Width / 2 - 10, bounds.Y + bounds.Height - 4, 20, 3, 1, UiPainter.Accent);
            else if (!window.IsMinimized) UiPainter.RoundRect(surface, bounds.X + bounds.Width / 2 - 4, bounds.Y + bounds.Height - 4, 8, 3, 1, UiPainter.Secondary);
        }
        // Arbeitsflaechen als Punkte: aktuelle als Akzentpille, belegte hell, leere gedaempft.
        for (int index = 0; index < WindowManager.WorkspaceCount; index++)
        {
            var bounds = PagerBounds(index);
            bool current = index == Windows.CurrentWorkspace;
            int dotWidth = current ? 16 : 8, middle = bounds.Y + bounds.Height / 2;
            UiPainter.RoundRect(surface, bounds.X + (bounds.Width - dotWidth) / 2, middle - 4, dotWidth, 8, 4,
                current ? UiPainter.Accent : Windows.CountOn(index) > 0 ? UiPainter.Secondary : UiPainter.Border);
        }
        if (SpeakerWidth > 0)
        {
            var bounds = SpeakerBounds;
            if (volumeOpen) UiPainter.RoundRect(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 8, UiPainter.Muted);
            AppIcons.Draw(surface, Preferences.Settings.Muted ? AppIcon.SpeakerMuted : AppIcon.Speaker, bounds.X + (bounds.Width - AppIcons.Size) / 2,
                bounds.Y + 10, UiPainter.Foreground);
        }
        if (getNetwork != null)
        {
            var bounds = TrayBounds;
            if (networkFlyoutOpen) UiPainter.RoundRect(surface, bounds.X, bounds.Y, bounds.Width, bounds.Height, 8, UiPainter.Muted);
            int x = bounds.X + 8, y = bounds.Y + 10;
            bool connected = networkStatus.Link && networkStatus.Address != null;
            AppIcons.Draw(surface, AppIcon.Network, x, y, connected ? UiPainter.Foreground : UiPainter.Secondary);
            if (!networkStatus.Adapter || !networkStatus.Link)
            {
                surface.DrawLine(x + 12, y + 12, x + 19, y + 19, UiPainter.Secondary);
                surface.DrawLine(x + 19, y + 12, x + 12, y + 19, UiPainter.Secondary);
            }
            else if (!connected && milliseconds / 500 % 2 == 0)
                surface.FillRectangle(x + 16, y + 16, 4, 4, UiPainter.Accent);
        }
        // Die CMOS-Uhr nur zum erwarteten Minutenwechsel lesen, nicht in jedem Bild.
        if (milliseconds >= clockNextRead)
        {
            DateTime utc = getUtcNow();
            clockNextRead = milliseconds + (60 - utc.Second) * 1000L - utc.Millisecond;
            DateTime local = LocalTime.FromUtc(utc).Time;
            clock = $"{local.Hour:00}:{local.Minute:00}";
            longDate = DateWidget.LongDate(local);
        }
        painter.Text(surface, clock, width - 16 - clock.Length * glyphWidth, top + (BarHeight - glyphHeight) / 2, width);
    }

    private void RenderMenu(PixelSurface surface)
    {
        // Abgerundetes Panel mit Versatzschatten; Apps als Kacheln wie im Windows-11-Startmenue.
        UiPainter.RoundRect(surface, menuBounds.X + 4, menuBounds.Y + 8, menuBounds.Width, menuBounds.Height, 14, unchecked((int)0xff0c0f14));
        UiPainter.RoundFrame(surface, menuBounds.X, menuBounds.Y, menuBounds.Width, menuBounds.Height, 14, 1, UiPainter.Border, UiPainter.Background);
        int footer = menuBounds.Y + menuBounds.Height - FooterHeight;
        UiPainter.RoundRect(surface, menuBounds.X + 1, footer, menuBounds.Width - 2, FooterHeight - 1, 13, UiPainter.Panel);
        surface.FillRectangle(menuBounds.X + 1, footer, menuBounds.Width - 2, 14, UiPainter.Panel);
        surface.FillRectangle(menuBounds.X + 1, footer, menuBounds.Width - 2, 1, UiPainter.Border);
        int left = menuBounds.X + 24, inner = menuBounds.Width - 48;
        painter.Text(surface, search.Text.Length == 0 ? "Alle Apps" : "Suchergebnisse", left + 4, AppsHeaderTop, inner, UiPainter.Foreground);
        // Benutzer links in der Fusszeile: Initiale im Kreis und Name.
        string user = session?.Identity.UserName ?? "Benutzer";
        int badgeTop = footer + (FooterHeight - 32) / 2;
        UiPainter.RoundRect(surface, left, badgeTop, 32, 32, 16, UiPainter.Muted);
        painter.Text(surface, user.AsSpan(0, Math.Min(1, user.Length)), left + (32 - glyphWidth) / 2, badgeTop + (32 - glyphHeight) / 2, glyphWidth);
        painter.Text(surface, user, left + 44, footer + (FooterHeight - glyphHeight) / 2, power.Bounds.X - left - 56);
        menu.Draw(surface, painter, 0, 0, !popup.IsOpen);
        if (matches.Count == 0) painter.Text(surface, "Keine Programme gefunden", left + 12, appList.Bounds.Y + 12, inner - 24, UiPainter.Secondary);
        if (menuStatus.Length > 0)
        {
            var (line1, line2) = UiTileGrid.Wrap(menuStatus, Math.Max(1, inner / glyphWidth));
            painter.Text(surface, line1, left, HintTop, inner, UiPainter.Danger);
            if (line2.Length > 0) painter.Text(surface, line2, left, HintTop + glyphHeight, inner, UiPainter.Danger);
        }
        else if (matches.Count > 0) painter.Text(surface, "Rechtsklick: auf Desktop legen", left, HintTop, inner, UiPainter.Secondary);
        popup.Draw(surface);
    }

    // Schliesst auch das Lautstaerkefeld; beide Ausklapper sind nie zugleich offen.
    private bool CloseNetworkFlyout()
    {
        if (!networkFlyoutOpen && !volumeOpen) return false;
        // Beim Schliessen waehrend des Ziehens: speichern und Ziehen beenden (PointerUp kommt nicht mehr an).
        if (volumeOpen) { volumeSlider.Handle(new(InputEventType.Reset)); if (volumeDirty) SaveVolume(); }
        networkFlyoutOpen = volumeOpen = false;
        sceneDirty = true;
        return true;
    }

    private void OpenVolume()
    {
        volumeSyncing = true;
        volumeSlider.Value = Preferences.Settings.Volume;
        volumeSyncing = false;
        volumeMute.Selected = Preferences.Settings.Muted;
        volumeSlider.Focused = true;
        volumeOpen = true;
        LayoutVolume();
        sceneDirty = true;
    }

    private void LayoutVolume()
    {
        var b = VolumeBounds;
        volumeSlider.Bounds = new(b.X + 16, b.Y + 40, b.Width - 32, 24);
        volumeMute.Bounds = new(b.X + 16, b.Y + 72, b.Width - 32, 32);
    }

    private void ToggleVolumeMute()
    {
        volumeMute.Selected = !volumeMute.Selected;
        audio?.Apply(volumeSlider.Value, volumeMute.Selected);
        SaveVolume();
    }

    private void SaveVolume()
    {
        volumeDirty = false;
        Preferences.ApplyDeferred(Preferences.Settings with { Volume = volumeSlider.Value, Muted = volumeMute.Selected });
        sceneDirty = true;
    }

    // Gibt true zurueck, wenn das Feld das Ereignis verbraucht hat; Klicks ausserhalb schliessen es und laufen weiter.
    private bool HandleVolume(InputEvent value)
    {
        LayoutVolume();
        if (value.Type is not (InputEventType.PointerDown or InputEventType.PointerUp or InputEventType.PointerMove or InputEventType.KeyDown)) return false;
        // Rechtsklick schliesst das Feld auch innerhalb (Bedienbarkeit D4-P3); HandleTray schliesst es.
        if (value.Type == InputEventType.PointerDown && (value.Button == PointerButtons.Right || !VolumeBounds.Contains(value.X, value.Y))) return false;
        volumeSlider.Handle(value);
        volumeMute.Handle(value);
        if (volumeDirty && value.Type is InputEventType.PointerUp or InputEventType.KeyDown) SaveVolume();
        sceneDirty = true;
        return value.Type != InputEventType.PointerMove;
    }

    private void RenderVolume(PixelSurface surface)
    {
        LayoutVolume();
        var b = VolumeBounds;
        UiPainter.RoundFrame(surface, b.X, b.Y, b.Width, b.Height, 12, 1, UiPainter.Border, UiPainter.Background);
        painter.Text(surface, "Lautstärke " + volumeSlider.Value, b.X + 16, b.Y + 12, b.Width - 32, UiPainter.Foreground);
        volumeSlider.Draw(surface, painter, 0, 0, true);
        volumeMute.Draw(surface, painter, 0, 0, true);
    }

    public bool OpenSoundSettings()
    {
        if (!OpenSettings("ton")) return false;
        sceneDirty = true;
        return true;
    }
}
