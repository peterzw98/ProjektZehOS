using System;
using ProjektZeh.Graphics;
using ProjektZeh.Input;

namespace ProjektZeh.UI;

internal readonly record struct UiRect(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) => x >= X && y >= Y && (long)x < (long)X + Width && (long)y < (long)Y + Height;
}

internal sealed class UiPainter(byte[] font, int glyphWidth, int glyphHeight)
{
    public static readonly string[] AccentNames = ["Blau", "Tuerkis", "Violett", "Orange", "Magenta", "Graphit"];
    // Helle Akzente fuer dunkle Flaechen, dunklere fuer helle Flaechen; beide mit lesbarem Kontrast.
    private static readonly uint[] DarkAccents = [0xff3daee9, 0xff3cc8b4, 0xffa98ae6, 0xfff08a4b, 0xffe46aa6, 0xffb5bdc8];
    private static readonly uint[] LightAccents = [0xff1a73b5, 0xff0f7f72, 0xff6d4fc2, 0xffc2410c, 0xffb0306f, 0xff4b5563];
    public static int Background { get; private set; }
    public static int Panel { get; private set; }
    public static int Foreground { get; private set; }
    public static int Secondary { get; private set; }
    public static int Border { get; private set; }
    public static int Muted { get; private set; }
    public static int Accent { get; private set; }
    public static int AccentText { get; private set; }
    public static int Selection { get; private set; }
    public static int Danger { get; private set; }
    public static int Success { get; private set; }
    public static int Warning { get; private set; }
    public static bool Dark { get; private set; }

    static UiPainter() => SetTheme(true, 0);

    /// <summary>
    /// Setzt die Palette. <paramref name="highContrast"/> (Bedienhilfen, S9) ersetzt sie durch Schwarz, Weiss und reine Signalfarben;
    /// <paramref name="dark"/> und <paramref name="accent"/> wirken dann nicht. Feste Farben ausserhalb der Palette (Schatten, Desktopsymbole,
    /// Zeigerumriss, Terminalprofile, Paket-Apps, Installer) erfasst das nicht.
    /// </summary>
    public static void SetTheme(bool dark, int accent, bool highContrast = false)
    {
        if (highContrast)
        {
            Dark = true;
            Background = Panel = Color(0xff000000);
            Foreground = Secondary = Border = Color(0xffffffff);
            // Grau statt Schwarz: Muted ist Flaeche aktiver Knoepfe, Alles-markieren, Spuren und Hinterlegungen; als Schwarz waere es vom
            // Hintergrund nicht zu unterscheiden (deaktivierte Knoepfe fuellen Background). Weiss darauf hat noch ueber 10:1 Kontrast.
            Muted = Color(0xff404040);
            Accent = Color(0xffffff00);
            AccentText = Color(0xff000000);
            Selection = Color(0xff0000ff);
            Danger = Color(0xffff6060);
            Success = Color(0xff60ff60);
            Warning = Color(0xffffff00);
            return;
        }
        accent = Math.Clamp(accent, 0, DarkAccents.Length - 1);
        Dark = dark;
        Background = Color(dark ? 0xff22272f : 0xffffffff);
        Panel = Color(dark ? 0xff1c2027 : 0xfff0f2f5);
        Foreground = Color(dark ? 0xffe6e8eb : 0xff1e2329);
        Secondary = Color(dark ? 0xffa3abb6 : 0xff5d6672);
        Border = Color(dark ? 0xff3a414c : 0xffc9cfd7);
        Muted = Color(dark ? 0xff2c323c : 0xffe9ecf0);
        Accent = Color(dark ? DarkAccents[accent] : LightAccents[accent]);
        AccentText = Color(dark ? 0xff0b1a24 : 0xffffffff);
        Selection = Mix(Accent, Background, 24);
        Danger = Color(dark ? 0xffef6b6b : 0xffb42318);
        Success = Color(dark ? 0xff5fd08a : 0xff1f6f43);
        Warning = Color(dark ? 0xffe8b04a : 0xff9a5b00);
    }

