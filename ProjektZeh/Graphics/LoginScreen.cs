using System;
using ProjektZeh.Apps.Terminal;
using ProjektZeh.Input;
using ProjektZeh.Network;
using ProjektZeh.Runtime;
using ProjektZeh.Security;
using ProjektZeh.Shell;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>Verbindet den Desktop mit der Identitaet und Shell der Textkonsole.</summary>
internal sealed record DesktopSession(AccountService Accounts, ShellService Shell, UserSession Identity,
    System.Func<ProjektZeh.Shared.ResultErr>? Shutdown = null, System.Action<byte[]>? FillRandom = null);

/// <summary>
/// Anmeldebild des Desktops; verwendet denselben Ablauf wie die Textshell. Bei bereiten Konten waehlt der Benutzer seinen Namen
/// aus einer Liste (Entscheidung E1), Ersteinrichtung und gesperrte Konten behalten die Karte mit Namenseingabe.
/// </summary>
internal sealed class LoginScreen
{
    private const int SecondaryText = unchecked((int)0xffa0afc1);
    private const int Margin = 24;
    private const int Badge = 96;
    private const int MessageLines = 3;
    private const int FieldWidth = 320;
    private readonly DesktopSession session;
    private readonly LoginFlow login;
    private readonly TerminalBuffer messages;
    private readonly UiPainter painter;
    private readonly UiTextBox input;
    private readonly UiList users = new() { Framed = false };
    private readonly System.Func<DateTime> getUtcNow;
    private readonly LoginPreferences? preferences;
    private readonly System.Func<NetworkStatus?> getNetwork;
    private string[] names = [];
    private string? lastUser;
    private int shown = -1;
    private int width, height;
    private UiRect bounds;
    private UiRect widgetArea;
    // Ab 1024 px Breite steht die Widgetspalte ueber die ganze Hoehe rechts, der Block daneben (Mitte und Textbreite ohne Ueberlappung).
    private int centre, userText;
    private int badgeTop, badge = Badge, textWidth = 680;
    // Muenzwurf (Paket D): Knopf unten rechts, dort liegt weder Liste noch Widgetspalte; das Feld ersetzt Kreis, Kennwortfeld und Meldungen.
    private readonly UiButton coinButton;
    private UiRect coinArea;
    private CoinFlip? coin;
    private CoinPanel? coinPanel;
    // Ausgeschaltet wird erst, nachdem ein Bild mit "Falsch" gezeichnet wurde (Render vor dem naechsten Update), und nur einmal je Wurf.
    private bool lostShown, shutdownCalled;
    private long now;

    public LoginScreen(DesktopSession session, UiPainter painter, int width, int height, Func<DateTime> getUtcNow,
        LoginPreferences? preferences = null, Func<NetworkStatus?>? getNetwork = null)
    {
        this.session = session;
        this.painter = painter;
        this.getUtcNow = getUtcNow;
        this.preferences = preferences;
        this.getNetwork = getNetwork ?? (() => null);
        messages = new(Math.Max(1, Math.Min(680, width - 2 * Margin) / painter.GlyphWidth), 8);
        login = new(session.Accounts, session.Shell, messages);
        input = new(128, painter: painter) { Focused = true };
        coinButton = new("Muenzwurf", OpenCoin);
        Resize(width, height);
        input.Submitted = Submit;
        ReadNames();
    }

    // Fuer Tests: sichtbarer Zustand ohne Pixelvergleich.
    internal string? SelectedName => ShowsUsers && shown >= 0 ? names[shown] : null;
    internal string Prompt => login.Prompt;
    internal bool IsBusy => login.IsBusy;
    internal int MessageCount => messages.Count;
    internal UiRect UsersBounds => users.Bounds;
    internal UiRect FieldBounds => Field;
    internal UiRect WidgetBounds => widgetArea;
    internal int TextWidth => textWidth;
    internal int MessageRight => centre + userText / 2;
    internal bool CoinOffered => coinPanel == null && OffersCoin;
    internal UiRect CoinButtonBounds => coinButton.Bounds;
    internal CoinPanel? CoinPanel => coinPanel;
    internal CoinState? CoinPhase => coin?.State;
    internal string LastMessage => messages.Count == 0 ? "" : messages.GetLine(messages.Count - 1).Trim();

    private bool ShowsUsers => login.IsActive && !session.Accounts.NeedsSetup;

    // Entscheidung E3: nur bei Konten ohne Administratorrechte, und nur wenn Kernel Ausschalten und Zufall mitgibt (nicht in Recovery-Builds).
    private bool OffersCoin => ShowsUsers && !login.IsBusy && session.Shutdown != null && session.FillRandom != null &&
        shown >= 0 && session.Accounts.AllowsCoinLogin(names[shown]);

