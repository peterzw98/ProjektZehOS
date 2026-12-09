using System;
using System.Collections.Generic;
using System.IO;
using ProjektZeh.Apps.FileManager;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Storage;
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
    // "Durchsuchen" (F10): eigener FileService und FileJob der Seite; ohne SettingsServices.CreateFiles fehlt der Knopf.
    private readonly UiButton? browse;
    private readonly FilePicker? picker;
    private readonly FileJob? job;
    private readonly FileService? files;
    private readonly UiControl[] controls;
    private readonly int[][] previews = new int[WallpaperImage.BuiltInNames.Length][];
    private int previewRevision = -1;
    private int previewWidth;
    private int previewHeight;

    public PersonalizationPage(UiPainter painter, DesktopPreferences preferences, SettingsServices? services = null)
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
        if (services?.CreateFiles is { } create)
        {
            files = create();
            job = new FileJob(files, services.FileTasks);
            picker = new FilePicker(files, job, painter);
            browse = new("Durchsuchen", Browse);
            controls = [light, dark, .. accents, .. wallpapers, imagePath, browse, loadImage];
        }
        else controls = [light, dark, .. accents, .. wallpapers, imagePath, loadImage];
    }

    public override string Id => "personalisierung";
    public override string Title => "Personalisierung";
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => preferences.Status;
    public override bool StatusIsError => preferences.StatusIsError;

    private void Change(DesktopSettings settings) => preferences.Apply(settings);

    internal FilePicker? Picker => picker;
    internal UiButton? BrowseButton => browse;
    internal UiTextBox ImagePath => imagePath;

    /// <summary>Dialog im Ordner des eingetragenen Bildes (sonst im Arbeitsverzeichnis), nur BMP-Dateien; die Wahl laedt das Bild sofort.</summary>
    private void Browse()
    {
        if (picker == null || job == null || files == null) return;
        if (job.IsBusy) return;
        string folder = files.CurrentDirectory, name = "";
        try
        {
            if (!string.IsNullOrWhiteSpace(imagePath.Text))
            {
                string full = Path.GetFullPath(imagePath.Text, files.CurrentDirectory);
                folder = Path.GetDirectoryName(full) is { Length: > 0 } parent ? parent : full;
                name = Path.GetFileName(full);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { }
        picker.Open(folder, false, name, ".bmp", chosen =>
        {
            imagePath.SetText(chosen);
            preferences.UseImage(chosen);
        });
    }

    public override bool Handle(InputEvent value) => picker?.Handle(value) == true;
    public override bool CapturesEscape => picker?.IsOpen == true;
    public override void Update(long milliseconds) => picker?.Update();

    public override void Close()
    {
        picker?.Cancel();
        job?.Cancel();
    }

    public override void Refresh(bool active)
    {
        var settings = preferences.Settings;
        light.Enabled = dark.Enabled = imagePath.Enabled = loadImage.Enabled = active;
        if (browse != null) browse.Enabled = active && job?.IsBusy != true;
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
        // Die Hoehe der Vorschauen folgt aus der Knopfbreite, deshalb erst die Breiten, dann die Zeile.
        UiLayout.ButtonRow(new(left, 0, inner, control), 16, PreviewWidth, painter, wallpapers);
        int buttonTop = swatchTop + swatch + 16 + line + NarrowestWallpaper() * PreviewHeight / PreviewWidth + 8;
        foreach (var button in wallpapers) button.Bounds = button.Bounds with { Y = buttonTop };
        int imageTop = buttonTop + control + 16 + line;
        int next = left + inner - UiLayout.ButtonWidth(loadImage, painter, inner / 3);
        loadImage.Bounds = new(next, imageTop, left + inner - next, control);
        if (browse != null)
        {
            int button = UiLayout.ButtonWidth(browse, painter, inner / 3);
            next -= button + 12;
            browse.Bounds = new(next, imageTop, button, control);
        }
        imagePath.Bounds = new(left, imageTop, Math.Max(1, next - 12 - left), control);
    }

    // Alle Vorschauen sind gleich gross, auch wenn die Knoepfe darunter verschieden breit sind.
    private int NarrowestWallpaper()
    {
        int width = PreviewWidth;
        foreach (var button in wallpapers) width = Math.Min(width, button.Bounds.Width);
        return width;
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
        // Vor der Ueberschrift: Sie steht ueber den Vorschauen und braucht deren Hoehe schon im ersten Bild.
        PreparePreviews();
        painter.Text(surface, "Hintergrund", left, y + wallpapers[0].Bounds.Y - previewHeight - 8 - line, inner, UiPainter.Secondary);
        for (int index = 0; index < wallpapers.Length; index++)
        {
            var bounds = wallpapers[index].Bounds;
            surface.DrawPixels(previews[index], x + bounds.X + (bounds.Width - previewWidth) / 2, y + bounds.Y - previewHeight - 8, previewWidth, previewHeight);
            wallpapers[index].Draw(surface, painter, x, y, active);
        }
        painter.Text(surface, "Eigenes Bild (BMP, 24/32 Bit, max. 4 Megapixel, 16 MiB)", left, y + imagePath.Bounds.Y - line, inner, UiPainter.Secondary);
        imagePath.Draw(surface, painter, x, y, active);
        loadImage.Draw(surface, painter, x, y, active);
        browse?.Draw(surface, painter, x, y, active);
        // Der Dialog deckt den Fensterinhalt bis ueber die Statuszeile ab (rechts endet area 24 px vor dem Fensterrand).
        picker?.Draw(surface, x, y, area.X + area.Width + 24, area.Y + area.Height, active);
    }

    // Vorschauen nur bei Theme-/Groessenwechsel neu berechnen, nicht pro Bild.
    private void PreparePreviews()
    {
        int targetWidth = NarrowestWallpaper();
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
