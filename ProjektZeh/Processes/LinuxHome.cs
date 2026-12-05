using System;
using System.Collections.Generic;
using ProjektZeh.Security;
using ProjektZeh.Shared;

namespace ProjektZeh.Processes;

/// <summary>
/// Konto für das Home eines Paketlaufs: Name (für <c>/home/&lt;name&gt;</c>) und Home-Ordner auf der Platte. <paramref name="Session"/> und
/// <paramref name="UserId"/> halten fest, wessen Sitzung den Lauf gestartet hat (Astra-Review #862, Befund 1): Ein Terminal kann als anderes
/// Konto angemeldet sein als der Desktop, und nur diese Sitzung zählt für Rechte und Zuordnung danach.
/// </summary>
internal readonly record struct LinuxHomeAccount(string Name, string Directory, StringComparison Comparison, UserSession Session, string UserId);

/// <summary>Ein Ordner, der aus dem Home auf der Platte in die Prozesswurzel eingehängt wird.</summary>
internal readonly record struct LinuxHomeFolder(string Name, long QuotaBytes);

/// <summary>
/// N7-home: dauerhaftes <c>/home/&lt;name&gt;</c> eines Paketlaufs mit <c>capability=files</c> (Entscheid lead1, 4.12.). Eingehängt
/// werden nur zwei Ordner aus dem Home des angemeldeten Kontos, je als eigener Plattenspeicher: <c>~/.&lt;paket-id&gt;</c> (Profil,
/// für Ladybird <c>~/.ladybird</c>) und <c>~/Downloads</c>. Der Rest von <c>/home/&lt;name&gt;</c> liegt wie <c>/tmp</c> im
/// Arbeitsspeicher und endet mit dem Lauf; so landet nichts ungewollt auf der Platte und das Paket sieht keine anderen Dateien des Kontos.
/// Plattformunabhängig, damit die Hosttests Namen, Umgebung und Grenzen prüfen; Einhängen und Rechteprüfung macht der Kernel.
/// </summary>
internal static class LinuxHome
{
    public const string DownloadsFolder = "Downloads";

    /// <summary>
    /// Kontingent für <c>~/Downloads</c>: so viele Bytes darf ein Lauf den Ordner netto wachsen lassen (je Start, Löschen gibt frei;
    /// vorhandene Dateien zählen nicht). 64 MiB nach Entscheid lead1; eine größere Zahl ist nur diese Konstante.
    /// </summary>
    public const long DownloadsQuotaBytes = 64L << 20;

    /// <summary>Kontingent für das Profil <c>~/.&lt;paket-id&gt;</c> je Start (wie jede Plattenwurzel, Lesezeichen und Einstellungen).</summary>
    public const long ProfileQuotaBytes = 64L << 20;

    /// <summary>Profilordner des Pakets: <c>.</c> und die Paket-ID (gültige IDs sind klein, ASCII, ohne '/').</summary>
    public static string ProfileFolder(string packageId) => "." + packageId;

    /// <summary>Die eingehängten Ordner, Profil zuerst.</summary>
    public static LinuxHomeFolder[] Folders(string packageId) =>
        [new(ProfileFolder(packageId), ProfileQuotaBytes), new(DownloadsFolder, DownloadsQuotaBytes)];

    /// <summary>
    /// Review #862, Befund 21: In welchem Home-Ordner ordnet der Kernel die Einträge eines Laufs dem Konto zu? Nur in
    /// <c>~/Downloads</c>: Dort sucht der Benutzer seine Dateien im Dateimanager. Das Profil <c>~/.&lt;paket-id&gt;</c> hält Caches mit
    /// vielen Dateien; sie alle einzutragen füllte die für alle Konten gemeinsame, auf 1 MiB begrenzte Rechtedatei, und der Benutzer
    /// könnte dann selbst keine Dateien mehr anlegen. Das Profil bleibt deshalb wie bisher ohne Zuordnung (ein Administrator kann
    /// einzelne Einträge mit <c>security adopt</c> zuordnen).
    /// </summary>
    public static bool AdoptsEntries(string folder) => string.Equals(folder, DownloadsFolder, StringComparison.Ordinal);