    /// <summary>Waehrend des Wurfs und bis zum Ausschalten braucht jeder Durchlauf ein neues Bild.</summary>
    public bool NeedsAnimation => coin != null && (coin.State == CoinState.Flipping || coin.State == CoinState.Lost && !shutdownCalled);

    public void Resize(int width, int height)
    {
        this.width = width;
        this.height = height;
        int line = painter.GlyphHeight;
        // Text und Feld nie breiter als das Bild abzueglich Rand (640 Breite: 592 statt 680).
        textWidth = Math.Max(1, Math.Min(680, width - 2 * Margin));
        bounds = new((width - textWidth - 40) / 2, (height - 7 * line - 56) / 2, textWidth + 40, 7 * line + 56);
        // Karte mit Namenseingabe (Einrichtung): Feld in der Karte.
        input.Bounds = new(bounds.X + 20, bounds.Y + 3 * line + 24, textWidth, line + 12);
        // Benutzerauswahl: Block aus Kreis, Name, Feld und Meldung knapp ueber der Mitte, Widgets darueber, Liste links unten.
        // Die Uhr (zwei Zeilen + 24 px) muss immer passen: Der Kreis wird bei Platzmangel kleiner, nicht die Uhr weggelassen.
        int clock = 2 * line + 24, rest = Margin / 2 + clock + 12 + 12 + line + 12 + (line + 12) + 8 + MessageLines * (line + 2) + Margin + 12 + (line + 12);
        badge = Math.Clamp(height - rest, 48, Badge);
        int block = badge + 12 + line + 12 + (line + 12) + 8 + MessageLines * (line + 2);
        // Hoechstens so tief, dass darunter noch eine Listenzeile mit Rand passt (grosse Schrift auf 640 x 464).
        badgeTop = Math.Clamp(height * 3 / 10, Margin, Math.Max(Margin, height - Margin - 12 - (line + 12) - block));
        bool side = width >= 1024;
        int columnX = width - Margin - LoginWidget.Width;
        centre = side ? (columnX - 12) / 2 : width / 2;
        userText = side ? Math.Min(textWidth, 2 * (centre - Margin)) : textWidth;
        ReflowMessages();
        int x = centre - FieldWidth / 2;
        int field = badgeTop + badge + 12 + line + 12;
        int listTop = badgeTop + block + 12;
        int rows = Math.Max(1, Math.Min(Math.Max(1, names.Length), (height - Margin - listTop - 8) / (line + 4)));
        int widgetTop = badgeTop - 12 - clock >= Margin ? Margin : Margin / 2;
        widgetArea = side
            ? new(columnX, Margin, LoginWidget.Width, Math.Max(0, height - 2 * Margin - (line + 12) - 12))
            : new(columnX, widgetTop, LoginWidget.Width, Math.Max(0, badgeTop - widgetTop - 12));
        users.Bounds = new(Margin, Math.Max(listTop, height - Margin - (rows * (line + 4) + 8)), 220, rows * (line + 4) + 8);
        useField = new(x, field, FieldWidth, line + 12);
        // Muenzfeld unter dem Namen, so hoch wie der Block ohne Name (hoechstens 200 px); die Muenze steht an Stelle des Kreises.
        int coinTop = badgeTop + line + 12;
        coinArea = new(x, coinTop, FieldWidth, Math.Min(200, badgeTop + block - coinTop));
        if (coinPanel != null) coinPanel.Bounds = coinArea;
        int buttonWidth = "Muenzwurf".Length * painter.GlyphWidth + 32;
        coinButton.Bounds = new(width - Margin - buttonWidth, height - Margin - (line + 12), buttonWidth, line + 12);
    }

    // Die Meldungen des Benutzerbilds sind schmaler als die der Karte, sobald die Widgetspalte daneben steht.
    private void ReflowMessages() => messages.Reflow(Math.Max(1, (ShowsUsers ? userText : textWidth) / painter.GlyphWidth));

    private UiRect useField;

    private UiRect Field => ShowsUsers ? useField : input.Bounds;

    public void Handle(InputEvent value)
    {
        if (!login.IsActive || login.IsBusy) return;
        if (ShowsUsers)
        {
            bool key = value.Type == InputEventType.KeyDown && !value.IsTextKey &&
                (PhysicalKey)value.KeyCode is PhysicalKey.Up or PhysicalKey.Down or PhysicalKey.PageUp or PhysicalKey.PageDown;
            bool pointer = value.Type is InputEventType.PointerDown or InputEventType.PointerScroll && users.Bounds.Contains(value.X, value.Y);
            if (key || pointer)
            {
                // Benutzerwechsel schliesst das Muenzfeld, aber nur vor dem Wurf: Ein geworfenes Ergebnis gilt fuer diesen Namen.
                if (coin != null && coin.State != CoinState.Choosing) return;
                CloseCoin();
                users.Handle(value);
                SelectionChanged();
                return;
            }
            if (coinPanel != null)
            {
                coinPanel.Handle(value, now);
                return;
            }
            // Nur Zeiger: Enter und Leertaste loesen UiButton sonst ohne Fokus aus und gehoeren dem Kennwortfeld.
            if (OffersCoin && value.Type is InputEventType.PointerDown or InputEventType.PointerUp or InputEventType.PointerMove)
            {
                coinButton.Handle(value);
                if (coinPanel != null) return;
            }
        }
        input.Handle(value);
    }

