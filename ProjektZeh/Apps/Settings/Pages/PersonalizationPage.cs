using System;
using System.Collections.Generic;
using ProjektZeh.Graphics;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Personalisierung“: Farbschema, Akzentfarbe, Hintergrund und eigenes Bild des Benutzers.</summary>
internal sealed class PersonalizationPage : SettingsPage
{
    private const int PreviewWidth = 192;
    private const int PreviewHeight = 108;
    private readonly DesktopPreferences preferences;
    private readonly UiButton light;
    private readonly UiButton dark;
    private readonly UiButton[] accents = new UiButton[UiPainter.AccentNames.Length];
    private readonly UiButton[] wallpapers = new UiButton[WallpaperImage.BuiltInNames.Length];
    private readonly UiTextBox imagePath;
    private readonly UiButton loadImage;
    private readonly UiControl[] controls;
    private readonly int[][] previews = new int[WallpaperImage.BuiltInNames.Length][];
    private int previewRevision = -1;
    private int previewWidth;
    private int previewHeight;

    public PersonalizationPage(UiPainter painter, DesktopPreferences preferences)
    {
        this.preferences = preferences;
        light = new("Hell", () => Change(preferences.Settings with { Dark = false }));
        dark = new("Dunkel", () => Change(preferences.Settings with { Dark = true }));
        for (int index = 0; index < accents.Length; index++)
        {
            int accent = index;
            accents[index] = new(UiPainter.AccentNames[index], () => Change(preferences.Settings with { Accent = accent }));
        }
        for (int index = 0; index < wallpapers.Length; index++)
        {
            int wallpaper = index;
            wallpapers[index] = new(WallpaperImage.BuiltInNames[index], () => Change(preferences.Settings with { Wallpaper = wallpaper }));
        }
        imagePath = new UiTextBox(240, painter: painter);
        imagePath.SetText(preferences.Settings.Image.Length > 0 ? preferences.Settings.Image : "/data/hintergrund.bmp");
        loadImage = new("Laden", () => preferences.UseImage(imagePath.Text));
        imagePath.Submitted = () => preferences.UseImage(imagePath.Text);
        controls = [light, dark, .. accents, .. wallpapers, imagePath, loadImage];
    }

    public override string Id => "personalisierung";
    public override string Title => "Personalisierung";
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => preferences.Status;
    public override bool StatusIsError => preferences.StatusIsError;

    private void Change(DesktopSettings settings) => preferences.Apply(settings);

    public override void Refresh(bool active)
    {
        var settings = preferences.Settings;
        light.Enabled = dark.Enabled = imagePath.Enabled = loadImage.Enabled = active;
        light.Selected = !settings.Dark;
        dark.Selected = settings.Dark;
        for (int index = 0; index < accents.Length; index++)
        {
            accents[index].Enabled = active;
            accents[index].Selected = settings.Accent == index;
            accents[index].Swatch = UiPainter.AccentPreview(index);
        }
        for (int index = 0; index < wallpapers.Length; index++)
        {
            wallpapers[index].Enabled = active;
            wallpapers[index].Selected = settings.Wallpaper == index;
        }
    }

    public override void Layout(UiRect area, UiPainter painter)
    {
        int line = painter.GlyphHeight + 8;
        int control = painter.GlyphHeight + 16;
        int left = area.X, inner = area.Width;
        int top = area.Y + 16 + line;
        light.Bounds = new(left, top, Math.Min(200, (inner - 12) / 2), control);
        dark.Bounds = new(left + light.Bounds.Width + 12, top, light.Bounds.Width, control);
        int swatchTop = top + control + 16 + line;
        int swatch = Math.Min(control, (inner - 5 * 12) / accents.Length);
        for (int index = 0; index < accents.Length; index++) accents[index].Bounds = new(left + index * (swatch + 12), swatchTop, swatch, swatch);
        int cell = Math.Min(PreviewWidth, (inner - 3 * 16) / wallpapers.Length);
        int buttonTop = swatchTop + swatch + 16 + line + cell * PreviewHeight / PreviewWidth + 8;
        for (int index = 0; index < wallpapers.Length; index++) wallpapers[index].Bounds = new(left + index * (cell + 16), buttonTop, cell, control);
        int imageTop = buttonTop + control + 16 + line;
        int button = Math.Min(160, inner / 3);
        imagePath.Bounds = new(left, imageTop, inner - button - 12, control);
        loadImage.Bounds = new(left + inner - button, imageTop, button, control);
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = x + area.X, inner = area.Width;
        int line = painter.GlyphHeight + 8;
        painter.Text(surface, "Farbschema", left, y + light.Bounds.Y - line, inner, UiPainter.Secondary);
        light.Draw(surface, painter, x, y, active);
        dark.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Akzentfarbe: " + UiPainter.AccentNames[preferences.Settings.Accent], left, y + accents[0].Bounds.Y - line, inner, UiPainter.Secondary);
        foreach (var button in accents) button.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Hintergrund", left, y + wallpapers[0].Bounds.Y - previewHeight - 8 - line, inner, UiPainter.Secondary);
        PreparePreviews();
        for (int index = 0; index < wallpapers.Length; index++)
        {
            var bounds = wallpapers[index].Bounds;
            surface.DrawPixels(previews[index], x + bounds.X, y + bounds.Y - previewHeight - 8, previewWidth, previewHeight);
            wallpapers[index].Draw(surface, painter, x, y, active);
        }
        painter.Text(surface, "Eigenes Bild (BMP, 24/32 Bit, max. 4 Megapixel, 16 MiB)", left, y + imagePath.Bounds.Y - line, inner, UiPainter.Secondary);
        imagePath.Draw(surface, painter, x, y, active);
        loadImage.Draw(surface, painter, x, y, active);
    }

    // Vorschauen nur bei Theme-/Groessenwechsel neu berechnen, nicht pro Bild.
    private void PreparePreviews()
    {
        int targetWidth = Math.Min(PreviewWidth, wallpapers[0].Bounds.Width);
        int targetHeight = targetWidth * PreviewHeight / PreviewWidth;
        if (previewRevision == preferences.Revision && targetWidth == previewWidth && previews[0] != null) return;
        previewWidth = targetWidth;
        previewHeight = targetHeight;
        for (int index = 0; index < previews.Length; index++)
        {
            if (previews[index]?.Length != previewWidth * previewHeight) previews[index] = new int[previewWidth * previewHeight];
            WallpaperImage.Create(previews[index], previewWidth, previewHeight, index, preferences.Settings.Dark, UiPainter.Accent);
        }
        previewRevision = preferences.Revision;
    }
}
