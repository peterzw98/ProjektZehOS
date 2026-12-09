using System;
using System.Collections.Generic;
using System.Threading;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Scheduling;
using ProjektZeh.Packages;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Packages;

/// <summary>
/// Fenster „Apps“ (Bedienbarkeit S6/S7): Reiter „Installiert“ (beide Bestaende, „Entfernen“ nach Rueckfrage) und „Verfuegbar“ (Katalog,
/// „Installieren“, „Alle aktualisieren“, Fortschritt, „Abbrechen“). Ohne Administratorrechte zeigt es nur an; alle aendernden Knoepfe fehlen dann. Rechte wie die Shell (Befehl pkg, Rolle) bei jeder Aktion.
/// </summary>
internal sealed class PackageManagerApp : IApplication
{
    private readonly UiPainter painter;
    private readonly PackageOperations packages;
    private readonly SettingsServices services;
    private readonly bool administrator;
    // Katalog wie Shell „pkg update“: Admin, Befehl pkg erlaubt, Build mit Paketschluessel; sonst fehlt der Reiter.
    private readonly bool catalogAllowed;
    private readonly UiPanel installedPanel = new();
    private readonly UiPanel availablePanel = new();
    private readonly UiButton[] tabButtons = new UiButton[4];
    private readonly UiJob job;
    private readonly UiConfirm confirm;
    internal readonly UiList list = new();
    internal readonly UiButton? remove;
    internal readonly UiList catalogList = new();
    internal readonly UiButton refresh;
    internal readonly UiButton? install;
    internal readonly UiButton? upgrade;
    internal readonly UiButton cancel;
    private CatalogEntry2[]? catalog;
    private PackageProgress? progress;
    private int tab;
    private InstalledItem[] items = [];
    private bool closeRequested;
    private int width = 800, height = 560;