    /// <summary>
    /// Esc im Muenzfeld fuehrt vor dem Wurf zum Kennwortfeld zurueck; nach dem Wurf wird es verschluckt, damit niemand dem Ergebnis
    /// in die Textshell ausweicht. Ohne Muenzfeld falsch: Esc wechselt wie bisher zur Textshell.
    /// </summary>
    public bool HandleEscape()
    {
        if (coin == null) return false;
        if (coin.State == CoinState.Choosing) CloseCoin();
        return true;
    }

    private void OpenCoin()
    {
        if (!OffersCoin) return;
        // Je Oeffnen ein neuer Wurf; CoinFlip.Reset nur nach Lost oder Fehler, nie nach Won (das waere ein zweiter Wurf).
        coin = new CoinFlip(session.FillRandom!);
        coinPanel = new CoinPanel(coin, painter) { Bounds = coinArea };
        lostShown = shutdownCalled = false;
        input.SetText("");
        messages.Clear();
    }

    private void CloseCoin()
    {
        coin = null;
        coinPanel = null;
    }

    private void SelectionChanged()
    {
        if (users.SelectedIndex == shown) return;
        shown = users.SelectedIndex;
        login.Reset();
        input.SetText("");
        messages.Clear();
    }

    /// <summary>Uebernimmt fertige Kennwortpruefungen und meldet, ob sich die Anzeige dadurch geaendert hat.</summary>
    public bool Update(long milliseconds)
    {
        now = milliseconds;
        bool changed = session.Shell.Poll(messages);
        return UpdateCoin(milliseconds) || changed;
    }

    private bool UpdateCoin(long milliseconds)
    {
        if (coin == null) return false;
        if (coin.State == CoinState.Lost)
        {
            // Erst zeichnen lassen: Das Bild "Falsch. ZehOS wird ausgeschaltet." muss vor dem Ausschalten auf dem Schirm stehen.
            if (!lostShown) return true;
            if (shutdownCalled) return false;
            shutdownCalled = true;
            var result = session.Shutdown!();
            // Erfolg kehrt im Kernel nicht zurueck; tut er es doch (Tests), bleibt das Verloren-Bild ohne zweiten Versuch stehen.
            if (result.IsOK()) return false;
            coin.Reset();
            CloseCoin();
            messages.Clear();
            messages.WriteLine(result.Message);
            return true;
        }
        if (!coin.Update(milliseconds)) return false;
        if (coin.State == CoinState.Won)
        {
            // Gewonnen: anmelden; der Desktop entsperrt ueber den Generationswechsel und ruft Reset.
            var result = session.Accounts.CoinLogin(session.Identity, names[shown]);
            CloseCoin();
            if (result.IsOK()) session.Shell.ResetDirectory(session.Identity.HomeDirectory!);
            else messages.WriteLine(result.Message);
        }
        return true;
    }

    /// <summary>
    /// Meldet direkt ab, damit eine laufende oder offene Kennwortabfrage der Textshell das Abmelden nicht verhindert.
    /// Laufende Berechnungen pruefen beim Uebernehmen erneut die Berechtigung.
    /// </summary>
    public void Logout()
    {
        session.Shell.CancelSecretInput();
        session.Identity.Logout();
    }

    public void Reset()
    {
        if (session.Identity.UserName is { } user) lastUser = user;
        CloseCoin();
        login.Reset();
        input.SetText("");
        messages.Clear();
        ReadNames();
    }

    // Die Liste kommt aus dem Konto: Reset laeuft bei jedem Identitaetswechsel, der Konstruktor beim Start.
    private void ReadNames()
    {
        names = session.Accounts.LoginNames();
        ReflowMessages();
        users.SetItems(names);
        int index = lastUser == null ? -1 : Array.FindIndex(names, name => string.Equals(name, lastUser, StringComparison.OrdinalIgnoreCase));
        if (index > 0) users.Select(index);
        shown = users.SelectedIndex;
        Resize(width, height);
    }

