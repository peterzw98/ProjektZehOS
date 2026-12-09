using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Security;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Anmeldebildschirm“: nur fuer Administratoren; Farben, Hintergrund, Widgets und Begruessung des Anmeldebilds.</summary>
internal sealed class LoginPage : SettingsPage
{
    private readonly LoginPreferences? loginPreferences;
    private readonly UserSession? actor;
    private readonly bool visible;
    private readonly UiButton loginLight;
    internal readonly UiButton loginDark;
    private readonly UiButton[] loginAccents = new UiButton[UiPainter.AccentNames.Length];
    internal readonly UiButton[] loginWallpapers = new UiButton[WallpaperImage.BuiltInNames.Length];
    internal readonly UiButton[] widgetToggles = new UiButton[LoginWidget.All.Length];
    internal readonly UiButton[] widgetUp = new UiButton[LoginWidget.All.Length];
    private readonly UiTextBox greeting;
    private readonly UiButton saveGreeting;
    private readonly UiControl[] controls;
    private string loginStatus = "";
    private bool loginError;

    public LoginPage(UiPainter painter, LoginPreferences? loginPreferences, UserSession? actor)
    {
        this.loginPreferences = loginPreferences;
        this.actor = actor;
        visible = loginPreferences != null && actor != null && loginPreferences.CanEdit(actor);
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
        controls = [loginLight, loginDark, greeting, saveGreeting, .. loginAccents, .. loginWallpapers, .. widgetToggles, .. widgetUp];
    }

    public override string Id => "anmeldung";
    public override string Title => "Anmeldebildschirm";
    /// <summary>Nur, wenn ein Administrator die Einstellungen oeffnet.</summary>
    public override bool Visible => visible;
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => loginStatus;
    public override bool StatusIsError => loginError;
    internal bool LoginErrorShown => loginError;
    internal string LoginStatusText => loginStatus;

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
        var list = new List<string>(Login.Widgets);
        if (!list.Remove(id)) list.Add(id);
        ChangeLogin(Login with { Widgets = list.ToArray() });
    }

    private void MoveWidgetUp(string id)
    {
        var list = new List<string>(Login.Widgets);
        int at = list.IndexOf(id);
        if (at <= 0) return;
        (list[at - 1], list[at]) = (list[at], list[at - 1]);
        ChangeLogin(Login with { Widgets = list.ToArray() });
    }

    public override void Refresh(bool active)
    {
        var login = Login;
        loginLight.Enabled = loginDark.Enabled = greeting.Enabled = saveGreeting.Enabled = active;
        loginLight.Selected = !login.Dark;
        loginDark.Selected = login.Dark;
        for (int index = 0; index < loginAccents.Length; index++)
        {
            loginAccents[index].Enabled = active;
            loginAccents[index].Selected = login.Accent == index;
            loginAccents[index].Swatch = UiPainter.AccentPreview(index);
        }
        for (int index = 0; index < loginWallpapers.Length; index++)
        {
            loginWallpapers[index].Enabled = active;
            loginWallpapers[index].Selected = login.Wallpaper == index;
        }
        for (int index = 0; index < widgetToggles.Length; index++)
        {
            int order = Array.IndexOf(login.Widgets, LoginWidget.All[index].Id);
            widgetToggles[index].Enabled = active;
            widgetToggles[index].Selected = order >= 0;
            widgetUp[index].Enabled = active && order > 0;
        }
    }

    // Kompakt: Steuerelemente nur eine Zeile hoch, Widgets zweispaltig, damit alles ueber der Statuszeile bleibt.
    public override void Layout(UiRect area, UiPainter painter)
    {
        int left = area.X, inner = area.Width;
        int row = painter.GlyphHeight + 8, gap = 4, label = painter.GlyphHeight + 4;
        int top = area.Y;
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
            // Breite nach Beschriftung (Text + 2 x 12 px Rand); nur bei zu schmalem Fenster anteilig verkleinert (dann gekuerzt).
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

    internal IEnumerable<UiRect> ControlBounds()
    {
        foreach (var control in controls) yield return control.Bounds;
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = x + area.X, inner = area.Width;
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
}
