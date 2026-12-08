using System;
using System.Collections.Generic;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Graphics;

/// <summary>
/// Aussehen des Anmeldebildschirms fuer alle Benutzer (Entscheidung E4 des Anmeldebildschirm-Plans): vor der Anmeldung ist noch
/// kein Benutzer bekannt, persoenliche Einstellungen liegen im geschuetzten Heimatverzeichnis.
/// </summary>
internal sealed record LoginSettings
{
    public const int MaximumGreeting = 80;
    public bool Dark { get; init; } = true;
    public int Accent { get; init; }
    /// <summary>0 bis 3, Index in <see cref="WallpaperImage.BuiltInNames"/>; ein eigenes Bild gibt es hier nicht.</summary>
    public int Wallpaper { get; init; }
    /// <summary>Reihenfolge = Anzeige; unbekannte und doppelte Ids verwirft <see cref="Parse"/>.</summary>
    public string[] Widgets { get; init; } = ["clock", "date"];
    public string Greeting { get; init; } = "";

    public string Serialize() =>
        $"version=1\ndark={Dark}\naccent={Accent}\nwallpaper={Wallpaper}\nwidgets={string.Join(',', Widgets)}\n" +
        // Ein Zeilenumbruch in der Begruessung wuerde die Datei in eine weitere Zeile schreiben und dort als Schluessel gelesen.
        $"greeting={Greeting.Replace('\r', ' ').Replace('\n', ' ')}\n";

    /// <summary>Defekte oder unbekannte Werte fallen einzeln auf den Standard; der Anmeldebildschirm erscheint immer.</summary>
    public static LoginSettings Parse(string text)
    {
        var value = new LoginSettings();
        foreach (string line in text.Split('\n'))
        {
            int separator = line.IndexOf('=');
            if (separator < 0) continue;
            string key = line[..separator].Trim(), data = line[(separator + 1)..].Trim();
            switch (key)
            {
                case "dark" when bool.TryParse(data, out bool dark): value = value with { Dark = dark }; break;
                case "accent" when int.TryParse(data, out int accent) && accent >= 0 && accent < UiPainter.AccentNames.Length:
                    value = value with { Accent = accent }; break;
                case "wallpaper" when int.TryParse(data, out int wallpaper) && wallpaper >= 0 && wallpaper < WallpaperImage.BuiltInNames.Length:
                    value = value with { Wallpaper = wallpaper }; break;
                // Leerer Wert: ausdruecklich keine Widgets; nur ein fehlender Schluessel ergibt die Standardauswahl.
                case "widgets" when data.Length <= 256: value = value with { Widgets = KnownWidgets(data.Split(',', StringSplitOptions.TrimEntries)) }; break;
                case "greeting": value = value with { Greeting = data.Length <= MaximumGreeting ? data : data[..MaximumGreeting] }; break;
            }
        }
        return value;
    }

    /// <summary>Behaelt nur Ids aus <see cref="LoginWidget.All"/>, jede einmal, in der gegebenen Reihenfolge.</summary>
    private static string[] KnownWidgets(string[] ids)
    {
        var result = new List<string>(LoginWidget.All.Length);
        foreach (string id in ids)
        {
            if (result.Contains(id)) continue;
            foreach (var widget in LoginWidget.All)
                if (string.Equals(widget.Id, id, StringComparison.Ordinal)) { result.Add(id); break; }
        }
        return result.ToArray();
    }
}

/// <summary>
/// Laedt und speichert <see cref="LoginSettings"/> in <see cref="FileName"/> neben der Kontendatei. Der Name beginnt mit
/// ".zehos-": Dateien-App und Shell erreichen ihn wie .zehos-commands.db nicht (FileAccessControl.IsManagedPath ueber
/// PathComponent.IsValid, im Root-Profil zusaetzlich /etc/zehos); schreiben kann nur <see cref="Apply"/> eines Administrators.
/// </summary>
internal sealed class LoginPreferences(AccountService accounts)
{
    public const string FileName = ".zehos-login.conf";
    public LoginSettings Settings { get; private set; } = new();
    /// <summary>Steigt bei jeder sichtbaren Aenderung, damit der Desktop Hintergrund und Farben erneuert.</summary>
    public int Revision { get; private set; }

    /// <summary>Nur Administratoren bearbeiten die Einstellungen; steuert, ob die Einstellungsseite erscheint.</summary>
    public bool CanEdit(UserSession actor) => accounts.IsAdmin(actor);

    /// <summary>Liest ohne Anmeldung. Fehlende Datei: Standard und Erfolg; ein Lesefehler setzt ebenfalls den Standard und meldet ihn.</summary>
    public ResultErr Load()
    {
        var read = accounts.MetadataFiles.ReadText(FileName, allowMissing: true);
        Use(read.IsOK() && read.Value != null ? LoginSettings.Parse(read.Value) : new LoginSettings());
        return read.Status;
    }

    /// <summary>
    /// Speichert die bereinigten Werte; erst nach erfolgreichem Schreiben gelten sie. So zeigt der Anmeldebildschirm immer den
    /// gespeicherten Stand, auch nach Abmelden und Neustart.
    /// </summary>
    public ResultErr Apply(UserSession actor, LoginSettings settings)
    {
        if (!accounts.IsAdmin(actor)) return FileAccessControl.Denied();
        var cleaned = LoginSettings.Parse(settings.Serialize());
        var written = accounts.MetadataFiles.WriteText(FileName, cleaned.Serialize());
        if (!written.IsOK()) return written;
        Use(cleaned);
        return ResultErr.CreateSuccess();
    }

    private void Use(LoginSettings settings)
    {
        // Der Record vergleicht das Widget-Feld nur als Referenz; die Textform vergleicht den Inhalt.
        if (string.Equals(settings.Serialize(), Settings.Serialize(), StringComparison.Ordinal)) return;
        Settings = settings;
        Revision++;
    }
}