    private void Submit()
    {
        if (ShowsUsers)
        {
            if (shown < 0) return;
            string password = input.Text;
            input.SetText("");
            messages.Clear();
            login.Reset();
            var named = login.Submit(names[shown]);
            var result = named.IsOK() ? login.Submit(password) : named;
            if (!result.IsOK()) messages.WriteLine(result.Message);
            return;
        }
        var step = login.Submit(input.Text);
        input.SetText("");
        if (!step.IsOK()) messages.WriteLine(step.Message);
    }

    public void Render(PixelSurface surface, long milliseconds)
    {
        if (ShowsUsers) RenderUsers(surface, milliseconds);
        else RenderCard(surface);
    }

    private void RenderUsers(PixelSurface surface, long milliseconds)
    {
        int line = painter.GlyphHeight;
        var settings = preferences?.Settings ?? new LoginSettings();
        var context = new LoginWidgetContext(getUtcNow(), milliseconds, getNetwork(), settings.Greeting);
        LoginWidget.DrawColumn(surface, painter, widgetArea, settings.Widgets, context);
        users.Focused = false;
        users.Draw(surface, painter, 0, 0, true);
        string name = shown >= 0 ? names[shown] : "";
        if (coinPanel != null)
        {
            painter.Text(surface, name, centre - Math.Min(name.Length * painter.GlyphWidth, FieldWidth) / 2, badgeTop, FieldWidth, UiPainter.Foreground);
            coinPanel.Render(surface, milliseconds);
            if (coin!.State == CoinState.Lost) lostShown = true;
            return;
        }
        if (OffersCoin) coinButton.Draw(surface, painter, 0, 0, true);
        UiPainter.RoundRect(surface, centre - badge / 2, badgeTop, badge, badge, badge / 2, UiPainter.Accent);
        if (name.Length > 0)
            painter.Text(surface, stackalloc char[] { char.ToUpperInvariant(name[0]) }, centre - painter.GlyphWidth / 2, badgeTop + (badge - line) / 2, painter.GlyphWidth, UiPainter.AccentText);
        int nameTop = badgeTop + badge + 12;
        painter.Text(surface, name, centre - Math.Min(name.Length * painter.GlyphWidth, FieldWidth) / 2, nameTop, FieldWidth, UiPainter.Foreground);
        input.Bounds = useField;
        input.Masked = true;
        input.Draw(surface, painter, 0, 0, true);
        string status = login.IsBusy ? "Kennwort wird geprueft ..." : "";
        int top = useField.Y + useField.Height + 8;
        // Meldungen duerfen breiter sein als das Feld; zentriert, damit zwei Zeilen im Puffer lesbar bleiben.
        int first = Math.Max(0, messages.Count - MessageLines);
        if (status.Length > 0) painter.Text(surface, status, centre - status.Length * painter.GlyphWidth / 2, top, userText, SecondaryText);
        else
            for (int index = first; index < messages.Count; index++)
            {
                string text = messages.GetLine(index).Trim();
                painter.Text(surface, text, centre - Math.Min(text.Length * painter.GlyphWidth, userText) / 2, top + (index - first) * (line + 2), userText, SecondaryText);
            }
    }

    private void RenderCard(PixelSurface surface)
    {
        input.Bounds = new(bounds.X + 20, bounds.Y + 3 * painter.GlyphHeight + 24, textWidth, painter.GlyphHeight + 12);
        int line = painter.GlyphHeight;
        int x = bounds.X + 20;
        UiPainter.Frame(surface, bounds, 0, 0, true);
        if (!login.IsActive)
        {
            painter.Text(surface, "ZehOS - Konten gesperrt", x, bounds.Y + 16, textWidth);
            painter.Text(surface, session.Accounts.LockedReason, x, bounds.Y + 16 + line, textWidth, SecondaryText);
            painter.Text(surface, "Esc: Textshell, log zeigt die Ursache.", x, bounds.Y + 16 + 2 * line, textWidth, SecondaryText);
            return;
        }
        input.Masked = login.IsSecret;
        painter.Text(surface, $"ZehOS - {login.Title}", x, bounds.Y + 16, textWidth);
        if (session.Accounts.NeedsSetup) painter.Text(surface, "Noch kein Benutzer vorhanden.", x, bounds.Y + 16 + line, textWidth, SecondaryText);
        painter.Text(surface, login.IsBusy ? "Kennwort wird geprueft ..." : login.Prompt, x, bounds.Y + 2 * line + 20, textWidth);
        input.Draw(surface, painter, 0, 0, true);
        // Lange Meldungen umbrechen im Puffer; die letzten zwei Zeilen zeigen das Ergebnis.
        for (int index = System.Math.Max(0, messages.Count - 2); index < messages.Count; index++)
            painter.Text(surface, messages.GetLine(index), x, bounds.Y + (4 + index - System.Math.Max(0, messages.Count - 2)) * line + 44, textWidth, SecondaryText);
    }
}
