using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

/// <summary>
/// Rueckfrage als Karte ueber dem Fensterinhalt; solange IsOpen gilt, bekommt nur sie Eingaben.
/// Der Besitzer ruft in Handle zuerst Handle dieser Rueckfrage und hoert bei true auf, zeichnet sie in Draw zuletzt und meldet
/// CapturesEscape, solange IsOpen gilt; sonst fuehrt Esc zur Textshell statt zum Abbrechen. F4 fuehrt immer zur Textshell.
/// Zeigerkoordinaten erwartet Handle wie jede App relativ zum Fensterinhalt; Draw bekommt den Ursprung des Inhalts.
/// </summary>
internal sealed class UiConfirm
{
    private const int Padding = 20;
    private const int TitleGap = 8;
    private const int ButtonGap = 16;
    private const int BottomPadding = 16;
    private const int ButtonWidth = 160;

    private readonly UiPainter painter;
    private readonly UiPanel panel = new();
    private readonly UiButton cancel;
    private readonly UiButton confirm;
    private string title = "";
    private string message = "";
    private Action? confirmed;
    private bool danger;

    public UiConfirm(UiPainter painter)
    {
        ArgumentNullException.ThrowIfNull(painter);
        this.painter = painter;
        cancel = new UiButton("Abbrechen", Cancel);
        confirm = new UiButton("", Confirm);
        // Reihenfolge im Panel = Tab-Reihenfolge: zuerst "Abbrechen", das links steht und anfangs den Fokus hat.
        panel.Add(cancel);
        panel.Add(confirm);
    }

    public bool IsOpen { get; private set; }

    /// <summary>Zuletzt gezeichnete Karte in Bildschirmkoordinaten; leer, solange nichts gezeichnet wurde.</summary>
    internal UiRect Card { get; private set; }

