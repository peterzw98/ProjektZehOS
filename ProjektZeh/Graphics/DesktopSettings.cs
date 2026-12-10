using System;
using System.Threading;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

internal sealed record DesktopSettings
{
    public const int CustomWallpaper = 4;
    /// <summary>Laengste gespeicherte Bildangabe; laengere verwirft <see cref="Parse"/>.</summary>
    public const int MaximumImageLength = 240;
    public bool Dark { get; init; } = true;
    public int Accent { get; init; }
    public int Wallpaper { get; init; }
    public string Image { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public bool DisplayConfirmed { get; init; }
    /// <summary>Gesamtlautstaerke 0..100 und Stumm (Seite "Ton").</summary>
    public int Volume { get; init; } = 80;
    public bool Muted { get; init; }
    public const int MaximumShortcuts = 32;
    /// <summary>Namen der Desktopverknuepfungen; <see langword="null"/> bedeutet die eingebaute Standardauswahl.</summary>
    public string[]? Shortcuts { get; init; }
    /// <summary>Hoher Kontrast (Seite „Bedienhilfen“, S9).</summary>
    public bool HighContrast { get; init; }
    public const int MaximumPins = 6;
    /// <summary>In der Taskleiste angeheftete Apps (S10); <see langword="null"/> bedeutet Dateien, Terminal, Einstellungen.</summary>
    public string[]? Pins { get; init; }
    /// <summary>Die Einfuehrung wurde gezeigt (D9).</summary>
    public bool IntroShown { get; init; }

    public string Serialize() => $"version=2\ndark={Dark}\naccent={Accent}\nwallpaper={Wallpaper}\nimage={Image}\nvolume={Volume}\nmuted={Muted}\n" +
        (DisplayConfirmed && DisplayMode.IsSupportedSize(Width, Height) ? $"displayConfirmed=True\nwidth={Width}\nheight={Height}\n" : "") +
        (Shortcuts == null ? "" : $"shortcuts={string.Join('|', Shortcuts)}\n") +
        // Neue Schluessel nur, wenn sie vom Standard abweichen: Dateien ohne diese Wahl bleiben Zeichen fuer Zeichen gleich.
        (HighContrast ? "highContrast=True\n" : "") +
        (Pins == null ? "" : $"pins={string.Join('|', Pins)}\n") +
        (IntroShown ? "introShown=True\n" : "");

    public static DesktopSettings Parse(string text)
    {
        var value = new DesktopSettings();
        int width = value.Width, height = value.Height;
        bool confirmed = false;
        foreach (string line in text.Split('\n'))
        {
            int separator = line.IndexOf('=');
            if (separator < 0) continue;
            string key = line[..separator].Trim(), data = line[(separator + 1)..].Trim();
            // Unbekannte oder ungueltige Werte behalten den sicheren Standard; der Desktop startet trotzdem.
            switch (key)
            {
                case "dark" when bool.TryParse(data, out bool dark): value = value with { Dark = dark }; break;
                case "accent" when int.TryParse(data, out int accent) && accent >= 0 && accent < UiPainter.AccentNames.Length:
                    value = value with { Accent = accent }; break;
                case "wallpaper" when int.TryParse(data, out int wallpaper) && wallpaper is >= 0 and <= CustomWallpaper:
                    value = value with { Wallpaper = wallpaper }; break;
                case "image" when data.Length <= MaximumImageLength: value = value with { Image = data }; break;
                case "volume" when int.TryParse(data, out int volume) && volume is >= 0 and <= 100: value = value with { Volume = volume }; break;
                case "muted" when bool.TryParse(data, out bool muted): value = value with { Muted = muted }; break;
                case "width" when int.TryParse(data, out int parsed): width = parsed; break;
                case "height" when int.TryParse(data, out int parsed): height = parsed; break;
                case "displayConfirmed" when bool.TryParse(data, out bool parsed): confirmed = parsed; break;
                case "shortcuts" when data.Length <= 2048:
                    var names = data.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    value = value with { Shortcuts = names.Length <= MaximumShortcuts ? names : names[..MaximumShortcuts] }; break;
                case "highContrast" when bool.TryParse(data, out bool contrast): value = value with { HighContrast = contrast }; break;
                case "pins" when data.Length <= 2048:
                    var pins = data.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    value = value with { Pins = pins.Length <= MaximumPins ? pins : pins[..MaximumPins] }; break;
                case "introShown" when bool.TryParse(data, out bool intro): value = value with { IntroShown = intro }; break;
            }
        }
        if (value.Wallpaper == CustomWallpaper && value.Image.Length == 0) value = value with { Wallpaper = 0 };
        // Alte Dateien enthalten auch ungefragt gespeicherte Standardaufloesungen und gelten daher nicht als bestaetigt.
        return confirmed && DisplayMode.IsSupportedSize(width, height) ? value with { Width = width, Height = height, DisplayConfirmed = true } : value;
    }

    /// <summary>
    /// #1032, Umbenennen eines Kontos: Das eigene Hintergrundbild steht mit absolutem Pfad in der Datei. Liegt es im alten
    /// Benutzerverzeichnis, zeigt die Zeile danach in das neue; alle anderen Zeilen bleiben Zeichen fuer Zeichen. Ergebnis null: nichts zu
    /// aendern. Fehler, wenn der neue Pfad laenger als <see cref="MaximumImageLength"/> wuerde (Parse verwuerfe ihn sonst still).
    /// </summary>
    public static ResultObject<string?> RebaseImage(string text, string oldHome, string newHome, StringComparison comparison)
    {
        string[] lines = text.Split('\n');
        bool changed = false;
        for (int i = 0; i < lines.Length; i++)
        {
            int separator = lines[i].IndexOf('=');
            if (separator < 0 || lines[i][..separator].Trim() != "image") continue;
            string image = lines[i][(separator + 1)..].Trim();
            bool inside = string.Equals(image, oldHome, comparison) || image.StartsWith(oldHome + "/", comparison);
            if (!inside) continue;
            string rebased = newHome + image[oldHome.Length..];
            if (rebased.Length > MaximumImageLength)
                return ResultObjectFactory.CreateFailure<string?>(ResultCode.InvalidArgument,
                    "Der Pfad des Hintergrundbilds wuerde mit dem neuen Namen zu lang; anderes Bild waehlen oder kuerzeren Namen nehmen.");
            lines[i] = "image=" + rebased;
            changed = true;
        }
        return ResultObjectFactory.CreateSuccess<string?>(changed ? string.Join('\n', lines) : null);
    }
}

internal sealed class DesktopPreferences
{
    public const int MaximumImageBytes = 16 * 1024 * 1024;
    public const string FileName = "zehos-desktop.conf";
    private readonly FileService files;
    private readonly DeferredSave? deferred;
    // Ein Schreibvorgang zur Zeit, vor StorageLock: sonst koennte der Worker einen aelteren Stand nach dem neueren schreiben.
    private readonly object saveSync = new();
    private int backgroundSaves;
    public DesktopSettings Settings { get; private set; } = new();
    public WallpaperImage? CustomImage { get; private set; }
    public string Status { get; private set; } = "Noch nicht gespeichert";
    public bool StatusIsError { get; private set; }
    /// <summary>Steigt bei jeder sichtbaren Aenderung, damit der Desktop Vorberechnetes erneuert.</summary>
    public int Revision { get; private set; }

