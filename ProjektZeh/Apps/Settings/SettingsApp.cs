using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

internal sealed class SettingsApp : IApplication
{
    public const int DisplayPage = 0;
    public const int PersonalizationPage = 1;
    /// <summary>Nur in der Liste, wenn ein Administrator die Einstellungen oeffnet.</summary>
    public const int LoginPage = 2;
    private const int SidebarWidth = 320;
    private const int PreviewWidth = 192;
    private const int PreviewHeight = 108;
    private readonly UiPainter painter;
    private readonly DesktopPreferences preferences;
    private readonly DisplaySettings? display;
    private readonly Func<long> clock;
    private readonly LoginPreferences? loginPreferences;
    private readonly UserSession? actor;
    private readonly KontoPage? kontoPage;
    private readonly bool hasLoginPage;
    private readonly UiButton loginLight;
    internal readonly UiButton loginDark;
    private readonly UiButton[] loginAccents = new UiButton[UiPainter.AccentNames.Length];
    internal readonly UiButton[] loginWallpapers = new UiButton[WallpaperImage.BuiltInNames.Length];
    internal readonly UiButton[] widgetToggles = new UiButton[LoginWidget.All.Length];
    internal readonly UiButton[] widgetUp = new UiButton[LoginWidget.All.Length];
    private readonly UiTextBox greeting;
    private readonly UiButton saveGreeting;
    private string loginStatus = "";
    private bool loginError;
    private readonly UiPanel panel = new();
    private readonly UiList pages = new() { RowPadding = 12, Framed = false };
    private readonly UiList modes = new();
    private readonly UiButton apply;
    private readonly UiButton keep;
    private readonly UiButton revert;
    private readonly UiButton light;
    private readonly UiButton dark;
    private readonly UiButton[] accents = new UiButton[UiPainter.AccentNames.Length];
    private readonly UiButton[] wallpapers = new UiButton[WallpaperImage.BuiltInNames.Length];
    private readonly UiTextBox imagePath;
    private readonly UiButton loadImage;
    private readonly int[][] previews = new int[WallpaperImage.BuiltInNames.Length][];
    private int previewRevision = -1;
    private int previewWidth;
    private int previewHeight;
    private int width = 1198;
    private int height = 780;
    private string displayError = "";
    private DisplayMode? shownMode;

