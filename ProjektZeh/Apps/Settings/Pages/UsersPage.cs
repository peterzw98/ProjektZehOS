using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Seite „Benutzer“ (Bedienbarkeit S2): Konten auflisten, anlegen, loeschen und die Rolle aendern; nur fuer Administratoren (SE4).
/// Jede Aktion prueft vorher dieselben zwei Bedingungen wie die Shell (SE1, Befehl <c>user</c>). Kennwortarbeit laeuft ueber
/// <see cref="PasswordJobs"/> (SE9); Loeschen und Rolle aendern fragen ueber <see cref="UiConfirm"/> nach.
/// </summary>
internal sealed class UsersPage : SettingsPageShell
{
    private const string Command = "user";
    private enum View { List, Create }

    private readonly UiPainter painter;
    private readonly UiControl[] controls;
    internal readonly UiList list = new();
    internal readonly UiButton create, delete, role, save, back;
    internal readonly UiTextBox name, password, repeat;
    internal readonly UiCheckBox administrator = new("Administrator");
    internal readonly UiConfirm confirm;
    private AccountInfo[] infos = [];
    private string[] lines = [];
    private View view = View.List;
    private PasswordJob? job;
    private bool wasActive;
    private string statusText = "";
    private bool isError;

    public UsersPage(SettingsServices services, UiPainter painter) : base(services)
    {
        this.painter = painter;
        confirm = new UiConfirm(painter);
        create = new("Neu", () => Show(View.Create));
        delete = new("Loeschen", AskDelete);
        role = new("Rolle aendern", AskRole);
        save = new("Anlegen", Create) { Primary = true };
        back = new("Zurueck", () => Show(View.List));
        name = new UiTextBox(32, painter: painter);
        password = Secret();
        repeat = Secret();
        repeat.Submitted = Create;
        controls = [list, create, delete, role, name, password, repeat, administrator, save, back];
    }

    private UiTextBox Secret() => new(128, painter: painter) { Masked = true };

    public override string Id => "benutzer";
    public override string Title => "Benutzer";
    public override bool Visible => Services.Accounts is { } accounts && Services.Actor is { } actor && accounts.IsAdmin(actor);
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => statusText;
    public override bool StatusIsError => isError;
    public override bool CapturesEscape => confirm.IsOpen;

    /// <summary>Ausgewaehltes Konto; null ohne Auswahl.</summary>
    private AccountInfo? Selected => list.SelectedIndex >= 0 && list.SelectedIndex < infos.Length ? infos[list.SelectedIndex] : null;

    /// <summary>Fuer Tests: Zeile der Liste, eine Kennwortberechnung laeuft.</summary>
    internal string ItemText(int index) => lines[index];
    internal bool Busy => job != null;

    private void Fail(string text) { statusText = text; isError = true; }
    private void Note(string text) { statusText = text; isError = false; }

    /// <summary>SE1: Befehlstabelle (chperm wirkt auch hier) und Administratorrolle; die Meldung steht danach in der Statuszeile.</summary>
    private bool Allowed()
    {
        if (Services.Accounts is not { } accounts || Services.Actor is not { } actor) { Fail("Kontoverwaltung nicht verfuegbar."); return false; }
        var authorized = Services.Authorize(Command);
        if (!authorized.IsOK()) { Fail(authorized.Message); return false; }
        if (!accounts.IsAdmin(actor)) { Fail("user: Zugriff verweigert, nur fuer Administratoren."); return false; }
        return true;
    }

    /// <summary>Liest die Konten neu; die Auswahl bleibt beim selben Namen, wenn es ihn noch gibt.</summary>
    internal void Reload()
    {
        string? previous = Selected?.Name;
        infos = Services.Accounts is { } accounts && Services.Actor is { } actor ? accounts.Accounts(actor) : [];
        lines = new string[infos.Length];
        int keep = -1;
        for (int index = 0; index < infos.Length; index++)
        {
            var info = infos[index];
            lines[index] = info.Name + "  " + (info.Administrator ? "Administrator" : "Benutzer") + (info.IsSelf ? "  (Sie)" : "");
            if (string.Equals(info.Name, previous, StringComparison.OrdinalIgnoreCase)) keep = index;
        }
        list.SetItems(lines);
        if (keep >= 0) list.Select(keep);
    }

