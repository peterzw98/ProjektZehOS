using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Anbindung der Seite „Konto“ an AccountService und Hintergrundarbeit; Start nimmt eine Arbeit wie die Shell an, TakeResult liefert das Ergebnis nach Abschluss.</summary>
internal sealed record KontoDienst(Func<string?> Name, Func<string?> Home, bool Administrator,
    Func<string, string, Func<Func<ResultErr>>> ChangePassword, Func<string, string, Func<Func<ResultErr>>> Rename,
    Func<Func<Func<ResultErr>>, ResultErr> Start, Func<ResultErr?> TakeResult, Action Logout);

/// <summary>Seite „Konto“ der Einstellungen (#1032): Uebersicht, Kennwort aendern, Namen aendern (mit Bestaetigung), Abmelden.</summary>
internal sealed class KontoPage : SettingsPage
{
    private enum View { Overview, Password, Rename, Confirm }
    private readonly UiPainter painter;
    private readonly KontoDienst? konto;
    private readonly UiControl[] controls;
    internal readonly UiButton toPassword, toRename, logout, savePassword, next, confirm, back;
    internal readonly UiTextBox oldPassword, newPassword, repeat, newName, renamePassword;
    private View view = View.Overview;
    private bool busy;
    private string statusText = "";
    public bool IsError { get; private set; }
    public override string Status => statusText;
    public override bool StatusIsError => IsError;
    public override string Id => "konto";
    public override string Title => "Konto";
    /// <summary>Nur mit angemeldetem Benutzer.</summary>
    public override bool Visible => konto != null;
    public override IReadOnlyList<UiControl> Controls => controls;
    // Die Seite ist ohne Dienst unsichtbar, ihre Knoepfe also nie aktiv.
    private KontoDienst Dienst => konto ?? throw new InvalidOperationException("Seite Konto ohne Kontodienst.");

    public KontoPage(UiPainter painter, KontoDienst? konto)
    {
        this.painter = painter;
        this.konto = konto;
        toPassword = new("Kennwort aendern", () => Show(View.Password));
        toRename = new("Name aendern", () => Show(View.Rename));
        logout = new("Abmelden", () => Dienst.Logout());
        savePassword = new("Speichern", SavePassword) { Primary = true };
        next = new("Weiter", NextRename) { Primary = true };
        confirm = new("Umbenennen und abmelden", Rename) { Primary = true };
        back = new("Zurueck", Back);
        oldPassword = Secret(); newPassword = Secret(); repeat = Secret(); renamePassword = Secret();
        newName = new UiTextBox(32, painter: painter);
        repeat.Submitted = SavePassword;
        renamePassword.Submitted = NextRename;
        controls = [toPassword, toRename, logout, savePassword, next, confirm, back, oldPassword, newPassword, repeat, newName, renamePassword];
    }

    private UiTextBox Secret() => new(128, painter: painter) { Masked = true };

    internal IEnumerable<UiRect> AllBounds() { foreach (var control in controls) yield return control.Bounds; }

    private void Show(View target)
    {
        if (busy) return;
        view = target;
        Clear();
        statusText = "";
        IsError = false;
    }

    private void Clear()
    {
        foreach (var box in new[] { oldPassword, newPassword, repeat, renamePassword }) box.SetText("");
        if (view != View.Confirm) newName.SetText("");
    }

    private void Back()
    {
        if (view != View.Confirm) { Show(View.Overview); return; }
        if (busy) return;
        view = View.Rename; // Name bleibt stehen, das Kennwort muss neu eingegeben werden.
        renamePassword.SetText("");
        statusText = ""; IsError = false;
    }

    private void Fail(string text) { statusText = text; IsError = true; }

    private void SavePassword()
    {
        if (busy) return;
        if (newPassword.Text != repeat.Text) { Fail("Die Kennwoerter stimmen nicht ueberein."); return; }
        if (newPassword.Text.Length < 12 || newPassword.Text.Length > 128) { Fail("Das neue Kennwort braucht 12 bis 128 Zeichen."); return; }
        Begin(Dienst.ChangePassword(oldPassword.Text, newPassword.Text), "Kennwort wird geaendert ...");
    }

