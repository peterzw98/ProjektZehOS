using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Network;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Netzwerk“ (Bedienbarkeit S3), nur fuer Administratoren: Adapter, MAC, Zustand, DHCP oder feste IPv4. „Uebernehmen“ prueft
/// wie die Shell den Befehl net (Authorize) und die Administratorrolle (SE1), fuehrt dhcp/static im Hintergrund aus und speichert
/// die Wahl erst nach Erfolg (SE5: anders als net static/net dhcp der Shell gilt sie auch nach dem Neustart).
/// </summary>
internal sealed class NetworkPage : SettingsPage
{
    private const int FieldLength = 15;
    private readonly SettingsServices services;
    private readonly UiPainter? painter;
    private readonly bool visible;
    private readonly UiJob job;
    internal readonly UiCheckBox dhcp;
    internal readonly UiTextBox address, mask, gateway, dns;
    internal readonly UiButton apply, cancel;
    // Abbruch durch den Nutzer ist kein Fehlschlag: dann bleibt die gespeicherte Wahl unveraendert.
    private bool cancelled;
    private readonly UiTextBox[] fields;
    private readonly UiControl[] controls;
    private bool filled;
    private string statusText = "";
    private bool statusError;

    public NetworkPage(SettingsServices services, UiPainter? painter = null)
    {
        this.services = services;
        this.painter = painter;
        visible = services.Network != null && services.NetworkPreferences != null && services.Accounts != null && services.Actor != null
            && services.Accounts.IsAdmin(services.Actor);
        job = new UiJob(services.Tasks);
        dhcp = new UiCheckBox("Automatisch (DHCP)");
        address = Field(); mask = Field(); gateway = Field(); dns = Field();
        fields = [address, mask, gateway, dns];
        apply = new("Übernehmen", Apply) { Primary = true };
        cancel = new("Abbrechen", () => { cancelled = true; job.Cancel(); });
        foreach (var box in fields) box.Submitted = Apply;
        controls = [dhcp, address, mask, gateway, dns, apply, cancel];
    }

    private UiTextBox Field() => new(FieldLength, painter: painter);

    public override string Id => "netzwerk";
    public override string Title => "Netzwerk";
    public override bool Visible => visible;
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => statusText;
    public override bool StatusIsError => statusError;
    internal bool IsBusy => job.IsBusy;

    private void Report(string text, bool error) { statusText = text; statusError = error; }

    /// <summary>Beim ersten Anzeigen: gespeicherte feste Adresse, sonst die aktuelle des Adapters als Vorschlag.</summary>
    private void Fill()
    {
        filled = true;
        var stored = services.NetworkPreferences!.Settings;
        dhcp.Checked = stored.Dhcp;
        if (!stored.Dhcp)
        {
            address.SetText(stored.Address); mask.SetText(stored.Mask); gateway.SetText(stored.Gateway); dns.SetText(stored.Dns);
            return;
        }
        var current = services.Network!.Details;
        address.SetText(current?.Address ?? ""); mask.SetText(current?.Mask ?? ""); gateway.SetText(current?.Gateway ?? "");
        dns.SetText(current is { Dns.Length: > 0 } ? current.Dns[0] : "");
    }

    private void Apply()
    {
        if (!visible || job.IsBusy) return;
        // SE1: dieselben zwei Bedingungen wie die Shell (Befehlstabelle mit chperm, dann die Rolle), bei jeder Aktion neu.
        var allowed = services.Authorize("net");
        if (!allowed.IsOK()) { Report(allowed.Message, true); return; }
        if (!services.Accounts!.IsAdmin(services.Actor!)) { Report("Nur Administratoren ändern das Netzwerk.", true); return; }
        var chosen = services.NetworkPreferences!.Settings with
        {
            Dhcp = dhcp.Checked,
            Address = dhcp.Checked ? "" : address.Text.Trim(),
            Mask = dhcp.Checked ? "" : mask.Text.Trim(),
            Gateway = dhcp.Checked ? "" : gateway.Text.Trim(),
            Dns = dhcp.Checked ? "" : dns.Text.Trim(),
        };
        if (!chosen.Dhcp && !NetworkSettings.IsValidStatic(chosen.StaticArguments, out string error)) { Report(error, true); return; }
        var network = services.Network!;
        string operation = chosen.Dhcp ? "dhcp" : "static";
        string[] arguments = chosen.Dhcp ? [] : chosen.StaticArguments;
        cancelled = false;
        var started = job.Start("net " + operation, context => network.Execute(operation, arguments, context.Token),
            result => Finish(chosen, result), failure => Report(ReferenceEquals(failure, FileJob.Cancelled) ? "Abgebrochen." : failure.Message, true));
        if (!started.IsOK()) { Report(started.Message, true); return; }
        if (job.IsBusy) Report(chosen.Dhcp ? "DHCP läuft ..." : "Feste Adresse wird gesetzt ...", false);
    }