    public SettingsApp(UiPainter painter, DesktopPreferences preferences, DisplaySettings? display, Func<long> clock,
        LoginPreferences? loginPreferences = null, UserSession? actor = null, KontoDienst? konto = null)
    {
        this.painter = painter;
        this.preferences = preferences;
        this.display = display;
        this.clock = clock;
        this.loginPreferences = loginPreferences;
        this.actor = actor;
        bool loginPage = loginPreferences != null && actor != null && loginPreferences.CanEdit(actor);
        hasLoginPage = loginPage;
        var names = new System.Collections.Generic.List<string> { "Anzeige", "Personalisierung" };
        if (loginPage) names.Add("Anmeldebildschirm");
        if (konto != null) { kontoPage = new(painter, konto); names.Add("Konto"); }
        pages.SetItems(names.ToArray());
        loginLight = new("Hell", () => ChangeLogin(Login with { Dark = false }));
        loginDark = new("Dunkel", () => ChangeLogin(Login with { Dark = true }));
        for (int index = 0; index < loginAccents.Length; index++)
        {
            int accent = index;
            loginAccents[index] = new(UiPainter.AccentNames[index], () => ChangeLogin(Login with { Accent = accent }));
        }
        for (int index = 0; index < loginWallpapers.Length; index++)
        {
            int wallpaper = index;
            loginWallpapers[index] = new(WallpaperImage.BuiltInNames[index], () => ChangeLogin(Login with { Wallpaper = wallpaper }));
        }
        for (int index = 0; index < widgetToggles.Length; index++)
        {
            string id = LoginWidget.All[index].Id;
            widgetToggles[index] = new(LoginWidget.All[index].Title, () => ToggleWidget(id));
            widgetUp[index] = new("Hoch", () => MoveWidgetUp(id));
        }
        greeting = new UiTextBox(LoginSettings.MaximumGreeting, painter: painter);
        greeting.SetText(Login.Greeting);
        saveGreeting = new("Uebernehmen", () => ChangeLogin(Login with { Greeting = greeting.Text }));
        greeting.Submitted = () => ChangeLogin(Login with { Greeting = greeting.Text });
        apply = new("Uebernehmen", ApplyMode) { Primary = true };
        keep = new("Beibehalten", KeepMode) { Primary = true };
        revert = new("Zuruecknehmen", () => display?.Revert());
        light = new("Hell", () => Change(preferences.Settings with { Dark = false }));
        dark = new("Dunkel", () => Change(preferences.Settings with { Dark = true }));
        for (int index = 0; index < accents.Length; index++)
        {
            int accent = index;
            accents[index] = new(UiPainter.AccentNames[index], () => Change(preferences.Settings with { Accent = accent }));
        }
        for (int index = 0; index < wallpapers.Length; index++)
        {
            int wallpaper = index;
            wallpapers[index] = new(WallpaperImage.BuiltInNames[index], () => Change(preferences.Settings with { Wallpaper = wallpaper }));
        }
        imagePath = new UiTextBox(240, painter: painter);
        imagePath.SetText(preferences.Settings.Image.Length > 0 ? preferences.Settings.Image : "/data/hintergrund.bmp");
        loadImage = new("Laden", () => preferences.UseImage(imagePath.Text));
        imagePath.Submitted = () => preferences.UseImage(imagePath.Text);
        if (display != null)
        {
            var labels = new string[display.Modes.Length];
            for (int index = 0; index < labels.Length; index++) labels[index] = display.Modes[index].ToString();
            modes.SetItems(labels);
            modes.Select(Array.IndexOf(display.Modes, display.Current));
            shownMode = display.Current;
        }
        panel.Add(pages);
        foreach (var control in new UiControl[] { modes, apply, keep, revert, light, dark }) panel.Add(control);
        foreach (var control in accents) panel.Add(control);
        foreach (var control in wallpapers) panel.Add(control);
        panel.Add(imagePath);
        panel.Add(loadImage);
        foreach (var control in new UiControl[] { loginLight, loginDark, greeting, saveGreeting }) panel.Add(control);
        foreach (var control in loginAccents) panel.Add(control);
        foreach (var control in loginWallpapers) panel.Add(control);
        foreach (var control in widgetToggles) panel.Add(control);
        foreach (var control in widgetUp) panel.Add(control);
        if (kontoPage != null) foreach (var control in kontoPage.Controls) panel.Add(control);
        Layout(width, height);
        UpdateState();
    }

    internal KontoPage? Konto => kontoPage;
    public int Page => pages.SelectedIndex;
    private bool OnKonto => kontoPage != null && Page == pages.Count - 1;
    private bool OnLoginPage => hasLoginPage && Page == LoginPage;

    public void Start() { }
    public void Update(long milliseconds) => kontoPage?.Update();
    public void Resize(int newWidth, int newHeight) => Layout(newWidth, newHeight);

    public void Handle(InputEvent value)
    {
        UpdateState();
        panel.Handle(value);
        UpdateState();
    }

    private void Change(DesktopSettings settings) => preferences.Apply(settings);

    private LoginSettings Login => loginPreferences?.Settings ?? new LoginSettings();

    private void ChangeLogin(LoginSettings settings)
    {
        if (loginPreferences == null || actor == null) return;
        var result = loginPreferences.Apply(actor, settings);
        loginError = !result.IsOK();
        loginStatus = loginError ? "Speichern fehlgeschlagen: " + result.Message : "Gespeichert.";
    }

    private void ToggleWidget(string id)
    {
        var list = new System.Collections.Generic.List<string>(Login.Widgets);
        if (!list.Remove(id)) list.Add(id);
        ChangeLogin(Login with { Widgets = list.ToArray() });
    }

