using System;
using System.Globalization;
using System.IO;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;

namespace ProjektZeh.Graphics;

// Bedienbarkeit D8: Bildschirmfoto mit Strg+Alt+P.
internal sealed partial class Desktop
{
    private const byte ScreenshotScancode = 25;
    private bool screenshotPending;
    private int screenshotCount;
    private FileJob? screenshotJob;
    private FileService? screenshotFiles;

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
        byte[] data;
        try { data = BmpWriter.Encode(scene, width, height); }
        catch (OutOfMemoryException) { Notify("Bildschirmfoto fehlgeschlagen: Zu wenig Speicher.", true); return; }
        var home = session?.Identity.HomeDirectory ?? "";
        var stamp = getUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        // Dienst und Job gehoeren zusammen (Token, Kontomomentaufnahme): beide nur einmal anlegen.
        var files = screenshotFiles ??= createFiles();
        var job = screenshotJob ??= new FileJob(files, fileTasks);
        // Nie Vorhandenes ersetzen: WriteBytes tauscht das Ziel aus, darum den ersten freien Namen waehlen.
        var started = job.Start("Bildschirmfoto", () =>
        {
            while (true)
            {
                var name = $"Bildschirmfoto-{stamp}-{++screenshotCount}.bmp";
                var path = Path.Combine(home, name);
                var probe = files.GetFileSize(path).Status;
                if (probe.IsOK()) continue;
                // Nur NotFound heisst frei; jeder andere Fehler (Verzeichnis, gesperrt, unlesbar) bricht ab statt zu ersetzen.
                return (name, written: probe.Code == ResultCode.NotFound ? files.WriteBytes(path, data) : probe);
            }
        }, result => Notify(result.written.IsOK() ? "Bildschirmfoto gespeichert: " + result.name : "Bildschirmfoto fehlgeschlagen: " + result.written.Message,
            !result.written.IsOK()), error => Notify("Bildschirmfoto fehlgeschlagen: " + error.Message, true), cancellable: false);
        if (!started.IsOK()) Notify("Bildschirmfoto fehlgeschlagen: " + started.Message, true);
    }
}