    /// <summary>Steigt nach jedem Speichern im Hintergrund, damit der Desktop den neuen Status zeichnet.</summary>
    public int BackgroundSaves => Volatile.Read(ref backgroundSaves);

    /// <param name="deferred">Speichert <see cref="ApplyDeferred"/> im Hintergrund; null (Hosttests): sofort.</param>
    public DesktopPreferences(FileService files, DeferredSave? deferred = null)
    {
        this.files = files;
        this.deferred = deferred;
        var loaded = files.ReadText(FileName);
        if (loaded.IsOK())
        {
            Settings = DesktopSettings.Parse(loaded.Value!);
            Status = "Einstellungen geladen";
            if (Settings.Wallpaper == DesktopSettings.CustomWallpaper && !LoadImage(Settings.Image).IsOK())
            {
                Settings = Settings with { Wallpaper = 0 };
                SetStatus("Eigenes Hintergrundbild fehlt oder ist ungültig; Standardbild aktiv.", true);
            }
        }
        UiPainter.SetTheme(Settings.Dark, Settings.Accent, Settings.HighContrast);
    }

    /// <summary>Uebernimmt die Werte sofort und versucht sie dauerhaft zu speichern.</summary>
    public ResultErr Apply(DesktopSettings settings)
    {
        Use(settings);
        return Save();
    }

    /// <summary>
    /// Wie <see cref="Apply"/>, speichert aber im Hintergrund, damit die Oberflaeche nicht auf die Platte wartet (Lautstaerke und
    /// Stumm bei laufendem Video, #1156). Das Ergebnis steht danach in <see cref="Status"/>.
    /// </summary>
    public void ApplyDeferred(DesktopSettings settings)
    {
        Use(settings);
        if (deferred == null) { Save(); return; }
        SetStatus("Wird gespeichert …", false);
        deferred.Run(() =>
        {
            Save();
            Interlocked.Increment(ref backgroundSaves);
        });
    }

    /// <summary>Wartet, bis ein Speichern im Hintergrund fertig ist (vor einem Benutzerwechsel).</summary>
    public void Flush() => deferred?.Flush();

    private void Use(DesktopSettings settings)
    {
        Settings = settings;
        Revision++;
        UiPainter.SetTheme(settings.Dark, settings.Accent, settings.HighContrast);
    }

    /// <summary>Laedt ein eigenes Bild; bei Fehlern bleibt der bisherige Hintergrund unveraendert.</summary>
    public ResultErr UseImage(string path)
    {
        var result = LoadImage(path);
        if (!result.IsOK())
        {
            SetStatus("Bild nicht übernommen: " + result.Message + " Bisheriger Hintergrund bleibt.", true);
            return result;
        }
        return Apply(Settings with { Wallpaper = DesktopSettings.CustomWallpaper, Image = path });
    }

    private ResultErr LoadImage(string path)
    {
        var bytes = files.ReadBytes(path, MaximumImageBytes);
        if (!bytes.IsOK()) return bytes.Status;
        try { CustomImage = WallpaperImage.Decode(bytes.Value!); return ResultErr.CreateSuccess(); }
        catch (ArgumentException exception) { return ResultErr.CreateFromException(exception); }
    }

    public ResultErr Save()
    {
        lock (saveSync)
        {
            var result = files.WriteText(FileName, Settings.Serialize());
            if (result.IsOK()) SetStatus("Gespeichert in " + files.CurrentDirectory.TrimEnd('/') + "/" + FileName, false);
            // Die technische Ursache steht im Ergebnis; sichtbar bleibt eine kurze, verstaendliche Meldung.
            else SetStatus("Nur für diese Sitzung: Speichern fehlgeschlagen (Datenlaufwerk eingebunden?).", true);
            return result;
        }
    }

    private void SetStatus(string text, bool error)
    {
        Status = text;
        StatusIsError = error;
    }
}