    private void MoveWidgetUp(string id)
    {
        var list = new System.Collections.Generic.List<string>(Login.Widgets);
        int at = list.IndexOf(id);
        if (at <= 0) return;
        (list[at - 1], list[at]) = (list[at], list[at - 1]);
        ChangeLogin(Login with { Widgets = list.ToArray() });
    }

    private void ApplyMode()
    {
        if (display == null || modes.SelectedIndex < 0) return;
        var result = display.Apply(display.Modes[modes.SelectedIndex], clock());
        displayError = result.IsOK() ? "" : result.Message;
    }

    private void KeepMode()
    {
        if (display is not { Pending: true }) return;
        display.Confirm();
        Change(preferences.Settings with { Width = display.Current.Width, Height = display.Current.Height, DisplayConfirmed = true });
    }

    // Steuerelemente der verborgenen Seite sind deaktiviert und erhalten weder Fokus noch Klicks.
    private void UpdateState()
    {
        if (display != null && shownMode != display.Current)
        {
            modes.Select(Array.IndexOf(display.Modes, display.Current));
            shownMode = display.Current;
        }
        bool displayPage = Page == DisplayPage, personal = Page == PersonalizationPage, onLogin = OnLoginPage;
        bool pending = display?.Pending == true;
        modes.Enabled = displayPage && display?.CanSwitch == true && !pending;
        apply.Enabled = modes.Enabled;
        keep.Enabled = revert.Enabled = displayPage && pending;
        var settings = preferences.Settings;
        light.Enabled = dark.Enabled = imagePath.Enabled = loadImage.Enabled = personal;
        light.Selected = !settings.Dark;
        dark.Selected = settings.Dark;
        for (int index = 0; index < accents.Length; index++)
        {
            accents[index].Enabled = personal;
            accents[index].Selected = settings.Accent == index;
            accents[index].Swatch = UiPainter.AccentPreview(index);
        }
        for (int index = 0; index < wallpapers.Length; index++)
        {
            wallpapers[index].Enabled = personal;
            wallpapers[index].Selected = settings.Wallpaper == index;
        }
        kontoPage?.UpdateState(OnKonto);
        var login = Login;
        loginLight.Enabled = loginDark.Enabled = greeting.Enabled = saveGreeting.Enabled = onLogin;
        loginLight.Selected = !login.Dark;
        loginDark.Selected = login.Dark;
        for (int index = 0; index < loginAccents.Length; index++)
        {
            loginAccents[index].Enabled = onLogin;
            loginAccents[index].Selected = login.Accent == index;
            loginAccents[index].Swatch = UiPainter.AccentPreview(index);
        }
        for (int index = 0; index < loginWallpapers.Length; index++)
        {
            loginWallpapers[index].Enabled = onLogin;
            loginWallpapers[index].Selected = login.Wallpaper == index;
        }
        for (int index = 0; index < widgetToggles.Length; index++)
        {
            int order = Array.IndexOf(login.Widgets, LoginWidget.All[index].Id);
            widgetToggles[index].Enabled = onLogin;
            widgetToggles[index].Selected = order >= 0;
            widgetUp[index].Enabled = onLogin && order > 0;
        }
    }

