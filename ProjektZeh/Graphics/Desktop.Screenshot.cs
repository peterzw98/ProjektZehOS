using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.SystemServices;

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
        // Ortszeit wie die Uhr der Leiste, nicht UTC.
        var stamp = LocalTime.FromUtc(getUtcNow()).Time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        // Dienst und Job gehoeren zusammen (Token, Kontomomentaufnahme): beide nur einmal anlegen.
        var files = screenshotFiles ??= createFiles();
        var job = screenshotJob ??= new FileJob(files, fileTasks);
        var started = job.Start("Bildschirmfoto", () =>
        {
            // Nie Vorhandenes ersetzen: WriteBytes tauscht das Ziel aus, darum den ersten Namen waehlen, den das Verzeichnis nicht
            // listet. Ein Fehlen per GetFileSize zu pruefen taugt im Gast nicht: das Rechtesystem lehnt dort ein nicht vorhandenes Blatt
            // als "verweigert" ab. Listenfehler (kein Home, gesperrt) brechen ab statt zu ersetzen.
            var listed = files.ListEntries(home.Length == 0 ? "." : home);
            if (!listed.IsOK()) return (name: "", written: listed.Status);
            var taken = new HashSet<string>(listed.Value!.Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
            string name;
            while (taken.Contains(name = $"Bildschirmfoto-{stamp}-{++screenshotCount}.bmp")) { }
            return (name, written: files.WriteBytes(Path.Combine(home, name), data));
        }, result => Notify(result.written.IsOK() ? "Bildschirmfoto gespeichert: " + result.name : "Bildschirmfoto fehlgeschlagen: " + result.written.Message,
            !result.written.IsOK()), error => Notify("Bildschirmfoto fehlgeschlagen: " + error.Message, true), cancellable: false);
        if (!started.IsOK()) Notify("Bildschirmfoto fehlgeschlagen: " + started.Message, true);
    }
}