    private void Show(View target)
    {
        if (job != null) return;
        view = target;
        ClearInput();
        Note("");
    }

    private void ClearInput()
    {
        name.SetText("");
        password.SetText("");
        repeat.SetText("");
        administrator.Checked = false;
    }

    private void Create()
    {
        if (job != null || view != View.Create) return;
        // Kennwortfelder nach jedem Versuch leeren, auch bei Ablehnung vor dem Rechnen.
        string first = password.Text, second = repeat.Text;
        password.SetText("");
        repeat.SetText("");
        if (!Allowed()) return;
        if (name.Text.Length == 0) { Fail("Namen eingeben."); return; }
        // Eigene Meldungen statt des allgemeinen "Zugriff verweigert" aus CreateUserWork; dort bleibt die verbindliche Pruefung.
        if (!AccountService.ValidName(name.Text)) { Fail("Ungueltiger Name: 1 bis 32 Zeichen, nur a-z, A-Z, 0-9, _ und -."); return; }
        Reload();
        if (Array.Exists(infos, info => string.Equals(info.Name, name.Text, StringComparison.OrdinalIgnoreCase))) { Fail($"Das Konto \"{name.Text}\" gibt es schon."); return; }
        if (infos.Length >= 32) { Fail("Hoechstens 32 Konten."); return; }
        if (first != second) { Fail("Die Kennwoerter stimmen nicht ueberein."); return; }
        if (first.Length < 12 || first.Length > 128) { Fail("Das Kennwort braucht 12 bis 128 Zeichen."); return; }
        if (Services.Passwords is not { } passwords) { Fail("Kennwortdienst nicht verfuegbar."); return; }
        var started = passwords.Post(Services.Accounts!.CreateUserWork(Services.Actor!, name.Text, administrator.Checked, first));
        if (!started.IsOK()) { Fail(started.Status.Message); return; }
        job = started.Value;
        Note("Konto wird angelegt ...");
    }

    private void AskDelete()
    {
        if (job != null || Selected is not { } target || target.IsSelf || !Allowed()) return;
        confirm.Ask("Konto loeschen", $"Konto \"{target.Name}\" loeschen? Es wird abgemeldet; seine Dateien gehen an Sie.", "Loeschen",
            () => Run(target.Name, accounts => accounts.DeleteUser(Services.Actor!, target.Name), "Konto geloescht."), danger: true);
    }

    private void AskRole()
    {
        if (job != null || Selected is not { } target || target.IsSelf || !Allowed()) return;
        string next = target.Administrator ? "Benutzer" : "Administrator";
        confirm.Ask("Rolle aendern", $"\"{target.Name}\" wird {next}. Alle Sitzungen des Kontos werden abgemeldet.", "Rolle aendern",
            () => Run(target.Name, accounts => accounts.SetRole(Services.Actor!, target.Name, !target.Administrator), "Rolle geaendert."));
    }

    // Nach der Rueckfrage erneut pruefen: chperm oder ein Abmelden koennen dazwischen liegen.
    private void Run(string target, Func<AccountService, ResultErr> action, string done)
    {
        if (!Allowed()) return;
        var result = action(Services.Accounts!);
        Reload();
        if (result.IsOK()) Note(done);
        else Fail(string.IsNullOrEmpty(result.Message) ? target + ": Vorgang fehlgeschlagen." : result.Message);
    }

    public override void Update(long milliseconds)
    {
        if (job == null || !job.Poll(out var result)) return;
        job = null;
        Reload();
        if (result.IsOK())
        {
            Note("Konto angelegt.");
            view = View.List;
            ClearInput();
        }
        else Fail(string.IsNullOrEmpty(result.Message) ? "Konto nicht angelegt." : result.Message);
    }

    public override bool Handle(InputEvent value) => confirm.Handle(value);

    public override void Close()
    {
        confirm.Cancel();
        // Eine laufende Berechnung wird nicht abgebrochen; ihr Ergebnis wird nach dem Schliessen verworfen (wie in der Shell).
        job?.Discard();
        job = null;
        view = View.List;
        ClearInput();
        Note("");
    }

