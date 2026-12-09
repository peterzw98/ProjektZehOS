namespace ProjektZeh.Graphics;

internal enum AppIcon { Menu, Files, Terminal, Editor, Settings, Tasks, Pong, Network, Power, Speaker, SpeakerMuted, Packages }

/// <summary>Einfache Liniensymbole, direkt mit den vorhandenen Zeichenfunktionen gezeichnet.</summary>
internal static class AppIcons
{
    public const int Size = 20;

    public static void Draw(PixelSurface surface, AppIcon icon, int x, int y, int color)
    {
        switch (icon)
        {
            case AppIcon.Network:
                Outline(surface, x, y + 1, 18, 12, color);
                surface.FillRectangle(x + 8, y + 13, 2, 5, color);
                surface.FillRectangle(x + 3, y + 17, 14, 2, color);
                break;
            case AppIcon.Speaker:
            case AppIcon.SpeakerMuted:
                surface.FillRectangle(x, y + 7, 5, 6, color);
                Line(surface, x + 5, y + 7, x + 11, y + 2, color);
                Line(surface, x + 5, y + 12, x + 11, y + 17, color);
                surface.FillRectangle(x + 11, y + 2, 2, 16, color);
                if (icon == AppIcon.Speaker)
                {
                    Line(surface, x + 15, y + 7, x + 15, y + 12, color);
                    Line(surface, x + 18, y + 4, x + 18, y + 15, color);
                }
                else
                {
                    Line(surface, x + 15, y + 6, x + 19, y + 14, color);
                    Line(surface, x + 19, y + 6, x + 15, y + 14, color);
                }
                break;
            case AppIcon.Menu:
                foreach ((int left, int top) in new[] { (0, 0), (12, 0), (0, 12), (12, 12) }) Outline(surface, x + left, y + top, 8, 8, color);
                break;
            case AppIcon.Files:
                surface.FillRectangle(x + 1, y + 2, 8, 3, color);
                Outline(surface, x, y + 5, 20, 13, color);
                break;
            case AppIcon.Terminal:
                Outline(surface, x, y + 2, 20, 16, color);
                Line(surface, x + 4, y + 7, x + 7, y + 10, color);
                Line(surface, x + 7, y + 10, x + 4, y + 13, color);
                surface.FillRectangle(x + 9, y + 12, 6, 2, color);
                break;
            case AppIcon.Editor:
                Outline(surface, x + 3, y, 14, 20, color);
                for (int row = 0; row < 3; row++) surface.FillRectangle(x + 6, y + 5 + row * 4, row == 2 ? 5 : 8, 2, color);
                break;
            case AppIcon.Settings:
                for (int row = 0; row < 3; row++)
                {
                    surface.FillRectangle(x, y + 3 + row * 6, 20, 2, color);
                    surface.FillRectangle(x + (row == 1 ? 4 : row == 0 ? 12 : 14), y + 1 + row * 6, 5, 6, color);
                }
                break;
            case AppIcon.Tasks:
                Line(surface, x, y + 10, x + 5, y + 10, color);
                Line(surface, x + 5, y + 10, x + 8, y + 2, color);
                Line(surface, x + 8, y + 2, x + 12, y + 18, color);
                Line(surface, x + 12, y + 18, x + 15, y + 10, color);
                Line(surface, x + 15, y + 10, x + 19, y + 10, color);
                break;
            case AppIcon.Power:
                // Oben offener Ring als Achteck mit senkrechtem Strich.
                Line(surface, x + 5, y + 4, x + 2, y + 8, color);
                Line(surface, x + 2, y + 8, x + 2, y + 13, color);
                Line(surface, x + 2, y + 13, x + 6, y + 18, color);
                Line(surface, x + 6, y + 18, x + 13, y + 18, color);
                Line(surface, x + 13, y + 18, x + 17, y + 13, color);
                Line(surface, x + 17, y + 13, x + 17, y + 8, color);
                Line(surface, x + 17, y + 8, x + 14, y + 4, color);
                surface.FillRectangle(x + 9, y + 1, 2, 9, color);
                break;
            case AppIcon.Packages:
                // Karton: Umriss, Deckelkante, Klebestreifen.
                Outline(surface, x, y + 4, 20, 15, color);
                surface.FillRectangle(x, y + 8, 20, 2, color);
                surface.FillRectangle(x + 9, y + 4, 2, 6, color);
                Line(surface, x, y + 4, x + 4, y, color);
                Line(surface, x + 15, y, x + 18, y + 4, color);
                surface.FillRectangle(x + 4, y, 12, 2, color);
                break;
            case AppIcon.Pong:
                surface.FillRectangle(x + 1, y + 3, 3, 13, color);
                surface.FillRectangle(x + 16, y + 5, 3, 13, color);
                surface.FillRectangle(x + 9, y + 9, 3, 3, color);
                break;
        }
    }

    private static void Outline(PixelSurface surface, int x, int y, int width, int height, int color)
    {
        surface.FillRectangle(x, y, width, 2, color);
        surface.FillRectangle(x, y + height - 2, width, 2, color);
        surface.FillRectangle(x, y, 2, height, color);
        surface.FillRectangle(x + width - 2, y, 2, height, color);
    }

    private static void Line(PixelSurface surface, int x1, int y1, int x2, int y2, int color)
    {
        surface.DrawLine(x1, y1, x2, y2, color);
        surface.DrawLine(x1 + 1, y1, x2 + 1, y2, color);
    }
}
