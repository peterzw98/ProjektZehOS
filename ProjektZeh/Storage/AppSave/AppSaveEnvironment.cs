using System;
using ProjektZeh.Shared;

namespace ProjektZeh.Storage.AppSave;

/// <summary>
/// Umgebung des App-Speichers (Etappe 13.4), unabhaengig von der Laufzeit der App: Wasm liest sie heute, native Laeufe
/// mit /save spaeter (N5-B). Der Kernel setzt die Werte einmal beim Start; danach werden sie nur gelesen.
/// </summary>
internal static class AppSaveEnvironment
{
    /// <summary>Waechter fuer Symlinks und Mountgrenzen des App-Speichers; der Kernel setzt ihn beim Start.</summary>
    public static Func<string, bool, ResultErr>? PathGuard { get; set; }
    /// <summary>Freier Platz des Datentraegers fuer die ENOSPC-Vorpruefung.</summary>
    public static Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? DiskSpace { get; set; }
    /// <summary>Migrations- (4.5) bzw. Energiesperre (7b): solange true, melden schreibende Aufrufe EBUSY.</summary>
    public static Func<bool> WritesBlocked { get; set; } = () => false;
    /// <summary>
    /// Ordner des App-Speichers der Paket-ID fuer das angemeldete Konto, bei Bedarf angelegt; null ohne Anmeldung oder ohne
    /// eingebundenes /data. Der Kernel setzt ihn (Wasm-Apps und native Laeufe, N5-B, teilen so denselben Ordner).
    /// </summary>
    public static Func<string, string?>? RootFor { get; set; }
    /// <summary>Pfadvergleich des Profils (Legacy-FAT ohne, ext2-Root mit Gross-/Kleinschreibung).</summary>
    public static StringComparison Comparison { get; set; } = StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Legt den App-Speicher <paramref name="target"/> unterhalb von <paramref name="adminRoot"/> Ebene fuer Ebene an
    /// (.zehos-apps, Paket, Konto). Der Pfadwaechter erlaubt beim Anlegen nur ein fehlendes Blatt; auf einer frischen
    /// Platte fehlte sonst schon .zehos-apps (Befund cc-lead im ClassiCube-Gasttest). Scheitert eine tiefere Ebene, bleiben
    /// die oberen als leere Ordner stehen; das ist harmlos, der naechste Start nutzt sie weiter. Im Root-Profil (4.3) liegt
    /// der App-Zustand unter /var/lib/zehos/apps und braucht dort die passende Wurzel und den System-Dateidienst.
    /// </summary>
    internal static ResultErr CreateRoot(FileService files, string adminRoot, string target)
    {
        string prefix = adminRoot.TrimEnd('/') + "/";
        if (!target.StartsWith(prefix, StringComparison.Ordinal))
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, "cause='OutsideRoot' message='App-Speicher liegt nicht unter der Verwaltungswurzel.'");
        string path = adminRoot.TrimEnd('/');
        foreach (string part in target[prefix.Length..].Split('/'))
        {
            path += "/" + part;
            var created = files.CreateDirectory(path);
            if (!created.IsOK()) return created;
        }
        return ResultErr.CreateSuccess();
    }
}