    public void Draw(PixelSurface surface, int x, int y, int newWidth, int newHeight, bool active)
    {
        Layout(newWidth, newHeight);
        UpdateState();
        surface.FillRectangle(x, y, SidebarWidth, height, UiPainter.Panel);
        surface.FillRectangle(x + SidebarWidth, y, 1, height, UiPainter.Border);
        surface.FillRectangle(x + SidebarWidth + 1, y, width - SidebarWidth - 1, height, UiPainter.Background);
        pages.Draw(surface, painter, x, y, active);
        int left = x + SidebarWidth + 24, inner = width - SidebarWidth - 48;
        painter.Text(surface, Page == DisplayPage ? "Anzeige" : OnLoginPage ? "Anmeldebildschirm" : OnKonto ? "Konto" : "Personalisierung", left, y + 20, inner, UiPainter.Accent);
        if (Page == DisplayPage) DrawDisplay(surface, x, y, left, inner, active);
        else if (OnLoginPage) DrawLogin(surface, x, y, left, inner, active);
        else if (OnKonto) kontoPage!.Draw(surface, x, y, left - x, inner, active);
        else DrawPersonalization(surface, x, y, left, inner, active);
        bool onLogin = OnLoginPage, error = OnKonto ? kontoPage!.IsError : onLogin ? loginError : preferences.StatusIsError;
        painter.Paragraph(surface, OnKonto ? kontoPage!.Status : onLogin ? loginStatus : preferences.Status, left, y + StatusTop, inner,
            error ? UiPainter.Danger : UiPainter.Secondary);
    }

    private void DrawDisplay(PixelSurface surface, int x, int y, int left, int inner, bool active)
    {
        int line = painter.GlyphHeight + 8;
        if (display == null)
        {
            painter.Paragraph(surface, "Anzeigeinformationen sind in dieser Umgebung nicht verfuegbar.", left, y + modes.Bounds.Y, inner, UiPainter.Secondary);
            return;
        }
        painter.Text(surface, "Aufloesung", left, y + modes.Bounds.Y - line, inner, UiPainter.Secondary);
        if (display.CanSwitch)
        {
            modes.Draw(surface, painter, x, y, active);
            apply.Draw(surface, painter, x, y, active);
        }
        else
        {
            painter.Text(surface, display.Current.ToString(), left, y + modes.Bounds.Y, inner);
            painter.Paragraph(surface, "Der Anzeigetreiber meldet nur diese Aufloesung und kann sie nicht zur Laufzeit wechseln.",
                left, y + modes.Bounds.Y + line, inner, UiPainter.Secondary);
        }
        int top = y + apply.Bounds.Y + apply.Bounds.Height + 20;
        painter.Text(surface, display.Pending ? "Aktiv: " + display.Current + " - Bestaetigung ausstehend" : "Aktiv: " + display.Current,
            left, top, inner, display.Pending ? UiPainter.Warning : UiPainter.Foreground);
        if (display.Pending)
        {
            keep.Draw(surface, painter, x, y, active);
            revert.Draw(surface, painter, x, y, active);
            painter.Text(surface, $"Ohne Bestaetigung Rueckkehr in {display.SecondsLeft(clock())} s", left,
                y + keep.Bounds.Y + keep.Bounds.Height + 12, inner, UiPainter.Secondary);
        }
        else if (displayError.Length > 0 || display.Status.Length > 0)
            painter.Paragraph(surface, displayError.Length > 0 ? displayError : display.Status, left, top + line, inner,
                displayError.Length > 0 ? UiPainter.Danger : UiPainter.Secondary);
    }

    private void DrawPersonalization(PixelSurface surface, int x, int y, int left, int inner, bool active)
    {
        int line = painter.GlyphHeight + 8;
        painter.Text(surface, "Farbschema", left, y + light.Bounds.Y - line, inner, UiPainter.Secondary);
        light.Draw(surface, painter, x, y, active);
        dark.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Akzentfarbe: " + UiPainter.AccentNames[preferences.Settings.Accent], left, y + accents[0].Bounds.Y - line, inner, UiPainter.Secondary);
        foreach (var button in accents) button.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Hintergrund", left, y + wallpapers[0].Bounds.Y - previewHeight - 8 - line, inner, UiPainter.Secondary);
        PreparePreviews();
        for (int index = 0; index < wallpapers.Length; index++)
        {
            var bounds = wallpapers[index].Bounds;
            surface.DrawPixels(previews[index], x + bounds.X, y + bounds.Y - previewHeight - 8, previewWidth, previewHeight);
            wallpapers[index].Draw(surface, painter, x, y, active);
        }
        painter.Text(surface, "Eigenes Bild (BMP, 24/32 Bit, max. 4 Megapixel, 16 MiB)", left, y + imagePath.Bounds.Y - line, inner, UiPainter.Secondary);
        imagePath.Draw(surface, painter, x, y, active);
        loadImage.Draw(surface, painter, x, y, active);
    }