    /// <summary>Kontoname, der als Pfadteil taugt: wie <c>AccountService</c> 1–32 Zeichen aus <c>A–Z a–z 0–9 _ -</c>.</summary>
    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 32)
        {
            return false;
        }

        foreach (char c in name)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Pfad des Homes in der Prozesswurzel, relativ (wie die Speicher ihn sehen): <c>home/&lt;name&gt;</c>.</summary>
    public static string RelativeHome(string name) => "home/" + name;

    /// <summary>
    /// Umgebung mit Home: <c>HOME=/home/&lt;name&gt;</c> statt des Standards <c>HOME=/</c>, dazu <c>XDG_DATA_HOME=/.local/share</c> und
    /// <c>XDG_CONFIG_HOME=/.config</c>, damit Daten und Einstellungen nach XDG (Ladybirds sqlite-Profil, Konfiguration) wie bisher
    /// im Arbeitsspeicher bleiben und nicht über <c>$HOME/.local</c> im Home landen. Ein selbst gesetzter Wert (<c>run --pkg HOME=…</c>)
    /// bleibt; dann gilt kein Home und das Ergebnis ist false.
    /// </summary>
    public static bool WithHome(string[] environment, string name, out string[] result)
    {
        int home = Array.IndexOf(environment, "HOME=/");
        if (home < 0 || !IsValidName(name))
        {
            result = environment;
            return false;
        }

        var env = new List<string>(environment);
        env[home] = "HOME=/" + RelativeHome(name);
        AddIfMissing(env, "XDG_DATA_HOME", "/.local/share");
        AddIfMissing(env, "XDG_CONFIG_HOME", "/.config");
        result = env.ToArray();
        return true;
    }

    private static void AddIfMissing(List<string> env, string name, string value)
    {
        string prefix = name + "=";
        foreach (string entry in env)
        {
            if (entry.StartsWith(prefix, StringComparison.Ordinal))
            {
                return;
            }
        }

        env.Add(prefix + value);
    }

    /// <summary>Längste Hinweiszeile: passt in die zwei Zeilen der Statuszeile des Startmenüs.</summary>
    public const int NoticeMaxLength = 110;

    /// <summary>
    /// Review #862, Befund 24: Hinweis für den Benutzer, wenn ein Paket mit <c>capability=files</c> ohne Home startet (sonst nur
    /// seriell, und der Browser meldet nur "Benutzerordner fehlt"). Eine Zeile, Steuerzeichen werden zu Leerzeichen. Von einer
    /// Meldung des Dateidienstes (<c>cause='…' message='…'</c>) bleibt nur der Text. Ist sie länger als <see cref="NoticeMaxLength"/>,
    /// fällt ihr Anfang weg: Vorn steht der Pfad, der eigentliche Grund am Ende ("… gesperrt: mehr als 4096 Einträge.").
    /// </summary>
    public static string RefusedNotice(string reason)
    {
        const string Prefix = "Start ohne Benutzerordner: ";
        const string MessageStart = "message='";
        int at = reason.IndexOf(MessageStart, StringComparison.Ordinal);
        if (at >= 0)
        {
            reason = reason[(at + MessageStart.Length)..];
            if (reason.EndsWith('\''))
            {
                reason = reason[..^1];
            }
        }

        var text = new System.Text.StringBuilder();
        foreach (char c in reason.Trim())
        {
            text.Append(char.IsControl(c) ? ' ' : c);
        }

        int room = NoticeMaxLength - Prefix.Length;
        return Prefix + (text.Length <= room ? text.ToString() : "..." + text.ToString(text.Length - (room - 3), room - 3));
    }

    /// <summary>
    /// Ob <see cref="LinuxHomeAccount.Session"/> noch als dasselbe Konto angemeldet ist wie beim Start (dieselbe Sitzung, Benutzer-ID,
    /// Name und Home). Sonst ordnet der Kernel nichts zu: Ein anderes Konto darf die Einträge nicht erben; der nächste Start des
    /// Kontos holt sie über <see cref="Prepare"/> nach. Auf der Hauptschleife rufen (dort schreiben Login und Logout).
    /// </summary>
    public static bool StillLoggedIn(LinuxHomeAccount account) =>
        account.Session.UserId is { } id && string.Equals(id, account.UserId, StringComparison.Ordinal) &&
        string.Equals(account.Session.UserName, account.Name, StringComparison.Ordinal) &&
        account.Session.HomeDirectory is { } home && string.Equals(home.TrimEnd('/'), account.Directory, account.Comparison);

    /// <summary>
    /// Vom Kernel gesetzt: Konto für ein Home, nur mit angemeldetem Konto der übergebenen Sitzung (der des Aufrufers: Shell-Sitzung
    /// oder Desktop, nicht blind das Desktopkonto) und eingebundenem /data. Legt die Ordner aus
    /// <paramref name="folders"/> unter dem Home des Kontos über den Dateidienst an (mit Rechteeintrag des Kontos) und prüft jeden wie
    /// eine Prozesswurzel (<c>FileService.AuthorizeProcessRoot</c>). Fehler mit Grund, wenn kein Home eingehängt werden darf.
    /// Null ohne Linux-Lauf oder vor dem Start der Dienste.
    /// </summary>
    public static Func<UserSession, string[], ResultObject<LinuxHomeAccount>>? Prepare { get; set; }

    /// <summary>
    /// Vom Kernel gesetzt (Review #862, Befund 21): ordnet nach einem Lauf die neuen Einträge in den Ordnern aus
    /// <paramref name="folders"/> dem Konto zu, damit der Dateimanager Downloads zeigt. Auf der Hauptschleife rufen (dort schreiben Login
    /// und Logout das Konto); ist die Sitzung des Starts nicht mehr als dasselbe Konto angemeldet (<see cref="StillLoggedIn"/>), geschieht nichts, und der nächste Start desselben Kontos
    /// holt die Zuordnung über <see cref="Prepare"/> nach. Die Rücknahme von Freigaben ersetzter Namen hängt nicht daran (<see cref="Revoke"/>).
    /// </summary>
    public static Action<LinuxHomeAccount, string[]>? Adopt { get; set; }

    /// <summary>
    /// Vom Kernel gesetzt (Review #862, Befund 6, Nachreview): Ein Programm hat in <c>~/Downloads</c> (Ordner mit
    /// <see cref="AdoptsEntries"/>) einen Namen angelegt, entfernt oder umbenannt. Argumente: der Ordner (absolut) und der Name darin (mit '/').
    /// Läuft auf dem Programmthread unter <c>StorageLock</c>, vor jedem Leser des Dateidienstes, und merkt nur vor; die Hauptschleife
    /// verarbeitet (<see cref="PollRevocations"/>).
    /// </summary>
    public static Action<string, string>? Revoke { get; set; }

    /// <summary>
    /// Vom Kernel gesetzt: verarbeitet vorgemerkte Rücknahmen, unabhängig davon, wer angemeldet ist und ob das Programm noch läuft.
    /// Jede Schleifenrunde aufrufen; der Kernel drosselt selbst.
    /// </summary>
    public static Action? PollRevocations { get; set; }
}