    /// <summary>danger faerbt den bestaetigenden Knopf mit UiPainter.Danger. Fokus liegt anfangs auf "Abbrechen".
    /// Eine noch offene Rueckfrage wird ohne Rueckruf ersetzt.</summary>
    public void Ask(string title, string message, string confirmLabel, Action confirmed, bool danger = false)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(confirmLabel);
        ArgumentNullException.ThrowIfNull(confirmed);
        panel.Handle(new(InputEventType.Reset));
        this.title = title;
        this.message = message;
        this.confirmed = confirmed;
        this.danger = danger;
        confirm.Label = confirmLabel;
        // Eine gefaehrliche Aktion ist keine Hauptaktion in Akzentfarbe; ihre Beschriftung faerbt Draw in Danger.
        confirm.Primary = !danger;
        panel.Focus(cancel);
        IsOpen = true;
    }

    public void Cancel()
    {
        IsOpen = false;
        confirmed = null;
        panel.Handle(new(InputEventType.Reset));
    }

    private void Confirm()
    {
        var action = confirmed;
        // Erst schliessen, dann ausfuehren: Ein zweites Enter loest nichts doppelt aus, und der Rueckruf darf erneut Ask rufen.
        Cancel();
        action?.Invoke();
    }

    /// <summary>Esc = Abbrechen, Tab wechselt, Enter loest den fokussierten Knopf aus. Solange IsOpen gilt, liefert es fuer jedes
    /// Ereignis true; nur Reset geht auch an den Besitzer (false), damit dessen Steuerelemente ihren Zustand ebenfalls verlieren.</summary>
    public bool Handle(InputEvent value)
    {
        if (!IsOpen) return false;
        if (value.Type == InputEventType.Reset)
        {
            panel.Handle(value);
            return false;
        }
        if (value.Type == InputEventType.KeyDown && value.KeyCode == (byte)PhysicalKey.Escape)
        {
            // Ein gehaltenes Esc schliesst nicht mehrfach; die Wiederholung wird nur verbraucht.
            if (!value.IsRepeat) Cancel();
            return true;
        }
        panel.Handle(value);
        return true;
    }

    /// <summary>Karte zentriert, Breite min(width - 32, max(420, 40 * GlyphWidth)), Hoehe Text + 96; die Flaeche dahinter deckend in UiPainter.Panel.
    /// Text sind der Titel (eine Zeile und 8 px Abstand) und die umgebrochene Meldung.</summary>
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (!IsOpen) return;
        var previous = surface.Clip;
        surface.IntersectClip(x, y, width, height);
        try
        {
            // PixelSurface kann nicht abdunkeln; wie bei der Rueckfrage des Editors deckt eine Flaeche den Inhalt ab.
            surface.FillRectangle(x, y, width, height, UiPainter.Panel);
            int cardWidth = Math.Max(0, Math.Min(width - 32, Math.Max(420, 40 * painter.GlyphWidth)));
            int textWidth = Math.Max(painter.GlyphWidth, cardWidth - 2 * Padding);
            int textHeight = painter.GlyphHeight + TitleGap + MeasureParagraph(surface, textWidth);
            int cardHeight = textHeight + Padding + ButtonGap + UiLayout.ToolbarHeight + BottomPadding;
            int left = (width - cardWidth) / 2;
            int top = Math.Max(0, (height - cardHeight) / 2);
            Card = new(x + left, y + top, cardWidth, cardHeight);
            UiPainter.RoundFrame(surface, x + left, y + top, cardWidth, cardHeight, 12, 1, UiPainter.Border, UiPainter.Background);

            int textX = x + left + Padding;
            int textY = y + top + Padding;
            painter.Text(surface, title, textX, textY, textWidth, UiPainter.Accent);
            painter.Paragraph(surface, message, textX, textY + painter.GlyphHeight + TitleGap, textWidth);

            // Knoepfe rechtsbuendig; ihre Bounds sind relativ zum Inhalt wie die Zeigerereignisse, die Handle bekommt.
            // Mindestens 160 px; laengere Beschriftungen (etwa "Rolle aendern" bei 16-px-Glyphen) verbreitern beide Knoepfe gleich,
            // statt gekappt zu werden (UiButton laesst 16 px Rand). Obergrenze bleibt die halbe Karte.
            int labelWidth = Math.Max(cancel.Label.Length, confirm.Label.Length) * painter.GlyphWidth + 32;
            int buttonWidth = Math.Max(1, Math.Min(Math.Max(ButtonWidth, labelWidth), (cardWidth - 2 * Padding - UiLayout.Gap) / 2));
            int buttonsWidth = 2 * buttonWidth + UiLayout.Gap;
            UiLayout.Row(left + cardWidth - Padding - buttonsWidth, top + Padding + textHeight + ButtonGap, buttonsWidth, cancel, confirm);
            panel.Draw(surface, painter, x, y, active);
            if (danger) DrawDangerLabel(surface, x, y);
        }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
    }

    // Misst mit leerem Ausschnitt ueber denselben Umbruch wie beim Zeichnen, damit Hoehe und Text nie auseinanderlaufen.
    private int MeasureParagraph(PixelSurface surface, int width)
    {
        var previous = surface.Clip;
        surface.SetClip(0, 0, 0, 0);
        try { return painter.Paragraph(surface, message, 0, 0, width); }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
    }

    // UiButton kennt keine Warnfarbe (Aenderungen an UiButton liegen ausserhalb von G5). Die Beschriftung liegt an derselben Stelle
    // wie in UiButton.DrawContent und ueberdeckt genau dieselben Glyphenpixel; aendert UiButton die Lage, muss diese Stelle mitgehen
    // (Test Danger_ColorsConfirmLabelOnly).
    private void DrawDangerLabel(PixelSurface surface, int x, int y)
    {
        var bounds = confirm.Bounds;
        var previous = surface.Clip;
        surface.IntersectClip(x + bounds.X, y + bounds.Y, bounds.Width, bounds.Height);
        try
        {
            int labelWidth = Math.Min(bounds.Width - 16, confirm.Label.Length * painter.GlyphWidth);
            painter.Text(surface, confirm.Label, x + bounds.X + (bounds.Width - labelWidth) / 2,
                y + bounds.Y + (bounds.Height - painter.GlyphHeight) / 2, bounds.Width - 16, UiPainter.Danger);
        }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
    }
}
