using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.UI;
using ProjektZeh.Update;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Updates“ (Bedienbarkeit S8), nur fuer Administratoren: laufende Version und Quelle, „Nach Updates suchen“, „Installieren“
/// nach Rueckfrage und danach „Neu starten“. Beide Auftraege laufen im Hintergrund und lassen sich nicht abbrechen; laeuft schon ein
/// Update aus der Shell, lehnt der UpdateController ab („Update laeuft bereits.“).
/// </summary>
internal sealed class UpdatesPage : SettingsPage
{
    private readonly SettingsServices services;
    private readonly bool visible;
    private readonly UiJob job;
    private readonly UiConfirm confirm;
    internal readonly UiButton check, install, restart;
    private readonly UiButton[] controls;
    private UiRect area;
    private string source = "";
    private bool filled;
    private UpdateManifest? found;
    private bool installed, installing;
    private string statusText = "";
    private bool statusError;

    public UpdatesPage(SettingsServices services, UiPainter painter)
    {
        this.services = services;
        visible = services.Updates != null && services.Accounts != null && services.Actor != null && services.Accounts.IsAdmin(services.Actor);
        job = new UiJob(services.Tasks);
        confirm = new UiConfirm(painter);
        check = new("Nach Updates suchen", Check) { Primary = true };
        install = new("Installieren", AskInstall);
        restart = new("Neu starten", Restart);
        controls = [check, install, restart];
    }

    public override string Id => "updates";
    public override string Title => "Updates";
    public override bool Visible => visible;
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => statusText;
    public override bool StatusIsError => statusError;
    public override bool CapturesEscape => confirm.IsOpen;
    internal bool IsBusy => job.IsBusy;
    internal bool ConfirmOpen => confirm.IsOpen;

    /// <summary>true, solange die Installation laeuft; sie laesst sich nicht abbrechen, das Fenster bleibt dann offen.</summary>
    internal bool Installing => installing;

    internal bool RequestClose()
    {
        if (!installing) return true;
        Report("Das Update wird installiert. Bitte warten, bis es fertig ist.", true);
        return false;
    }

    private void Report(string text, bool error) { statusText = text; statusError = error; }

    // Die Quelle steht in einer Datei; einmal beim Anzeigen lesen, nicht bei jedem Bild.
    private void Fill()
    {
        filled = true;
        var read = services.Updates!.GetSource();
        source = read.IsOK() ? read.Value! : read.Status.Message;
    }

    // SE1: dieselben zwei Bedingungen wie die Shell (Befehlstabelle mit chperm, dann die Rolle), bei jeder Aktion neu.
    private bool Allowed()
    {
        var allowed = services.Authorize("update");
        if (!allowed.IsOK()) { Report(allowed.Message, true); return false; }
        if (services.Accounts!.IsAdmin(services.Actor!)) return true;
        Report("Updates erfordern Administratorrechte.", true);
        return false;
    }

    private void Check()
    {
        if (!visible || job.IsBusy || installed || !Allowed()) return;
        found = null;
        var updates = services.Updates!;
        Start("update check", () => updates.Check(), result =>
        {
            if (!result.IsOK()) { Report(result.Status.Message, true); return; }
            found = result.Value!;
            Report($"Update {found.Version} verfügbar ({found.Size} Bytes).", false);
        }, "Suche nach Updates ...");
    }

    private void AskInstall()
    {
        if (!visible || job.IsBusy || installed || found == null) return;
        confirm.Ask("Update installieren", $"Kernel {found.Version} installieren? Die vorherige Version bleibt im Bootmenü.",
            "Installieren", Install);
    }

    private void Install()
    {
        if (job.IsBusy || installed || found == null || !Allowed()) return;
        var updates = services.Updates!;
        installing = true;
        Start("update install", () => updates.Install(), result =>
        {
            installing = false;
            if (!result.IsOK()) { Report(result.Message, true); return; }
            installed = true;
            Report(UpdateShellCommands.InstalledMessage, false);
        }, "Update wird installiert ...");
    }

    private void Start<T>(string name, Func<T> work, Action<T> done, string running)
    {
        var started = job.Start(name, _ => work(), done, failure => { installing = false; Report(failure.Message, true); });
        if (!started.IsOK()) { installing = false; Report(started.Message, true); return; }
        if (job.IsBusy) Report(running, false);
    }

    // RunPower fragt die Fenster selbst (G1); scheitert es, steht der Grund in der Meldung des Desktops.
    private void Restart()
    {
        if (installed) services.RunPower?.Invoke("reboot");
    }

    public override void Update(long milliseconds) => job.Poll();

    public override bool Handle(InputEvent value)
    {
        if (!confirm.IsOpen) return false;
        // Die Karte liegt ueber dem Seitenbereich; Zeigerkoordinaten kommen relativ zum Fensterinhalt.
        return confirm.Handle(value with { X = value.X - area.X, Y = value.Y - area.Y });
    }

    public override void Close()
    {
        // Ein laufender Auftrag endet trotzdem (kein Abbrechen); sein Ergebnis verfaellt.
        job.Close();
        installing = false;
        confirm.Cancel();
        filled = false;
    }

    public override void Refresh(bool active)
    {
        if (active && visible && !filled) Fill();
        bool idle = active && !job.IsBusy && !confirm.IsOpen && !installed;
        check.Enabled = idle;
        install.Enabled = idle && found != null;
        restart.Enabled = active && installed && !confirm.IsOpen && services.RunPower != null;
    }

    /// <summary>Zwei Zeilen Version und Quelle, darunter die Knoepfe so breit wie ihre Beschriftung; was nicht passt, rueckt in die naechste Reihe.</summary>
    public override void Layout(UiRect area, UiPainter painter)
    {
        this.area = area;
        int line = painter.GlyphHeight + 4, row = painter.GlyphHeight + 8;
        int x = area.X, y = area.Y + 2 * line + 16;
        foreach (var button in controls)
        {
            int width = Math.Max(1, Math.Min(area.Width, button.Label.Length * painter.GlyphWidth + 48));
            if (x > area.X && x + width > area.X + area.Width) { x = area.X; y += row + 12; }
            button.Bounds = new(x, y, width, row);
            x += width + 12;
        }
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = x + area.X, top = y + area.Y, line = painter.GlyphHeight + 4;
        painter.Text(surface, "Laufender Kernel: " + services.Updates?.CurrentVersion, left, top, area.Width, UiPainter.Secondary);
        painter.Text(surface, "Updatequelle: " + source, left, top + line, area.Width, UiPainter.Secondary);
        check.Draw(surface, painter, x, y, active);
        install.Draw(surface, painter, x, y, active);
        if (installed) restart.Draw(surface, painter, x, y, active);
        confirm.Draw(surface, left, top, area.Width, area.Height, active);
    }
}