    public override void Refresh(bool active)
    {
        if (active && !wasActive) Reload();
        // Seitenwechsel: Eingaben verwerfen, damit kein Kennwort unsichtbar stehen bleibt.
        if (!active && wasActive && job == null)
        {
            confirm.Cancel();
            view = View.List;
            ClearInput();
        }
        wasActive = active;
        bool idle = active && job == null && !confirm.IsOpen;
        bool listing = idle && view == View.List, creating = idle && view == View.Create;
        bool foreign = Selected is { IsSelf: false };
        list.Enabled = create.Enabled = listing;
        delete.Enabled = role.Enabled = listing && foreign;
        name.Enabled = password.Enabled = repeat.Enabled = administrator.Enabled = save.Enabled = back.Enabled = creating;
    }

    public override void Layout(UiRect area, UiPainter painter)
    {
        int row = painter.GlyphHeight + 8, label = painter.GlyphHeight + 4, gap = 12;
        int button = Math.Max(1, Math.Min((area.Width - 2 * gap) / 3, 16 * painter.GlyphWidth + 24));
        // "Rolle aendern" ist die laengste Beschriftung: bei schmalem Fenster (1024 x 768) bekommt dieser Knopf seine Breite,
        // die beiden kuerzeren teilen sich den Rest (SE-Gastbefund).
        int roleWidth = Math.Max(button, role.Label.Length * painter.GlyphWidth + 32);
        roleWidth = Math.Max(1, Math.Min(roleWidth, area.Width - 2 * gap - 2));
        if (2 * (button + gap) + roleWidth > area.Width) button = Math.Max(1, (area.Width - 2 * gap - roleWidth) / 2);
        int buttons = area.Y + area.Height - row;
        list.Bounds = new(area.X, area.Y, area.Width, Math.Max(row, buttons - gap - area.Y));
        create.Bounds = new(area.X, buttons, button, row);
        delete.Bounds = new(area.X + button + gap, buttons, button, row);
        role.Bounds = new(area.X + 2 * (button + gap), buttons, roleWidth, row);

        int wide = Math.Min(area.Width, 480);
        int y = area.Y + label;
        foreach (var box in new[] { name, password, repeat })
        {
            box.Bounds = new(area.X, y, wide, row);
            y += row + label;
        }
        administrator.Bounds = new(area.X, y - label + 4, wide, Math.Max(32, painter.GlyphHeight + 12));
        y += Math.Max(32, painter.GlyphHeight + 12);
        int small = Math.Min(area.Width / 2 - gap, 12 * painter.GlyphWidth + 24);
        save.Bounds = new(area.X, y, Math.Max(1, small), row);
        back.Bounds = new(area.X + small + gap, y, Math.Max(1, small), row);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        if (view == View.List)
        {
            list.Draw(surface, painter, x, y, active);
            create.Draw(surface, painter, x, y, active);
            delete.Draw(surface, painter, x, y, active);
            role.Draw(surface, painter, x, y, active);
        }
        else
        {
            Field(surface, x, y, area, active, "Anmeldename", name);
            Field(surface, x, y, area, active, "Kennwort (12-128 Zeichen)", password);
            Field(surface, x, y, area, active, "Kennwort wiederholen", repeat);
            administrator.Draw(surface, painter, x, y, active);
            save.Draw(surface, painter, x, y, active);
            back.Draw(surface, painter, x, y, active);
        }
        // Die Rueckfrage deckt den Inhalt ab dem Fensterursprung ab, damit ihre Knopfkoordinaten zu den Zeigerereignissen passen.
        confirm.Draw(surface, x, y, area.X + area.Width, area.Y + area.Height, active);
    }

    private void Field(PixelSurface surface, int x, int y, UiRect area, bool active, string text, UiTextBox box)
    {
        painter.Text(surface, text, x + area.X, y + box.Bounds.Y - painter.GlyphHeight - 4, area.Width, UiPainter.Secondary);
        box.Draw(surface, painter, x, y, active);
    }
}
