using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Intro;

/// <summary>Kurze Einfuehrung nach der ersten Anmeldung (Bedienbarkeit D9); closed(nichtMehrZeigen) laeuft genau einmal beim Schliessen.</summary>
internal sealed class IntroApp : IApplication
{
    internal const string Text =
        "Willkommen bei ZehOS.\n\n" +
        "Startmenue: Kachel links in der Leiste, Alt+F1 oder die Win-Taste allein. Dort starten Sie Programme, suchen und schalten aus.\n\n" +
        "Kuerzel: Win+E Dateien, Win+D Desktop zeigen, Win+I Einstellungen, Win+Pfeile Fenster andocken, maximieren oder minimieren; Alt+Tab wechselt das Fenster.\n\n" +
        "Arbeitsflaechen: Strg+Alt+Links/Rechts oder Strg+Alt+1 bis 4; mit Umschalt wandert das Fenster mit.\n\n" +
        "Textshell: F4 wechselt zwischen Desktop und Textshell, Esc schliesst erst Menues und geht dann zur Textshell.\n\n" +
        "Alle Tastenkuerzel stehen in den Einstellungen unter \"Tastenkuerzel\".";

    private readonly UiPainter painter;
    private readonly Action<bool> closed;
    private readonly UiPanel panel = new();
    private readonly UiTextBox text;
    private readonly UiCheckBox again = new("Beim naechsten Anmelden wieder zeigen");
    private readonly UiButton close;
    private bool closeRequested, notified;

    public IntroApp(UiPainter painter, Action<bool> closed)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(closed);
        this.painter = painter;
        this.closed = closed;
        text = new UiTextBox(Text.Length, multiline: true, readOnly: true, painter: painter);
        text.SetText(Text);
        close = new UiButton("Schliessen", () => closeRequested = true) { Primary = true };
        panel.Add(text);
        panel.Add(again);
        panel.Add(close);
    }

    /// <summary>Fenstergroesse, in der der ganze Text ohne Scrollen passt (Titel 40, Rand, Haken und Knopf); der Desktop begrenzt sie auf den Bildschirm.</summary>
    public static (int Width, int Height) PreferredSize(UiPainter painter)
    {
        int width = 64 * painter.GlyphWidth + 28;
        int rows = UiTextBox.WrappedRows(Text, (width - 28) / painter.GlyphWidth);
        int row = Math.Max(32, painter.GlyphHeight + 12);
        return (width, Window.TitleHeight + 1 + 8 + rows * painter.GlyphHeight + 12 + 8 + 4 + 2 * row + 8);
    }

    public bool IsCloseRequested => closeRequested;

    /// <summary>Fuer Tests: Lage des Knopfs "Schliessen" nach dem letzten Draw.</summary>
    internal UiRect CloseBounds => close.Bounds;

    public void Start() { }
    public void Update(long milliseconds) { }
    public void Handle(InputEvent value) => panel.Handle(value);

    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active)
    {
        surface.FillRectangle(x, y, width, height, UiPainter.Background);
        int row = Math.Max(32, painter.GlyphHeight + 12);
        text.Bounds = new UiRect(8, 8, width - 16, Math.Max(40, height - 24 - 2 * row));
        again.Bounds = new UiRect(8, height - 8 - 2 * row - 4, width - 16, row);
        // Breite nach Beschriftung wie UiConfirm (UiButton laesst 16 px Rand); fest 160 px kappte "Schliessen" bei 16-px-Glyphen (DE).
        int closeWidth = Math.Max(160, close.Label.Length * painter.GlyphWidth + 32);
        close.Bounds = new UiRect(width - 8 - closeWidth, height - 8 - row, closeWidth, row);
        panel.Draw(surface, painter, x, y, active);
    }

    public void Close()
    {
        if (notified) return;
        notified = true;
        closed(again.Checked);
    }
}