    private void DrawLogin(PixelSurface surface, int x, int y, int left, int inner, bool active)
    {
        int line = painter.GlyphHeight + 4;
        loginLight.Draw(surface, painter, x, y, active);
        loginDark.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Akzentfarbe: " + UiPainter.AccentNames[Login.Accent], left, y + loginAccents[0].Bounds.Y - line, inner, UiPainter.Secondary);
        foreach (var button in loginAccents) button.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Hintergrund", left, y + loginWallpapers[0].Bounds.Y - line, inner, UiPainter.Secondary);
        foreach (var button in loginWallpapers) button.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Widgets und Reihenfolge", left, y + widgetToggles[0].Bounds.Y - line, inner, UiPainter.Secondary);
        for (int index = 0; index < widgetToggles.Length; index++)
        {
            widgetToggles[index].Draw(surface, painter, x, y, active);
            widgetUp[index].Draw(surface, painter, x, y, active);
        }
        painter.Text(surface, "Begruessung (max. 80 Zeichen)", left, y + greeting.Bounds.Y - line, inner, UiPainter.Secondary);
        greeting.Draw(surface, painter, x, y, active);
        saveGreeting.Draw(surface, painter, x, y, active);
    }

    // Vorschauen nur bei Theme-/Groessenwechsel neu berechnen, nicht pro Bild.
    private void PreparePreviews()
    {
        int targetWidth = Math.Min(PreviewWidth, wallpapers[0].Bounds.Width);
        int targetHeight = targetWidth * PreviewHeight / PreviewWidth;
        if (previewRevision == preferences.Revision && targetWidth == previewWidth && previews[0] != null) return;
        previewWidth = targetWidth;
        previewHeight = targetHeight;
        for (int index = 0; index < previews.Length; index++)
        {
            if (previews[index]?.Length != previewWidth * previewHeight) previews[index] = new int[previewWidth * previewHeight];
            WallpaperImage.Create(previews[index], previewWidth, previewHeight, index, preferences.Settings.Dark, UiPainter.Accent);
        }
        previewRevision = preferences.Revision;
    }

    private void Layout(int newWidth, int newHeight)
    {
        width = newWidth;
        height = newHeight;
        int line = painter.GlyphHeight + 8;
        int control = painter.GlyphHeight + 16;
        int left = SidebarWidth + 24, inner = Math.Max(1, width - SidebarWidth - 48);
        pages.Bounds = new(12, 12, SidebarWidth - 24, Math.Max(48, height - 24));
        int top = 20 + painter.GlyphHeight + 24 + line;
        modes.Bounds = new(left, top, Math.Min(inner, 420), 4 * (painter.GlyphHeight + 4) + 8);
        apply.Bounds = new(left, modes.Bounds.Y + modes.Bounds.Height + 12, Math.Min(inner, 260), control);
        int pendingTop = apply.Bounds.Y + apply.Bounds.Height + 20 + line;
        int half = Math.Min(260, (inner - 12) / 2);
        keep.Bounds = new(left, pendingTop, half, control);
        revert.Bounds = new(left + half + 12, pendingTop, half, control);

        light.Bounds = new(left, top, Math.Min(200, (inner - 12) / 2), control);
        dark.Bounds = new(left + light.Bounds.Width + 12, top, light.Bounds.Width, control);
        int swatchTop = top + control + 16 + line;
        int swatch = Math.Min(control, (inner - 5 * 12) / accents.Length);
        for (int index = 0; index < accents.Length; index++) accents[index].Bounds = new(left + index * (swatch + 12), swatchTop, swatch, swatch);
        int cell = Math.Min(PreviewWidth, (inner - 3 * 16) / wallpapers.Length);
        int buttonTop = swatchTop + swatch + 16 + line + cell * PreviewHeight / PreviewWidth + 8;
        for (int index = 0; index < wallpapers.Length; index++) wallpapers[index].Bounds = new(left + index * (cell + 16), buttonTop, cell, control);
        int imageTop = buttonTop + control + 16 + line;
        int button = Math.Min(160, inner / 3);
        imagePath.Bounds = new(left, imageTop, inner - button - 12, control);
        loadImage.Bounds = new(left + inner - button, imageTop, button, control);
        LayoutLogin(left, inner, line, control);
        kontoPage?.Layout(left, inner);
    }

