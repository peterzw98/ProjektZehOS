using System;
using ProjektZeh.Audio;
using ProjektZeh.Graphics;
using ProjektZeh.Network;
using ProjektZeh.Packages;
using ProjektZeh.Scheduling;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Storage;
using ProjektZeh.SystemServices;
using ProjektZeh.Update;

namespace ProjektZeh.Apps.Settings;

/// <summary>
/// Alles, was Seiten ausser Anzeige und Personalisierung brauchen (Bedienbarkeit S0). null = im Build nicht vorhanden; eine Seite,
/// deren Dienst fehlt, erscheint nicht. Der Kernel fuellt den oberen Teil aus denselben Instanzen wie die Shell, der Desktop ergaenzt
/// in OpenSettings den unteren (services with { … }).
/// </summary>
internal sealed record SettingsServices
{
    public AccountService? Accounts { get; init; }
    public UserSession? Actor { get; init; }
    public LoginPreferences? Login { get; init; }
    /// <summary>accounts.Authorize(identity, command): dieselbe Befehlstabelle wie die Shell (chperm wirkt auch hier).</summary>
    public Func<string, ResultErr> Authorize { get; init; } = _ => ResultErr.CreateSuccess();
    /// <summary>Kernel: tasks (wie net und pkg), nicht fileTasks.</summary>
    public BackgroundTaskService? Tasks { get; init; }
    /// <summary>Kennwortarbeit aller Seiten (SE9): derselbe Worker, dieselbe Grenze und Fehlerabbildung wie Shell und Anmeldung.</summary>
    public PasswordJobs? Passwords { get; init; }
    /// <summary>Kernel.VersionText, unveraendert anzeigen.</summary>
    public string Version { get; init; } = "";
    /// <summary>Zeilen des Taskmanager-Abschnitts „System“ ohne die Versionszeile, dazu CosmosSystemInfo.MemoryText().</summary>
    public Func<string[]>? SystemLines { get; init; }
    public INetworkService? Network { get; init; }
    public NetworkPreferences? NetworkPreferences { get; init; }
    public Func<DateTime> UtcNow { get; init; } = () => SystemClock.UtcNow;
    /// <summary>null in Recovery, Sicherheits-Recovery und Installer.</summary>
    public IStorageService? Storage { get; init; }
    /// <summary>Kernel.OnStorageChanged, derselbe Rueckruf wie bei StorageShellCommands.</summary>
    public Action? StorageChanged { get; init; }
    public Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? DiskSpace { get; init; }
    /// <summary>Fuer das Programm „Apps“ (S6); null ohne ZEHOS_PACKAGES.</summary>
    public PackageOperations? Packages { get; init; }
    public UpdateController? Updates { get; init; }
    /// <summary>Fuer den Dateidialog der Seite Personalisierung (F10).</summary>
    public Func<FileService>? CreateFiles { get; init; }
    /// <summary>Kernel: fileTasks; nur fuer Dateiauftraege.</summary>
    public BackgroundTaskService? FileTasks { get; init; }

    // Vom Desktop in OpenSettings ergaenzt, nicht vom Kernel:
    /// <summary>Desktop.RunPower mit der Rueckfrage aus G1; false, wenn ein Fenster ablehnt oder der Befehl scheitert.</summary>
    public Func<string, bool>? RunPower { get; init; }
    /// <summary>Desktop.RequestLogout.</summary>
    public Func<bool>? Logout { get; init; }
    /// <summary>Windows.RequestCloseAll.</summary>
    public Func<bool>? RequestCloseAll { get; init; }
    /// <summary>Seite „Ton“ (AUD-6); null ohne Audiodienst, die Seite meldet dann „Kein Audiogeraet gefunden“.</summary>
    public AudioService? Audio { get; init; }
    /// <summary>Seite „Konto“ (#1032); null ohne angemeldeten Benutzer, die Seite erscheint dann nicht.</summary>
    public KontoDienst? Konto { get; init; }
    /// <summary>Seite „Desktop & Taskleiste“ (S10): Namen aller Programme und installierten Paket-Apps; null ohne Desktop, die Seite erscheint dann nicht.</summary>
    public Func<string[]>? TaskbarApps { get; init; }
}
