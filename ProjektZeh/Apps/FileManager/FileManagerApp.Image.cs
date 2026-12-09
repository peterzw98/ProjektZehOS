using System;
using ProjektZeh.Graphics;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.FileManager;

// BMP in der Vorschau (Bedienbarkeit F11).
internal sealed partial class FileManagerApp
{
    // Dekodiertes Bild der Auswahl (bis 16 MiB), einmal je Auswahl; skaliert wird beim Zeichnen in imagePixels.
    private string? imagePath;
    private WallpaperImage? imageSource;
    private int[] imagePixels = [];
    private int imageWidth;
    private int imageHeight;
    private string imageInfo = "";
    // Vorschaugroesse des letzten Einpassversuchs. Speicherfehler nicht bei jedem Bild erneut ausloesen.
    private (int Width, int Height) imageRequested;
    private const int ImageRetryDelayMs = 1000;
    private long imageRetryAt;
    internal Func<int, int[]?> AllocatePreviewPixels { private get; set; } = BufferAllocation.TryAllocateInts;

    /// <summary>Breite und Hoehe des eingepassten Vorschaubilds, fuer Tests; (0, 0) ohne Bild.</summary>
    internal (int Width, int Height) PreviewImageSize => imagePath == null ? (0, 0) : (imageWidth, imageHeight);

    private int InfoHeight => painter.GlyphHeight + 4;

    private void ClearPreviewImage()
    {
        imagePath = null;
        imageSource = null;
        imagePixels = [];
        imageRequested = default;
        imageRetryAt = 0;
        imageWidth = imageHeight = 0;
    }

    /// <summary>true, wenn der Eintrag als Bild gezeigt wird und die Textvorschau entfaellt.</summary>
    private bool TryShowImage(FileEntry entry)
    {
        if (virtualLocation != null || !entry.Path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)) return false;
        if (sizes[list.SelectedIndex] > DesktopPreferences.MaximumImageBytes)
        {
            preview.SetText($"Bild zu gross (Grenze {DesktopPreferences.MaximumImageBytes / (1024 * 1024)} MiB).");
            return true;
        }
        if (fileJob.IsBusy)
        {
            // Nur die letzte Auswahl zaehlt; Laden und Schreiben haben Vorrang.
            previewWanted = true;
            if (running == Work.Preview) fileJob.Cancel();
            return true;
        }
        Run(Work.Preview, "", () => ReadImage(entry.Path), result =>
        {
            if (!preview.Enabled || !string.Equals(Selected?.Path, entry.Path, StringComparison.Ordinal)) return;
            if (!result.IsOK()) { preview.SetText(result.Status.Message); return; }
            imageSource = result.Value!;
            imageInfo = $"{imageSource.Width} x {imageSource.Height}";
            imagePath = entry.Path;
        }, _ => { });
        return true;
    }

    /// <summary>Laeuft auf dem Worker und fasst ausser dem Dateidienst nichts an.</summary>
    private ResultObject<WallpaperImage> ReadImage(string path)
    {
        var bytes = files.ReadBytes(path, DesktopPreferences.MaximumImageBytes);
        if (!bytes.IsOK()) return ResultObjectFactory.CreateFailure<WallpaperImage>(bytes.Status);
        try { return ResultObjectFactory.CreateSuccess(WallpaperImage.Decode(bytes.Value!, BufferAllocation.TryAllocateInts)); }
        catch (Exception exception) when (exception is ArgumentException or OutOfMemoryException) { return ResultObjectFactory.CreateFromException<WallpaperImage>(exception); }
    }

    /// <summary>Zeichnet das Vorschaubild in bounds (Bildschirmkoordinaten); ohne Bild nichts.</summary>
    private void DrawPreviewImage(PixelSurface surface, UiRect bounds)
    {
        if (imagePath == null || !string.Equals(Selected?.Path, imagePath, StringComparison.Ordinal)) return;
        if (imageSource == null || bounds.Width <= 0) return;
        // Aus dem Zwischenspeicher einpassen, wenn sich die Groesse aendert oder ein Versuch faellig ist.
        var requested = (bounds.Width, bounds.Height);
        if (imageRequested != requested || imageRetryAt != 0 && now >= imageRetryAt)
        {
            var (width, height) = ImageFit.Fit(bounds.Width, bounds.Height - InfoHeight, imageSource.Width, imageSource.Height);
            imageRequested = requested;
            imageRetryAt = 0;
            imageWidth = imageHeight = 0;
            imagePixels = [];
            if (width > 0)
            {
                if (AllocatePreviewPixels(width * height) is not { } buffer)
                {
                    imageRetryAt = now + ImageRetryDelayMs;
                    return;
                }
                imageSource.Fit(buffer, width, height);
                imagePixels = buffer;
                imageWidth = width;
                imageHeight = height;
            }
        }
        if (imageWidth <= 0) return;
        int left = bounds.X + (bounds.Width - imageWidth) / 2, top = bounds.Y + (bounds.Height - InfoHeight - imageHeight) / 2;
        surface.DrawPixels(imagePixels, left, top, imageWidth, imageHeight);
        painter.Text(surface, imageInfo, bounds.X + 4, bounds.Y + bounds.Height - painter.GlyphHeight - 2, bounds.Width - 8, UiPainter.Secondary);
    }
}
