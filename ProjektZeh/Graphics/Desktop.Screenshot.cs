using System;
using System.Globalization;
using System.IO;
using ProjektZeh.Input;
using ProjektZeh.Storage;

namespace ProjektZeh.Graphics;

// Bedienbarkeit D8: Bildschirmfoto mit Strg+Alt+P.
internal sealed partial class Desktop
{
    private const byte ScreenshotScancode = 25;
    private bool screenshotPending;
    private int screenshotCount;
    private FileJob? screenshotJob;

    /// <summary>Wird nur bei gedruecktem Strg und Alt mit KeyDown gerufen; true, wenn die Taste das Foto ausgeloest hat.</summary>
    private bool HandleScreenshotKey(InputEvent value)
    {
        if (value.KeyCode != ScreenshotScancode || value.IsRepeat || IsLocked) return false;
        // Laeuft schon ein Foto, wird der Druck verworfen, aber verbraucht.
        if (screenshotPending || screenshotJob?.IsBusy == true) return true;
        screenshotPending = true;
        sceneDirty = true;
        return true;
    }

    /// <summary>Nach dem Kopieren des frisch gezeichneten Bilds nach scene; speichert ein angefordertes Foto.</summary>
    private void FinishScreenshot()
    {
        if (!screenshotPending) return;
        screenshotPending = false;
        sceneDirty = true;
        var data = BmpWriter.Encode(scene, width, height);
        var files = createFiles();
        var home = session?.Identity.HomeDirectory ?? "";
        var stamp = getUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var job = screenshotJob ??= new FileJob(files, fileTasks);
        // Nie Vorhandenes ersetzen: WriteBytes tauscht das Ziel aus, darum den ersten freien Namen waehlen.
        var started = job.Start("Bildschirmfoto", () =>
        {
            string name, path;
            do
            {
                name = $"Bildschirmfoto-{stamp}-{++screenshotCount}.bmp";
                path = Path.Combine(home, name);
            }
            while (files.GetFileSize(path).IsOK());
            var written = files.WriteBytes(path, data);
            return (name, written);
        }, result => Notify(result.written.IsOK() ? "Bildschirmfoto gespeichert: " + result.name : "Bildschirmfoto fehlgeschlagen: " + result.written.Message,
            !result.written.IsOK()), error => Notify("Bildschirmfoto fehlgeschlagen: " + error.Message, true), cancellable: false);
        if (!started.IsOK()) Notify("Bildschirmfoto fehlgeschlagen: " + started.Message, true);
    }
}
