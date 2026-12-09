using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Speicher“ (Bedienbarkeit S5), nur fuer Administratoren und nur mit Speicherdienst: Laufwerke, belegt/frei von /data,
/// Einbinden und Aushaengen. Beides meldet alle Benutzer ab und schliesst alle Fenster; deshalb fragt die Seite erst die Fenster
/// (RequestCloseAll) und dann per UiConfirm. Pruefung wie die Shell (Befehl disk, Rolle) bei jeder Aktion. Kein Formatieren,
/// kein UseDataDisk. Einbinden synchron wie bei der Shell (disk mount).
/// </summary>
internal sealed class StoragePage : SettingsPage
{
    private readonly SettingsServices services;
    private readonly UiPainter painter;
    private readonly bool visible;
    private readonly UiConfirm confirm;
    internal readonly UiList devices = new();
    internal readonly UiButton mount, unmount, refresh;
    private readonly UiControl[] controls;
    private StorageDeviceInfo[] known = [];
    private string spaceText = "";
    private bool filled, mounted;
    private string statusText = "";
    private bool statusError;

    public StoragePage(SettingsServices services, UiPainter painter)
    {
        this.services = services;
        this.painter = painter;
        visible = services.Storage != null && services.Accounts != null && services.Actor != null && services.Accounts.IsAdmin(services.Actor);
        confirm = new UiConfirm(painter);
        mount = new("Einbinden", AskMount);
        unmount = new("Aushaengen", AskUnmount);
        refresh = new("Aktualisieren", Load);
        controls = [devices, mount, unmount, refresh];
    }

    public override string Id => "speicher";
    public override string Title => "Speicher";
    public override bool Visible => visible;
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => statusText;
    public override bool StatusIsError => statusError;
    public override bool CapturesEscape => confirm.IsOpen;
    internal bool ConfirmOpen => confirm.IsOpen;
    /// <summary>Fuer Tests: Text der offenen Rueckfrage ist nicht lesbar, daher merkt sich die Seite ihn.</summary>
    internal string ConfirmMessage { get; private set; } = "";

    private void Report(string text, bool error) { statusText = text; statusError = error; }

    private void Load()
    {
        filled = true;
        var found = services.Storage!.GetDevices();
        known = found.IsOK() ? found.Value! : [];
        if (!found.IsOK()) Report(found.Status.Message, true);
        devices.SetItems(Array.ConvertAll(known, d => $"{d.Name}  {Size(d.SizeBytes)}  {d.PartitionCount} Partition(en)"));
        var space = services.DiskSpace?.Invoke("/data");
        mounted = space is { } m && m.IsOK();
        var (total, free) = mounted ? space!.Value : (0L, 0L);
        spaceText = mounted
            ? $"/data: {Size(total - free)} belegt, {Size(free)} frei von {Size(total)}"
            : "/data: nicht eingebunden";
    }

    private static string Size(ulong bytes) => Size((long)Math.Min(bytes, long.MaxValue));

    private static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GiB" : $"{bytes / (double)(1L << 20):0.0} MiB";

    private void AskUnmount() => Ask("Aushaengen", null);

    private void AskMount()
    {
        int index = devices.SelectedIndex;
        if (index < 0 || index >= known.Length) { Report("Zuerst ein Laufwerk waehlen.", true); return; }
        Ask("Einbinden", known[index].Name);
    }

    /// <summary>name = null: Aushaengen. Erst die Fenster fragen (ein offener Entwurf bricht ab), dann die Rueckfrage.</summary>
    private void Ask(string action, string? name)
    {
        if (!visible || confirm.IsOpen) return;
        if (!Allowed()) return;
        if (!services.RequestCloseAll!()) { Report("Abgebrochen: ein Fenster hat noch nicht gespeicherte Eingaben.", true); return; }
        string message = "Alle Benutzer werden abgemeldet und alle Fenster geschlossen.";
        // Ersetzt --yes der Shell: jede andere Platte als sata0 nennt ihren Namen.
        if (name != null && !string.Equals(name, DataDiskSelector.ExistingDevice, StringComparison.OrdinalIgnoreCase))
            message += $" Laufwerk {name} wird als Datenplatte eingebunden.";
        ConfirmMessage = message;
        confirm.Ask(action, message, action, () => Run(name), danger: true);
    }

    private bool Allowed()
    {
        // SE1: Befehlstabelle (chperm) und Rolle, bei jeder Aktion neu.
        var allowed = services.Authorize("disk");
        if (!allowed.IsOK()) { Report(allowed.Message, true); return false; }
        if (!services.Accounts!.IsAdmin(services.Actor!)) { Report("Laufwerksverwaltung erfordert Administratorrechte.", true); return false; }
        return true;
    }

    private void Run(string? name)
    {
        if (!Allowed()) return;
        // Waehrend der Rueckfrage kann ein Fenster neue Eingaben bekommen haben.
        if (!services.RequestCloseAll!()) { Report("Abgebrochen: ein Fenster hat noch nicht gespeicherte Eingaben.", true); return; }
        var result = name == null ? services.Storage!.Unmount() : services.Storage!.Mount(name);
        if (!result.IsOK()) { Report(result.Message, true); return; }
        services.StorageChanged?.Invoke();
        Report(name == null ? "Ausgehaengt." : "Eingebunden.", false);
        Load();
    }

    public override bool Handle(InputEvent value) => confirm.Handle(value);

    public override void Close() { confirm.Cancel(); filled = false; }

    public override void Refresh(bool active)
    {
        if (active && visible && !filled) Load();
        bool on = active && !confirm.IsOpen;
        devices.Enabled = on;
        mount.Enabled = on && devices.SelectedIndex >= 0;
        unmount.Enabled = on && mounted;
        refresh.Enabled = on;
    }

    public override void Layout(UiRect area, UiPainter painter)
    {
        int row = painter.GlyphHeight + 8, gap = 8, line = painter.GlyphHeight + 4;
        int listHeight = Math.Max(row, area.Height - line - row - 3 * gap);
        devices.Bounds = new(area.X, area.Y + line + gap, area.Width, listHeight);
        int y = devices.Bounds.Y + listHeight + gap;
        int button = Math.Max(1, Math.Min(area.Width / 3 - 8, 14 * painter.GlyphWidth + 24));
        mount.Bounds = new(area.X, y, button, row);
        unmount.Bounds = new(area.X + button + 8, y, button, row);
        refresh.Bounds = new(area.X + 2 * (button + 8), y, button, row);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        painter.Text(surface, spaceText, x + area.X, y + area.Y, area.Width, UiPainter.Secondary);
        foreach (var control in controls) control.Draw(surface, painter, x, y, active);
        confirm.Draw(surface, x, y, area.X + area.Width, area.Y + area.Height, active);
    }
}