    // Kompakt: Steuerelemente nur eine Zeile hoch, Widgets zweispaltig, damit alles ueber der Statuszeile (StatusTop) bleibt.
    private void LayoutLogin(int left, int inner, int line, int control)
    {
        int row = painter.GlyphHeight + 8, gap = 4, label = painter.GlyphHeight + 4;
        int top = 20 + painter.GlyphHeight + 8;
        loginLight.Bounds = new(left, top, Math.Min(200, (inner - 12) / 2), row);
        loginDark.Bounds = new(left + loginLight.Bounds.Width + 12, top, loginLight.Bounds.Width, row);
        int swatchTop = top + row + gap + label;
        int swatch = Math.Min(row, (inner - 5 * 12) / loginAccents.Length);
        for (int index = 0; index < loginAccents.Length; index++) loginAccents[index].Bounds = new(left + index * (swatch + 12), swatchTop, swatch, swatch);
        int wallTop = swatchTop + swatch + gap + label;
        int wallX = left, wallText = 0, wallGaps = (loginWallpapers.Length - 1) * 12;
        foreach (var name in WallpaperImage.BuiltInNames) wallText += name.Length * painter.GlyphWidth + 24;
        for (int index = 0; index < loginWallpapers.Length; index++)
        {
            // Breite nach Beschriftung (Text + 2 x 12 px Rand); nur bei zu schmalem Fenster anteilig verkleinert (shortcut: dann gekuerzt).
            int w = WallpaperImage.BuiltInNames[index].Length * painter.GlyphWidth + 24;
            if (wallText + wallGaps > inner) w = w * (inner - wallGaps) / wallText;
            loginWallpapers[index].Bounds = new(wallX, wallTop, w, row);
            wallX += w + 12;
        }
        int rowTop = wallTop + row + gap + label;
        int column = (inner - 12) / 2, up = Math.Min(column / 3, 4 * painter.GlyphWidth + 24), toggle = column - up - 8;
        for (int index = 0; index < widgetToggles.Length; index++)
        {
            int cx = left + index % 2 * (column + 12), rowY = rowTop + index / 2 * (row + gap);
            widgetToggles[index].Bounds = new(cx, rowY, toggle, row);
            widgetUp[index].Bounds = new(cx + toggle + 8, rowY, up, row);
        }
        int greetingTop = rowTop + (widgetToggles.Length + 1) / 2 * (row + gap) + label;
        int button = Math.Max(Math.Min(160, inner / 3), "Uebernehmen".Length * painter.GlyphWidth + 24);
        greeting.Bounds = new(left, greetingTop, inner - button - 12, row);
        saveGreeting.Bounds = new(left + inner - button, greetingTop, button, row);
    }

    // Oberkante der Statuszeile; Bedienelemente muessen darueber enden.
    internal bool LoginErrorShown => loginError;
    internal string LoginStatusText => loginStatus;
    internal int StatusTop => height - 2 * (painter.GlyphHeight + 4) - 12;

    internal System.Collections.Generic.IEnumerable<UiRect> LoginControlBounds()
    {
        var all = new System.Collections.Generic.List<UiControl> { loginLight, loginDark, greeting, saveGreeting };
        all.AddRange(loginAccents); all.AddRange(loginWallpapers); all.AddRange(widgetToggles); all.AddRange(widgetUp);
        foreach (var control in all) yield return control.Bounds;
    }

    public void Close() { kontoPage?.Close(); panel.Handle(new(InputEventType.Reset)); }
}