    public PackageManagerApp(UiPainter painter, PackageOperations packages, SettingsServices services)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(services);
        this.painter = painter;
        this.packages = packages;
        this.services = services;
        administrator = services.Accounts != null && services.Actor != null && services.Accounts.IsAdmin(services.Actor);
        catalogAllowed = administrator && packages.Store.HasTrust && services.Authorize("pkg").IsOK();
        job = new UiJob(services.Tasks);
        confirm = new UiConfirm(painter);
        for (int page = 0; page < 2; page++)
        {
            var target = page == 0 ? installedPanel : availablePanel;
            tabButtons[2 * page] = new("Installiert", () => Show(0)) { Selected = page == 0 };
            tabButtons[2 * page + 1] = new("Verfuegbar", () => Show(1)) { Selected = page == 1 };
            target.Add(tabButtons[2 * page]);
            if (catalogAllowed) target.Add(tabButtons[2 * page + 1]);
        }
        installedPanel.Add(list);
        availablePanel.Add(catalogList);
        refresh = new("Aktualisieren", LoadCatalog);
        cancel = new("Abbrechen", () => job.Cancel());
        availablePanel.Add(refresh);
        if (administrator)
        {
            remove = new("Entfernen", AskRemove);
            installedPanel.Add(remove);
            install = new("Installieren", Install);
            upgrade = new("Alle aktualisieren", UpgradeAll);
            availablePanel.Add(install);
            availablePanel.Add(upgrade);
        }
        availablePanel.Add(cancel);
        Load();
    }

    /// <summary>Statuszeile; Fehler in UiPainter.Danger.</summary>
    internal string Status { get; private set; } = "";
    internal bool StatusIsError { get; private set; }
    internal bool IsBusy => job.IsBusy;
    internal bool ConfirmOpen => confirm.IsOpen;
    internal InstalledItem[] Items => items;
    /// <summary>Katalogeintraege ohne Installierte; null, solange der Katalog nicht geladen ist.</summary>
    internal CatalogEntry2[]? Catalog => catalog;
    internal int Tab => tab;
    internal UiButton TabButton(int page) => tabButtons[tab * 2 + page];
    private UiPanel Page => tab == 0 ? installedPanel : availablePanel;

    public bool CapturesEscape => confirm.IsOpen;
    public bool IsCloseRequested => closeRequested;

    private void Report(string text, bool error) { Status = text; StatusIsError = error; }

    // Liest beide Bestaende von der Platte; nur beim Oeffnen und nach dem Entfernen, nicht je Bild.
    private void Load()
    {
        var read = packages.Installed();
        items = read.IsOK() ? read.Value! : [];
        if (!read.IsOK()) Report(read.Status.Message, true);
        else if (items.Length == 0) Report("Keine Pakete installiert.", false);
        list.SetItems(Array.ConvertAll(items, item => item.Native ? $"{item.Id}  {item.Version}" : $"{item.Id}  {item.Version}  (Wasm, startet nicht mehr)"));
        if (catalog != null) ShowCatalog(Array.FindAll(catalog, entry => Array.FindIndex(items, item => item.Native && item.Id == entry.Id) < 0));
    }

    private void ShowCatalog(CatalogEntry2[] entries)
    {
        catalog = entries;
        catalogList.SetItems(Array.ConvertAll(entries, entry => $"{entry.Id}  {entry.Version}  {Size(entry.ContentBytes)}"));
    }

    private static string Size(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024)} MiB" : $"{(bytes + 1023) / 1024} KiB";

    private void Show(int page)
    {
        if (job.IsBusy || confirm.IsOpen || page == tab || page == 1 && !catalogAllowed) return;
        tab = page;
        // Der Katalog kommt erst beim ersten Oeffnen des Reiters aus dem Netz.
        if (page == 1 && catalog == null) LoadCatalog();
    }

    private void LoadCatalog()
    {
        if (job.IsBusy || !Allowed()) return;
        StartJob("pkg update", "Lade Katalog ...", context => packages.Available(context.Token), result =>
        {
            if (result.IsOK()) { ShowCatalog(result.Value!); Report(result.Value!.Length == 0 ? "Keine Pakete verfuegbar." : "", false); }
            else Report(result.Status.Message, true);
        });
    }

    private void Install()
    {
        if (job.IsBusy || !Allowed()) return;
        int index = catalogList.SelectedIndex;
        if (catalog == null || index < 0 || index >= catalog.Length) { Report("Zuerst ein Paket waehlen.", true); return; }
        string id = catalog[index].Id;
        StartJob("pkg install", $"Installiere {id} ...", context => packages.Install([id], context.Token, Progress), Finished);
    }

    private void UpgradeAll()
    {
        if (job.IsBusy || !Allowed()) return;
        StartJob("pkg upgrade", "Aktualisiere ...", context => packages.UpgradeAll(context.Token, Progress), Finished);
    }

    private void Progress(PackageProgress value) => Volatile.Write(ref progress, value);

    private void Finished(ResultObject<string> result)
    {
        Report(result.IsOK() ? result.Value!.Replace('\n', ' ') : result.Status.Message, !result.IsOK());
        Load();
    }

    // Gemeinsamer Start: Fortschritt zuruecksetzen, Ergebnis und Ausnahme gehen in die Statuszeile, danach liest Load den Bestand neu.
    private void StartJob<T>(string name, string running, Func<BackgroundTaskContext, T> work, Action<T> done)
    {
        Volatile.Write(ref progress, null);
        var started = job.Start(name, work, result => { Volatile.Write(ref progress, null); done(result); },
            failure => { Volatile.Write(ref progress, null); Report(failure.Message, true); Load(); });
        if (!started.IsOK()) Report(started.Message, true);
        else if (job.IsBusy) Report(running, false);
    }

    // SE1: dieselben zwei Bedingungen wie die Shell (Befehlstabelle mit chperm, dann die Rolle).
    private bool Allowed()
    {
        var allowed = services.Authorize("pkg");
        if (!allowed.IsOK()) { Report(allowed.Message, true); return false; }
        if (services.Accounts!.IsAdmin(services.Actor!)) return true;
        Report("Paketverwaltung erfordert Administratorrechte.", true);
        return false;
    }

    private void AskRemove()
    {
        if (job.IsBusy || confirm.IsOpen) return;
        int index = list.SelectedIndex;
        if (index < 0 || index >= items.Length) { Report("Zuerst ein Paket waehlen.", true); return; }
        if (!Allowed()) return;
        var item = items[index];
        confirm.Ask("Paket entfernen", $"{item.Id} {item.Version} entfernen? Benutzerdaten bleiben erhalten.", "Entfernen", () => Remove(item.Id), danger: true);
    }

    private void Remove(string id)
    {
        if (job.IsBusy || !Allowed()) return;
        StartJob("pkg remove", $"Entferne {id} ...", context => packages.Remove(id, context.Token), Finished);
    }

    public void Start() { }

    public void Update(long milliseconds) => job.Poll();

    public void Resize(int newWidth, int newHeight) { width = newWidth; height = newHeight; }

    public void Handle(InputEvent value)
    {
        Refresh();
        if (!confirm.Handle(value)) Page.Handle(value);
        Refresh();
    }

    private void Refresh()
    {
        bool idle = !job.IsBusy && !confirm.IsOpen;
        list.Enabled = catalogList.Enabled = !confirm.IsOpen;
        foreach (var button in tabButtons) button.Enabled = idle;
        for (int index = 0; index < tabButtons.Length; index++) tabButtons[index].Selected = index % 2 == tab;
        if (remove != null) remove.Enabled = idle && list.SelectedIndex >= 0;
        refresh.Enabled = idle;
        if (install != null) install.Enabled = idle && catalog != null && catalogList.SelectedIndex >= 0;
        if (upgrade != null) upgrade.Enabled = idle;
        cancel.Enabled = job.IsBusy && !confirm.IsOpen;
    }

    // Laeuft ein Auftrag, erst fragen; bestaetigt bricht er ihn ab (kooperativ) und schliesst das Fenster, sein Ergebnis verfaellt.
    public bool RequestClose()
    {
        if (closeRequested || !job.IsBusy) return true;
        confirm.Ask("Auftrag laeuft", "Ein Paketauftrag laeuft gerade. Abbrechen und das Fenster schliessen?", "Schliessen", () =>
        {
            job.Cancel();
            closeRequested = true;
        }, danger: true);
        return false;
    }

    public void Draw(PixelSurface surface, int x, int y, int newWidth, int newHeight, bool active)
    {
        width = newWidth;
        height = newHeight;
        int row = painter.GlyphHeight + 8, line = painter.GlyphHeight + 4, pad = 16;
        int statusTop = height - 2 * line - 12;
        int barTop = statusTop - 6;
        int buttonTop = barTop - row - pad;
        var row2 = new List<UiButton>(4);
        foreach (var candidate in new UiButton?[] { refresh, install, upgrade, cancel }) if (candidate != null) row2.Add(candidate);
        // Knopfbreite nach Beschriftung; passt die Reihe nicht ins Fenster, bricht sie nach oben um.
        int buttonSpace = Math.Max(1, width - 2 * pad);
        int lines = 1, used = pad;
        foreach (var item in row2)
        {
            int w = Math.Min(buttonSpace, item.Label.Length * painter.GlyphWidth + 32);
            if (used > pad && used + w + pad > width) { lines++; used = pad; }
            used += w + 8;
        }
        int rowGap = row + 8;
        int firstTop = buttonTop - (lines - 1) * rowGap;
        int listTop = pad + row + pad / 2;
        int tabWidth = 11 * painter.GlyphWidth + 48;
        for (int index = 0; index < tabButtons.Length; index++)
            if (catalogAllowed || index % 2 == 0) tabButtons[index].Bounds = new(pad + index % 2 * (tabWidth + 8), pad, tabWidth, row);
        bool buttons = tab == 1 || remove != null;
        int buttonsTop = tab == 1 ? firstTop : buttonTop;
        int listHeight = Math.Max(row, (buttons ? buttonsTop : statusTop) - pad - listTop);
        list.Bounds = catalogList.Bounds = new(pad, listTop, Math.Max(1, width - 2 * pad), listHeight);
        if (remove != null) remove.Bounds = new(pad, buttonTop, Math.Min(width - 2 * pad, 10 * painter.GlyphWidth + 48), row);
        int next = pad, top = firstTop;
        foreach (var item in row2)
        {
            int w = Math.Min(buttonSpace, item.Label.Length * painter.GlyphWidth + 32);
            if (next > pad && next + w + pad > width) { top += rowGap; next = pad; }
            item.Bounds = new(next, top, w, row);
            next += w + 8;
        }
        Refresh();
        surface.FillRectangle(x, y, width, height, UiPainter.Background);
        Page.Draw(surface, painter, x, y, active);
        if (job.IsBusy && Volatile.Read(ref progress) is { } value)
        {
            int full = width - 2 * pad;
            surface.FillRectangle(x + pad, y + barTop, full, 4, UiPainter.Border);
            if (value.TotalBytes > 0) surface.FillRectangle(x + pad, y + barTop, (int)(full * Math.Min(value.CompletedBytes, value.TotalBytes) / value.TotalBytes), 4, UiPainter.Accent);
            Status = value.Phase + " " + value.Path;
            StatusIsError = false;
        }
        painter.Paragraph(surface, Status, x + pad, y + statusTop, width - 2 * pad, StatusIsError ? UiPainter.Danger : UiPainter.Secondary);
        confirm.Draw(surface, x, y, width, height, active);
    }

    public void Close()
    {
        job.Close();
        confirm.Cancel();
        installedPanel.Handle(new(InputEventType.Reset));
        availablePanel.Handle(new(InputEventType.Reset));
    }
}