    public static int AccentPreview(int accent) =>
        Color((Dark ? DarkAccents : LightAccents)[Math.Clamp(accent, 0, DarkAccents.Length - 1)]);

    /// <summary>Mischt <paramref name="percent"/> Prozent von <paramref name="first"/> in <paramref name="second"/>.</summary>
    public static int Mix(int first, int second, int percent)
    {
        int Channel(int shift) => (((first >> shift) & 0xff) * percent + ((second >> shift) & 0xff) * (100 - percent)) / 100;
        return unchecked((int)0xff000000) | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    private static int Color(uint value) => unchecked((int)value);

    public int GlyphWidth { get; } = glyphWidth;
    public int GlyphHeight { get; } = glyphHeight;

    public void Text(PixelSurface surface, ReadOnlySpan<char> text, int x, int y, int width, int? color = null)
    {
        int newline = text.IndexOf('\n');
        if (newline >= 0) text = text[..newline];
        surface.DrawText(text[..Math.Min(text.Length, Math.Max(0, width / GlyphWidth))], x, y, color ?? Foreground, font, GlyphWidth, GlyphHeight);
    }

    /// <summary>Bricht an Leerzeichen um und liefert die belegte Hoehe.</summary>
    public int Paragraph(PixelSurface surface, string text, int x, int y, int width, int? color = null)
    {
        int columns = Math.Max(1, width / GlyphWidth);
        int top = y;
        int start = 0;
        while (start < text.Length)
        {
            int end = Math.Min(text.Length, start + columns);
            if (end < text.Length)
            {
                int space = text.LastIndexOf(' ', end, end - start);
                if (space > start) end = space;
            }
            Text(surface, text.AsSpan(start, end - start), x, top, width, color);
            top += GlyphHeight + 4;
            start = end;
            while (start < text.Length && text[start] == ' ') start++;
        }
        return top - y;
    }

    /// <summary>Gefuelltes Rechteck mit abgerundeten Ecken; die Ecken werden zeilenweise eingerueckt statt geglaettet.</summary>
    public static void RoundRect(PixelSurface surface, int x, int y, int width, int height, int radius, int color)
    {
        if (width <= 0 || height <= 0) return;
        radius = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        for (int row = 0; row < radius; row++)
        {
            int distance = radius - row;
            int inset = radius - (int)Math.Sqrt(radius * radius - distance * distance);
            surface.FillRectangle(x + inset, y + row, width - 2 * inset, 1, color);
            surface.FillRectangle(x + inset, y + height - 1 - row, width - 2 * inset, 1, color);
        }
        surface.FillRectangle(x, y + radius, width, height - 2 * radius, color);
    }

    /// <summary>Abgerundete Flaeche mit einfarbigem Rand der Staerke <paramref name="border"/>.</summary>
    public static void RoundFrame(PixelSurface surface, int x, int y, int width, int height, int radius, int border, int borderColor, int fill)
    {
        RoundRect(surface, x, y, width, height, radius, borderColor);
        RoundRect(surface, x + border, y + border, width - 2 * border, height - 2 * border, Math.Max(0, radius - border), fill);
    }

    public static void Frame(PixelSurface surface, UiRect bounds, int x, int y, bool focused)
    {
        int inset = focused ? 2 : 1;
        RoundFrame(surface, x + bounds.X, y + bounds.Y, bounds.Width, bounds.Height, 6, inset, focused ? Accent : Border, Background);
    }
}

internal abstract class UiControl
{
    public UiRect Bounds { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Focused { get; internal set; }
    public abstract void Handle(InputEvent value);
    public void Draw(PixelSurface surface, UiPainter painter, int x, int y, bool active)
    {
        var previous = surface.Clip;
        surface.IntersectClip(x + Bounds.X, y + Bounds.Y, Bounds.Width, Bounds.Height);
        try { DrawContent(surface, painter, x, y, active); }
        finally { surface.SetClip(previous.X, previous.Y, previous.Width, previous.Height); }
    }
    protected abstract void DrawContent(PixelSurface surface, UiPainter painter, int x, int y, bool active);
}