    private void NextRename()
    {
        if (busy) return;
        if (newName.Text.Length == 0 || renamePassword.Text.Length == 0) { Fail("Neuen Namen und aktuelles Kennwort eingeben."); return; }
        view = View.Confirm;
        statusText = "";
        IsError = false;
    }

    private void Rename()
    {
        if (!busy) Begin(Dienst.Rename(newName.Text, renamePassword.Text), "Konto wird umbenannt ...");
    }

    private void Begin(Func<Func<ResultErr>> work, string text)
    {
        var started = Dienst.Start(work);
        if (!started.IsOK()) { Fail(started.Message); return; }
        busy = true;
        statusText = text;
        IsError = false;
    }

    /// <summary>Uebernimmt ein fertiges Ergebnis der Hintergrundarbeit; Kennwoerter werden danach verworfen.</summary>
    public override void Update(long milliseconds)
    {
        if (!busy || Dienst.TakeResult() is not { } result) return;
        busy = false;
        bool renaming = view == View.Confirm;
        if (result.IsOK())
        {
            statusText = renaming ? "Konto umbenannt." : "Kennwort geaendert.";
            IsError = false;
            view = View.Overview;
            Clear();
            newName.SetText("");
        }
        else
        {
            Fail(string.IsNullOrEmpty(result.Message) ? "Vorgang fehlgeschlagen." : result.Message);
            if (renaming) view = View.Rename;
            foreach (var box in new[] { oldPassword, newPassword, repeat, renamePassword }) box.SetText("");
        }
    }

    public override void Close() { busy = false; view = View.Overview; Clear(); newName.SetText(""); }

    public override void Refresh(bool active)
    {
        bool on = active;
        // Seitenwechsel: Eingaben verwerfen, sonst bleiben Kennwoerter unsichtbar stehen.
        if (!on && !busy && (view != View.Overview || oldPassword.Text.Length + newPassword.Text.Length + repeat.Text.Length + renamePassword.Text.Length + newName.Text.Length > 0)) Close();
        bool ov = on && view == View.Overview, pw = on && view == View.Password, rn = on && view == View.Rename, cf = on && view == View.Confirm;
        toPassword.Enabled = toRename.Enabled = logout.Enabled = ov && !busy;
        oldPassword.Enabled = newPassword.Enabled = repeat.Enabled = savePassword.Enabled = pw && !busy;
        newName.Enabled = renamePassword.Enabled = next.Enabled = rn && !busy;
        confirm.Enabled = cf && !busy;
        back.Enabled = on && view != View.Overview && !busy;
    }

    /// <summary>Alles in einer Spalte unter dem Titel; je Ansicht hoechstens drei Felder, damit auch bei 16x32-Schrift nichts abgeschnitten wird.</summary>
    public override void Layout(UiRect area, UiPainter painter)
    {
        int left = area.X, inner = area.Width;
        int row = painter.GlyphHeight + 8, label = painter.GlyphHeight + 4, gap = 12;
        int top = area.Y;
        int wide = Math.Min(inner, 480);
        // Uebersicht: Abzeichen+Name, Kontoart, Verzeichnis, danach drei Knoepfe.
        int actions = top + 2 * painter.GlyphHeight + 3 * label + gap;
        int button = Math.Min(inner, Math.Max(wide, 24 * painter.GlyphWidth));
        toPassword.Bounds = new(left, actions, button, row);
        toRename.Bounds = new(left, actions + row + gap, button, row);
        logout.Bounds = new(left, actions + 2 * (row + gap), button, row);
        int y = top + label;
        foreach (var box in new[] { oldPassword, newPassword, repeat })
        {
            box.Bounds = new(left, y, wide, row);
            y += row + label;
        }
        savePassword.Bounds = new(left, y, Math.Min(inner, 12 * painter.GlyphWidth + 24), row);
        y = top + label;
        newName.Bounds = new(left, y, wide, row);
        renamePassword.Bounds = new(left, y + row + label, wide, row);
        next.Bounds = new(left, y + 2 * (row + label), Math.Min(inner, 12 * painter.GlyphWidth + 24), row);
        int warn = top + 4 * label;
        confirm.Bounds = new(left, warn + 2 * (row + gap), Math.Min(inner, 26 * painter.GlyphWidth), row);
    }

