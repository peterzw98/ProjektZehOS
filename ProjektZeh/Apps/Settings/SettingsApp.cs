using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Fenster „Einstellungen“: Seitenleiste, Ueberschrift, Statuszeile und ein UiPanel; den Inhalt liefern die Seiten (Bedienbarkeit S0).
/// Neue Seiten aendern diese Datei nicht: Sie fuellen ihre Huelle unter Pages/.
/// </summary>
internal sealed class SettingsApp : IApplication
{
    /// <summary>Ohne Angabe die Seite „Anzeige“ (SE8), auch fuer „Aufloesung wartet auf Bestaetigung“.</summary>
    public const string DefaultPage = "anzeige";
    private const int SidebarWidth = 320;
    private readonly UiPainter painter;
    private readonly SettingsPage[] all;
    private readonly SettingsPage[] shown;
    private readonly UiPanel panel = new();
    // RowPadding 8 statt 12, damit vierzehn Eintraege oefter ohne Rollen passen.
    private readonly UiList pages = new() { RowPadding = 8, Framed = false };
    private UiRect area;
    private int width = 1198;
    private int height = 780;

    public SettingsApp(UiPainter painter, DesktopPreferences preferences, DisplaySettings? display, Func<long> clock,
        SettingsServices? services = null, string? page = null)
    {
        this.painter = painter;
        services ??= new();
        // Feste Reihenfolge der Seitenleiste (Vertrag S0); unsichtbare Seiten fehlen darin.
        all =
        [
            new SystemPage(services, clock),
            new KontoPage(painter, services.Konto),
            new DisplayPage(preferences, display, clock),
            new PersonalizationPage(painter, preferences, services),
            new AccessibilityPage(preferences),
            new TaskbarPage(services, preferences),
            new SoundPage(preferences, services.Audio),
            new NetworkPage(services, painter),
            new TimePage(services, painter),
            new StoragePage(services, painter),
            new UpdatesPage(services, painter),
            new UsersPage(services, painter),
            new LoginPage(painter, services.Login, services.Actor),
            new ShortcutsPage(painter),
        ];
        shown = Array.FindAll(all, item => item.Visible);
        var names = new string[shown.Length];
        for (int index = 0; index < names.Length; index++) names[index] = shown[index].Title;
        pages.SetItems(names);
        panel.Add(pages);
        foreach (var item in shown)
            foreach (var control in item.Controls)
                if (item.ScrollView is { } view) panel.Add(control, view);
                else panel.Add(control);
        Select(DefaultPage);
        if (page != null) Select(page);
        Layout(width, height);
        Refresh();
    }

    private SettingsPage Active => shown[Math.Clamp(pages.SelectedIndex, 0, shown.Length - 1)];
    /// <summary>Id der gewaehlten Seite.</summary>
    public string PageId => Active.Id;
    public bool CapturesEscape => Active.CapturesEscape;

    /// <summary>Waehlt eine sichtbare Seite; unbekannte oder unsichtbare Id: keine Aenderung.</summary>
    public void Select(string id)
    {
        int index = Array.FindIndex(shown, item => item.Id == id);
        if (index < 0) return;
        pages.Select(index);
        Refresh();
    }

    /// <summary>Fuer Tests: app.PageOf&lt;LoginPage&gt;().loginDark.</summary>
    internal T PageOf<T>() where T : SettingsPage
    {
        foreach (var item in all)
            if (item is T found) return found;
        throw new InvalidOperationException(typeof(T).Name + " fehlt.");
    }

    /// <summary>Fuer Tests: alle Seiten in Vertragsreihenfolge, auch unsichtbare.</summary>
    internal string[] AllIds() => Array.ConvertAll(all, item => item.Id);

    internal string[] SidebarIds()
    {
        var ids = new string[shown.Length];
        for (int index = 0; index < ids.Length; index++) ids[index] = shown[index].Id;
        return ids;
    }

    public void Start() { }

    // Eine laufende Update-Installation laesst sich nicht abbrechen: Schliessen, Abmelden und Herunterfahren fragen vorher (G1).
    public bool HasUnsavedWork => PageOf<UpdatesPage>().Installing;
    // Die Meldung zeichnet nur die aktive Seite: bei laufender Installation vorher auf Updates wechseln, sonst bleibt die Sperre stumm.
    public bool RequestClose()
    {
        if (HasUnsavedWork) Select(PageOf<UpdatesPage>().Id);
        return PageOf<UpdatesPage>().RequestClose();
    }

    public void Update(long milliseconds)
    {
        foreach (var item in all) item.Update(milliseconds);
    }

    public void Resize(int newWidth, int newHeight) => Layout(newWidth, newHeight);

    public void Handle(InputEvent value)
    {
        Refresh();
        if (!Active.Handle(value)) panel.Handle(value);
        Refresh();
    }

    // Steuerelemente verborgener Seiten sind deaktiviert und erhalten weder Fokus noch Klicks.
    private void Refresh()
    {
        var active = Active;
        foreach (var item in shown) item.Refresh(item == active);
    }

    public void Draw(PixelSurface surface, int x, int y, int newWidth, int newHeight, bool active)
    {
        Layout(newWidth, newHeight);
        Refresh();
        surface.FillRectangle(x, y, SidebarWidth, height, UiPainter.Panel);
        surface.FillRectangle(x + SidebarWidth, y, 1, height, UiPainter.Border);
        surface.FillRectangle(x + SidebarWidth + 1, y, width - SidebarWidth - 1, height, UiPainter.Background);
        pages.Draw(surface, painter, x, y, active);
        var current = Active;
        int left = x + area.X, inner = width - SidebarWidth - 48;
        painter.Text(surface, current.Title, left, y + 20, inner, UiPainter.Accent);
        current.Draw(surface, painter, x, y, area, active);
        painter.Paragraph(surface, current.Status, left, y + StatusTop, inner, current.StatusIsError ? UiPainter.Danger : UiPainter.Secondary);
    }

    private void Layout(int newWidth, int newHeight)
    {
        width = newWidth;
        height = newHeight;
        pages.Bounds = new(12, 12, SidebarWidth - 24, Math.Max(48, height - 24));
        // Rechts der Seitenleiste, unter der Ueberschrift, bis ueber die Statuszeile.
        int top = 20 + painter.GlyphHeight + 8;
        area = new(SidebarWidth + 24, top, Math.Max(1, width - SidebarWidth - 48), Math.Max(1, StatusTop - top));
        foreach (var item in shown) item.Layout(area, painter);
    }

    /// <summary>Oberkante der Statuszeile; Bedienelemente muessen darueber enden.</summary>
    internal int StatusTop => height - 2 * (painter.GlyphHeight + 4) - 12;

    public void Close()
    {
        foreach (var item in all) item.Close();
        panel.Handle(new(InputEventType.Reset));
    }
}
