using System;
using ProjektZeh.Apps.Settings;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Packages;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Packages;

/// <summary>
/// Fenster „Apps“ (Bedienbarkeit S6): installierte Pakete beider Bestaende und „Entfernen“ nach Rueckfrage. Ohne Administratorrechte
/// zeigt es die installierten Pakete nur an; alle aendernden Knoepfe fehlen dann. Rechte wie die Shell (Befehl pkg, Rolle) bei jeder Aktion.
/// </summary>
internal sealed class PackageManagerApp : IApplication
{
    private readonly UiPainter painter;
    private readonly PackageOperations packages;
    private readonly SettingsServices services;
    private readonly bool administrator;
    private readonly UiPanel panel = new();
    private readonly UiJob job;
    private readonly UiConfirm confirm;
    internal readonly UiList list = new();
    internal readonly UiButton? remove;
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
        job = new UiJob(services.Tasks);
        confirm = new UiConfirm(painter);
        panel.Add(list);
        if (administrator)
        {
            remove = new("Entfernen", AskRemove);
            panel.Add(remove);
        }
        Load();
    }

    /// <summary>Statuszeile; Fehler in UiPainter.Danger.</summary>
    internal string Status { get; private set; } = "";
    internal bool StatusIsError { get; private set; }
    internal bool IsBusy => job.IsBusy;
    internal bool ConfirmOpen => confirm.IsOpen;
    internal InstalledItem[] Items => items;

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
    }

    // SE1: dieselben zwei Bedingungen wie die Shell (Befehlstabelle mit chperm, dann die Rolle).
    private bool Allowed()
    {
        var allowed = services.Authorize("pkg");
        if (!allowed.IsOK()) { Report(allowed.Message, true); return false; }
        if (services.Accounts!.IsAdmin(services.Actor!)) return true;
        Report("Pakete entfernen erfordert Administratorrechte.", true);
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
        var started = job.Start("pkg remove", context => packages.Remove(id, context.Token), result =>
        {
            if (result.IsOK()) Report(result.Value!.Replace('\n', ' '), false);
            else Report(result.Status.Message, true);
            Load();
        }, failure => { Report(failure.Message, true); Load(); });
        if (!started.IsOK()) Report(started.Message, true);
        else if (job.IsBusy) Report($"Entferne {id} ...", false);
    }

    public void Start() { }

    public void Update(long milliseconds) => job.Poll();

    public void Resize(int newWidth, int newHeight) { width = newWidth; height = newHeight; }

    public void Handle(InputEvent value)
    {
        Refresh();
        if (!confirm.Handle(value)) panel.Handle(value);
        Refresh();
    }

    private void Refresh()
    {
        list.Enabled = !confirm.IsOpen;
        if (remove != null) remove.Enabled = !job.IsBusy && !confirm.IsOpen && list.SelectedIndex >= 0;
    }

    // Laeuft ein Auftrag, erst fragen; bestaetigt bricht er ihn ab (kooperativ) und schliesst das Fenster, sein Ergebnis verfaellt.
    public bool RequestClose()
    {
        if (closeRequested || !job.IsBusy) return true;
        confirm.Ask("Auftrag laeuft", "Ein Paket wird gerade entfernt. Abbrechen und das Fenster schliessen?", "Schliessen", () =>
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
        int buttonTop = statusTop - row - pad;
        list.Bounds = new(pad, pad, Math.Max(1, width - 2 * pad), Math.Max(row, (remove == null ? statusTop : buttonTop) - 2 * pad));
        if (remove != null) remove.Bounds = new(pad, buttonTop, Math.Max(1, Math.Min(width - 2 * pad, 10 * painter.GlyphWidth + 48)), row);
        Refresh();
        surface.FillRectangle(x, y, width, height, UiPainter.Background);
        panel.Draw(surface, painter, x, y, active);
        painter.Paragraph(surface, Status, x + pad, y + statusTop, width - 2 * pad, StatusIsError ? UiPainter.Danger : UiPainter.Secondary);
        confirm.Draw(surface, x, y, width, height, active);
    }

    public void Close()
    {
        job.Close();
        confirm.Cancel();
        panel.Handle(new(InputEventType.Reset));
    }
}
