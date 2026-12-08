using System;
using ProjektZeh.Input;
using ProjektZeh.Runtime;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>
/// Bild und Bedienung des Muenzwurfs im Anmeldefenster (320 x 200): Muenze oben, Meldung, zwei Knoepfe.
/// Was nach dem Wurf geschieht (anmelden, ausschalten), entscheidet der Aufrufer ueber <see cref="CoinFlip.State"/>.
/// </summary>
internal sealed class CoinPanel
{
    private const int MaxCoinSize = 96;
    // Mit der 16x32-Kernelschrift brauchen drei Zeilen 104 px; dann bleibt fuer die Muenze nur noch dieses Mass.
    private const int MinCoinSize = 32;
    private const int Gap = 6;
    private const int MaxLines = 3;
    private const int ButtonWidth = 120;
    private const int ButtonHeight = 32;
    private const int ButtonGap = 16;
    private readonly CoinFlip coin;
    private readonly UiPainter painter;
    private readonly UiButton kopf;
    private readonly UiButton zahl;
    private UiRect bounds;
    // Zeit des gerade behandelten Ereignisses; die Knopfaktionen kennen sie sonst nicht.
    private long now;
    // Umbruch des zuletzt gezeigten Textes; der Text wechselt selten, gezeichnet wird jedes Bild.
    private string wrappedText = "";
    private int wrappedColumns;
    private string[] lines = [];

    public CoinPanel(CoinFlip coin, UiPainter painter)
    {
        this.coin = coin;
        this.painter = painter;
        kopf = new UiButton("Kopf", () => Pick(CoinSide.Kopf));
        zahl = new UiButton("Zahl", () => Pick(CoinSide.Zahl));
        Bounds = new UiRect(0, 0, 320, 200);
    }

    public UiRect Bounds
    {
        get => bounds;
        set
        {
            bounds = value;
            int left = value.X + (value.Width - 2 * ButtonWidth - ButtonGap) / 2;
            int top = value.Y + value.Height - ButtonHeight - 12;
            kopf.Bounds = new UiRect(left, top, ButtonWidth, ButtonHeight);
            zahl.Bounds = new UiRect(left + ButtonWidth + ButtonGap, top, ButtonWidth, ButtonHeight);
        }
    }

    internal UiRect KopfBounds => kopf.Bounds;
    internal UiRect ZahlBounds => zahl.Bounds;
    /// <summary>Zeilen der Meldung im zuletzt gezeichneten Bild (Tests).</summary>
    internal string[] TextLines => lines;

    /// <summary>Fehlermeldung des letzten Tipps, etwa ohne Zufallsquelle; leer, wenn geworfen wurde.</summary>
    public string Message { get; private set; } = "";

    public void Handle(InputEvent value, long milliseconds)
    {
        if (value.Type == InputEventType.Reset)
        {
            kopf.Handle(value);
            zahl.Handle(value);
            return;
        }
        if (coin.State != CoinState.Choosing) return;
        now = milliseconds;
        if (value.Type == InputEventType.Text)
        {
            if (value.Character is 'k' or 'K') Pick(CoinSide.Kopf);
            else if (value.Character is 'z' or 'Z') Pick(CoinSide.Zahl);
            return;
        }
        // Nur Zeiger an die Knoepfe: Enter oder Leertaste wuerden sonst beide zugleich ausloesen.
        if (value.Type is InputEventType.PointerDown or InputEventType.PointerUp or InputEventType.PointerMove)
        {
            kopf.Handle(value);
            zahl.Handle(value);
        }
    }

    private void Pick(CoinSide guess)
    {
        if (coin.State != CoinState.Choosing) return;
        var result = coin.Choose(guess, now);
        Message = result.IsOK() ? "" : result.Message;
        kopf.Selected = result.IsOK() && guess == CoinSide.Kopf;
        zahl.Selected = result.IsOK() && guess == CoinSide.Zahl;
    }

