using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Network;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.SystemServices;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Datum & Zeit“ (Bedienbarkeit S4), nur fuer Administratoren: Ortszeit und Datum wie die Taskleiste (feste Zone Europe/Berlin),
/// Zeitserver und „Jetzt abgleichen“. Der Abgleich prueft wie die Shell den Befehl net (Authorize) und die Rolle (SE1), laeuft als
/// net time im Hintergrund und speichert den Server erst nach Erfolg ueber NetworkPreferences.Apply (die Netzwerkautomatik nimmt ihn
/// beim naechsten Start).
/// </summary>
internal sealed class TimePage : SettingsPage
{
    private const int ServerColumns = 32;
    private readonly SettingsServices services;
    private readonly bool visible;
    private readonly UiJob job;
    internal readonly UiTextBox server;
    internal readonly UiButton sync, cancel;
    private readonly UiControl[] controls;
    private bool filled;
    private string statusText = "";
    private bool statusError;
    // Die CMOS-Uhr nur zum erwarteten Minutenwechsel lesen, nicht in jedem Bild (wie die Taskleiste). null = noch nicht gelesen.
    private string? timeText;
    private string dateText = "", zoneText = "";
    private long clockNextRead;

    public TimePage(SettingsServices services, UiPainter? painter = null)
    {
        this.services = services;
        visible = services.Network != null && services.NetworkPreferences != null && services.Accounts != null && services.Actor != null
            && services.Accounts.IsAdmin(services.Actor);
        job = new UiJob(services.Tasks);
        server = new UiTextBox(NetworkSettings.MaximumTimeServer, painter: painter) { Submitted = Sync };
        sync = new("Jetzt abgleichen", Sync) { Primary = true };
        cancel = new("Abbrechen", () => job.Cancel());
        controls = [server, sync, cancel];
    }

    public override string Id => "zeit";
    public override string Title => "Datum & Zeit";
    public override bool Visible => visible;
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => statusText;
    public override bool StatusIsError => statusError;
    internal bool IsBusy => job.IsBusy;
    /// <summary>Ortszeit „HH:mm“ der letzten Lesung; leer, solange die Seite nicht gezeichnet wurde.</summary>
    internal string TimeText => timeText ?? "";
    internal string DateText => dateText;

    private void Report(string text, bool error) { statusText = text; statusError = error; }

    private void ReadClock(long milliseconds)
    {
        DateTime utc = services.UtcNow();
        var (local, zone) = LocalTime.FromUtc(utc);
        timeText = $"{local.Hour:00}:{local.Minute:00}";
        dateText = DateWidget.LongDate(local);
        zoneText = zone;
        // Aus Draw (ohne Zeitbasis) gelesen: beim naechsten Update neu planen.
        clockNextRead = milliseconds < 0 ? 0 : milliseconds + (60 - utc.Second) * 1000L - utc.Millisecond;
    }

    private void Sync()
    {
        if (!visible || job.IsBusy) return;
        // SE1: Befehlstabelle (chperm) und Rolle, bei jeder Aktion neu.
        var allowed = services.Authorize("net");
        if (!allowed.IsOK()) { Report(allowed.Message, true); return; }
        if (!services.Accounts!.IsAdmin(services.Actor!)) { Report("Nur Administratoren gleichen die Zeit ab.", true); return; }
        string host = server.Text.Trim();
        if (!NetworkSettings.IsValidTimeServer(host))
        {
            Report("Zeitserver ungueltig (1 bis 253 Zeichen: Buchstaben, Ziffern, '.', '-').", true);
            return;
        }
        var network = services.Network!;
        var started = job.Start("net time", context => network.Execute("time", [host], context.Token),
            result => Finish(host, result), failure => Report(ReferenceEquals(failure, FileJob.Cancelled) ? "Abgebrochen." : failure.Message, true));
        if (!started.IsOK()) { Report(started.Message, true); return; }
        if (job.IsBusy) Report("Zeit wird abgeglichen ...", false);
    }

    /// <summary>Auf der Hauptschleife: Uhr neu lesen, erst nach Erfolg den Server speichern; Apply prueft die Rolle erneut und
    /// behaelt die gespeicherte Adresswahl (DHCP oder fest) bei.</summary>
    private void Finish(string host, ResultObject<string> result)
    {
        if (!result.IsOK()) { Report(result.Status.Message, true); return; }
        timeText = null;
        var preferences = services.NetworkPreferences!;
        if (preferences.Settings.TimeServer != host)
        {
            var saved = preferences.Apply(services.Actor!, preferences.Settings with { TimeServer = host });
            if (!saved.IsOK()) { Report((result.Value ?? "Abgeglichen.") + " Server nicht gespeichert: " + saved.Message, true); return; }
        }
        Report((result.Value ?? "Abgeglichen.") + " Gespeichert.", false);
    }

    public override void Update(long milliseconds)
    {
        job.Poll();
        if (timeText != null && milliseconds >= clockNextRead) ReadClock(milliseconds);
    }

    public override void Close()
    {
        job.Close();
        filled = false;
        timeText = null;
    }

    public override void Refresh(bool active)
    {
        if (active && visible && !filled)
        {
            filled = true;
            server.SetText(services.NetworkPreferences!.Settings.TimeServer);
        }
        bool busy = job.IsBusy;
        server.Enabled = active && !busy;
        sync.Enabled = active && !busy;
        cancel.Enabled = active && busy;
    }

    /// <summary>Drei Zeilen Uhr, Datum und Zone, darunter Feld „Zeitserver“ mit Beschriftung links und die Knoepfe.</summary>
    public override void Layout(UiRect area, UiPainter painter)
    {
        int left = area.X, inner = area.Width;
        int line = painter.GlyphHeight + 4, row = painter.GlyphHeight + 8, gap = 8;
        int label = Math.Min(inner / 3, 11 * painter.GlyphWidth);
        int box = Math.Max(1, Math.Min(inner - label, ServerColumns * painter.GlyphWidth + 16));
        int y = area.Y + 3 * line + 2 * gap;
        server.Bounds = new(left + label, y, box, row);
        y += row + gap;
        int button = Math.Min(inner / 2 - 6, 17 * painter.GlyphWidth + 24);
        sync.Bounds = new(left, y + gap, Math.Max(1, button), row);
        cancel.Bounds = new(left + button + 12, y + gap, Math.Max(1, button), row);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        if (timeText == null) ReadClock(-1);
        int left = x + area.X, inner = area.Width, top = y + area.Y, line = painter.GlyphHeight + 4;
        painter.Text(surface, "Ortszeit: " + timeText + " " + zoneText, left, top, inner);
        painter.Text(surface, "Datum: " + dateText, left, top + line, inner);
        painter.Text(surface, "Zeitzone Europe/Berlin (fest)", left, top + 2 * line, inner, UiPainter.Secondary);
        var bounds = server.Bounds;
        painter.Text(surface, "Zeitserver", left, y + bounds.Y + (bounds.Height - painter.GlyphHeight) / 2, bounds.X - area.X - 8,
            server.Enabled ? UiPainter.Foreground : UiPainter.Secondary);
        server.Draw(surface, painter, x, y, active);
        sync.Draw(surface, painter, x, y, active);
        if (job.IsBusy) cancel.Draw(surface, painter, x, y, active);
    }
}