    // Zurueck-Knopf: neben Speichern/Weiter, in der Bestaetigung unter dem Hauptknopf.
    private void PlaceBack(int left, int inner)
    {
        var anchor = view == View.Password ? savePassword.Bounds : view == View.Rename ? next.Bounds : confirm.Bounds;
        int w = Math.Min(Math.Max(12 * painter.GlyphWidth + 24, 0), inner);
        back.Bounds = view == View.Confirm
            ? new(left, anchor.Y + anchor.Height + 12, w, anchor.Height)
            : new(left + anchor.Width + 12, anchor.Y, Math.Max(1, Math.Min(w, inner - anchor.Width - 12)), anchor.Height);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = area.X, inner = area.Width;
        int line = painter.GlyphHeight + 4;
        int top = y + area.Y;
        PlaceBack(left, inner);
        switch (view)
        {
            case View.Overview:
                string name = Dienst.Name() ?? "";
                int badge = 2 * painter.GlyphHeight;
                surface.FillRectangle(x + left, top, badge, badge, UiPainter.Accent);
                painter.Text(surface, name.Length > 0 ? name[..1].ToUpperInvariant() : "?", x + left + (badge - painter.GlyphWidth) / 2, top + (badge - painter.GlyphHeight) / 2, badge, UiPainter.Panel);
                painter.Text(surface, name, x + left + badge + 12, top + (badge - painter.GlyphHeight) / 2, inner - badge - 12);
                painter.Text(surface, "Kontoart: " + (Dienst.Administrator ? "Administrator" : "Benutzer"), x + left, top + badge + 4, inner, UiPainter.Secondary);
                painter.Text(surface, "Verzeichnis: " + (Dienst.Home() ?? ""), x + left, top + badge + 4 + line, inner, UiPainter.Secondary);
                toPassword.Draw(surface, painter, x, y, active); toRename.Draw(surface, painter, x, y, active); logout.Draw(surface, painter, x, y, active);
                break;
            case View.Password:
                Field(surface, x, y, left, inner, active, "Altes Kennwort", oldPassword);
                Field(surface, x, y, left, inner, active, "Neues Kennwort (12-128 Zeichen)", newPassword);
                Field(surface, x, y, left, inner, active, "Neues Kennwort wiederholen", repeat);
                savePassword.Draw(surface, painter, x, y, active); back.Draw(surface, painter, x, y, active);
                break;
            case View.Rename:
                Field(surface, x, y, left, inner, active, "Neuer Anmeldename", newName);
                Field(surface, x, y, left, inner, active, "Aktuelles Kennwort", renamePassword);
                next.Draw(surface, painter, x, y, active); back.Draw(surface, painter, x, y, active);
                break;
            default:
                painter.Paragraph(surface, $"Konto wird in \"{newName.Text}\" umbenannt. Sie werden abgemeldet; ungespeicherte Entwuerfe gehen verloren.",
                    x + left, top, inner, UiPainter.Warning);
                confirm.Draw(surface, painter, x, y, active); back.Draw(surface, painter, x, y, active);
                break;
        }
    }

    private void Field(PixelSurface surface, int x, int y, int left, int inner, bool active, string label, UiTextBox box)
    {
        painter.Text(surface, label, x + left, y + box.Bounds.Y - painter.GlyphHeight - 4, inner, UiPainter.Secondary);
        box.Draw(surface, painter, x, y, active);
    }
}