    /// <summary>Auf der Hauptschleife: erst nach erfolgreichem Setzen speichern; Apply prueft die Rolle erneut.</summary>
    private void Finish(NetworkSettings chosen, ResultObject<string> result)
    {
        // Scheitert DHCP, trotzdem speichern: sonst kehrt die alte feste Adresse nach Neustart zurueck.
        if (!result.IsOK() && (!chosen.Dhcp || cancelled)) { Report(result.Status.Message, true); return; }
        var saved = services.NetworkPreferences!.Apply(services.Actor!, chosen);
        if (!saved.IsOK()) { Report("Gesetzt, aber nicht gespeichert (gilt nur bis zum Neustart): " + saved.Message, true); return; }
        if (!result.IsOK()) { Report("DHCP fehlgeschlagen, Einstellung gespeichert: " + result.Status.Message, true); return; }
        Report((result.Value ?? "Übernommen.") + " Gespeichert.", false);
    }

    public override void Update(long milliseconds) => job.Poll();

    public override void Close()
    {
        job.Close();
        filled = false;
    }

    public override void Refresh(bool active)
    {
        if (active && visible && !filled) Fill();
        bool busy = job.IsBusy;
        dhcp.Enabled = active;
        dhcp.ReadOnly = busy;
        foreach (var box in fields) box.Enabled = active && !busy && !dhcp.Checked;
        apply.Enabled = active && !busy;
        cancel.Enabled = active && busy;
    }

    /// <summary>Zwei Zeilen Zustand, das Kaestchen, vier Felder mit Beschriftung links, darunter die Knoepfe.</summary>
    public override void Layout(UiRect area, UiPainter painter)
    {
        int left = area.X, inner = area.Width;
        int line = painter.GlyphHeight + 4, row = painter.GlyphHeight + 8, gap = 8;
        int label = Math.Min(inner / 3, 10 * painter.GlyphWidth);
        int box = Math.Max(1, Math.Min(inner - label, (FieldLength + 2) * painter.GlyphWidth + 16));
        int y = area.Y + 2 * line + gap;
        dhcp.Bounds = new(left, y, Math.Min(inner, 24 * painter.GlyphWidth + 44), Math.Max(row, 28));
        y += dhcp.Bounds.Height + gap;
        foreach (var field in fields)
        {
            field.Bounds = new(left + label, y, box, row);
            y += row + gap;
        }
        int button = Math.Min(inner / 2 - 6, 13 * painter.GlyphWidth + 24);
        apply.Bounds = new(left, y + gap, Math.Max(1, button), row);
        cancel.Bounds = new(left + button + 12, y + gap, Math.Max(1, button), row);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = x + area.X, inner = area.Width, top = y + area.Y, line = painter.GlyphHeight + 4;
        var network = services.Network;
        var details = network?.Details;
        var status = network?.Status ?? default;
        string adapter = details == null ? "Adapter: keiner" : $"Adapter: {details.Adapter}  MAC {details.Mac}";
        string state = "Zustand: " + status.Text + (status.Address is { } ip ? ", IPv4 " + ip : "");
        painter.Text(surface, adapter, left, top, inner, UiPainter.Secondary);
        painter.Text(surface, state, left, top + line, inner, UiPainter.Secondary);
        dhcp.Draw(surface, painter, x, y, active);
        string[] labels = ["Adresse", "Maske", "Gateway", "DNS"];
        for (int index = 0; index < fields.Length; index++)
        {
            var bounds = fields[index].Bounds;
            painter.Text(surface, labels[index], left, y + bounds.Y + (bounds.Height - painter.GlyphHeight) / 2, bounds.X - area.X - 8,
                fields[index].Enabled ? UiPainter.Foreground : UiPainter.Secondary);
            fields[index].Draw(surface, painter, x, y, active);
        }
        apply.Draw(surface, painter, x, y, active);
        if (job.IsBusy) cancel.Draw(surface, painter, x, y, active);
    }
}