    public void Render(PixelSurface surface, long milliseconds)
    {
        var previous = surface.Clip;
        surface.IntersectClip(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        try { Draw(surface, milliseconds); }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
    }

    private void Draw(PixelSurface surface, long milliseconds)
    {
        var state = coin.State;
        if (state == CoinState.Choosing) kopf.Selected = zahl.Selected = false;
        string text = state switch
        {
            CoinState.Flipping => "Die Muenze faellt ...",
            CoinState.Won => "Richtig!",
            CoinState.Lost => "Falsch. ZehOS wird ausgeschaltet.",
            _ => Message.Length > 0 ? Message : "Kopf oder Zahl? (Taste K oder Z)"
        };
        int color = state == CoinState.Lost || state == CoinState.Choosing && Message.Length > 0 ? UiPainter.Danger : UiPainter.Foreground;
        int columns = Math.Max(1, (bounds.Width - 16) / painter.GlyphWidth);
        if (!ReferenceEquals(text, wrappedText) || columns != wrappedColumns)
        {
            lines = Wrap(text, columns);
            wrappedText = text;
            wrappedColumns = columns;
        }
        int lineHeight = painter.GlyphHeight + 4;
        int textHeight = lines.Length * lineHeight - 4;

        // Muenze und Meldung teilen sich den Platz ueber den Knoepfen; mehr Zeilen machen die Muenze kleiner.
        int free = kopf.Bounds.Y - bounds.Y - 3 * Gap - textHeight;
        int coinSize = Math.Clamp(free, MinCoinSize, MaxCoinSize);
        int top = bounds.Y + Gap + Math.Max(0, free - coinSize) / 2;
        int centerX = bounds.X + bounds.Width / 2;

        // Drehung als schmaler werdende Scheibe; Breite 0 beim Seitenwechsel bleibt als Strich sichtbar.
        int width = Math.Max(4, coinSize * coin.WidthPercent(milliseconds) / 100);
        int ring = state switch { CoinState.Won => UiPainter.Success, CoinState.Lost => UiPainter.Danger, _ => UiPainter.Accent };
        UiPainter.RoundFrame(surface, centerX - width / 2, top, width, coinSize, coinSize / 2, 3, ring, UiPainter.Muted);
        if (width >= painter.GlyphWidth + 8)
        {
            string face = coin.Face(milliseconds) == CoinSide.Kopf ? "K" : "Z";
            painter.Text(surface, face, centerX - painter.GlyphWidth / 2, top + (coinSize - painter.GlyphHeight) / 2, painter.GlyphWidth);
        }

        int y = top + coinSize + Gap;
        foreach (string line in lines)
        {
            painter.Text(surface, line, centerX - line.Length * painter.GlyphWidth / 2, y, bounds.Width - 16, color);
            y += lineHeight;
        }

        bool choosing = state == CoinState.Choosing;
        kopf.Enabled = zahl.Enabled = choosing;
        kopf.Draw(surface, painter, 0, 0, choosing);
        zahl.Draw(surface, painter, 0, 0, choosing);
    }

    /// <summary>
    /// Bricht an Leerzeichen um wie <see cref="UiPainter.Paragraph"/>, aber hoechstens in <see cref="MaxLines"/> Zeilen;
    /// passt der Rest nicht, endet die letzte Zeile auf "~".
    /// </summary>
    internal static string[] Wrap(string text, int columns)
    {
        columns = Math.Max(1, columns);
        var result = new string[MaxLines];
        int count = 0;
        int start = 0;
        while (start < text.Length && count < MaxLines)
        {
            int end = Math.Min(text.Length, start + columns);
            if (end < text.Length)
            {
                int space = text.LastIndexOf(' ', end, end - start);
                if (space > start) end = space;
            }
            result[count++] = text[start..end];
            start = end;
            while (start < text.Length && text[start] == ' ') start++;
        }
        if (start < text.Length)
        {
            string last = result[count - 1];
            result[count - 1] = (last.Length >= columns ? last[..(columns - 1)] : last) + "~";
        }
        Array.Resize(ref result, count);
        return result;
    }
}
