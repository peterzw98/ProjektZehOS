# Bedienbarkeit, Gruppe S: Einstellungen (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md); baut auf [Gruppe G](2026-12-08-bedienbarkeit-g-grundlagen.md) auf.
Stand 8. Dezember 2026. Zeilenangaben beziehen sich auf `origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031);
`origin/feature/konto-seite` (#1032) stand bei `61d9fc02b` und enthielt nur den Kontodienst, noch keine Seite.
Entwurf, nichts gebaut oder im Gast geprüft; ein unabhängiger Agent hat den Plan gegen den Code gelesen, seine Befunde sind eingearbeitet.

## Ziel

Die Einstellungen decken ab, was heute nur die Shell kann: Systemangaben, Benutzer, Netzwerk, Zeit, Laufwerke, Pakete, Updates,
dazu Bedienhilfen, Taskleiste und eine Kürzelliste. Jede Seite ist eine eigene Klasse; neue Seiten ändern `SettingsApp.cs` nicht mehr.

Nicht im Umfang: Suche in den Einstellungen, Seite „Maus“, Zeitzonenwahl, Tastaturlayout, Skalierung, Befehlsrechte (`chperm` bleibt Shell),
Formatieren oder Wechseln der Datenplatte (`disk init`, `disk use` bleiben Shell), Sperren, Standard-Apps.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Aufbau | eine Klasse, eine Seitenleiste (`UiList pages`, 320 px, rollt bei Überlänge), ein `UiPanel` für alle Seiten; `UpdateState` schaltet je Seite `Enabled` | `Apps/Settings/SettingsApp.cs:15,34-35,185-237` |
| Seiten | Anzeige, Personalisierung, Anmeldebildschirm (nur Administratoren); Startseite ist die erste | `SettingsApp.cs:64-65` |
| Öffnen | `Desktop.OpenSettings()` baut `new SettingsApp(painter, Preferences, display, () => now, LoginPreferences, session?.Identity)`; Aufrufer: Programmliste als Methodengruppe (`Func<bool>`) und der Fall „Auflösung wartet auf Bestätigung“ | `Graphics/Desktop.cs:133`, `:232-233`, `:740` |
| Tests der Seiten | navigieren per Pfeiltaste (ein `Down` ab „Anzeige“, Tab und zweimal `Down` zum Anmeldebildschirm), nutzen `SettingsApp.DisplayPage/PersonalizationPage/LoginPage`, `.Page`, den Konstruktor und interne Felder (`loginDark`, `loginWallpapers`, `widgetToggles`, `widgetUp`, `LoginErrorShown`, `LoginStatusText`, `StatusTop`, `LoginControlBounds()`) | `ProjektZeh.Tests/DesktopE2ETests.cs:139-142`, `DesktopSettingsTests.cs:164-289`, `SettingsAppTests.cs:34,96`, `DesktopRedesignTests.cs:156`, `DesktopReviewTests.cs:108` |
| Dienste am Desktop | Der Desktop bekommt Shell- und Dateifabrik, Anzeige, Taskmanager-Abschnitte, Sitzung, Netzwerkstatus, Dateiaufträge; keine weiteren Dienste. Der Kernel kennt den Desktop nicht (er entsteht in `DisplayService`) | `Desktop.cs:99-103`, `Graphics/DisplayService.cs:29-43`, `Runtime/InteractiveSession.cs:16-20,183`, `Kernel.cs:188-198` |
| Hintergrundplätze | `tasks` für Netzwerk, Pakete, Nachrichten; `fileTasks` ist für Dateiaufträge reserviert und in Installer und Recovery null | `Kernel.cs:96-103` |
| Befehlsrechte | Die Shell prüft je Befehl `accounts.Authorize(identity, command)`; das lehnt nur ab, was in der Befehlstabelle als Administratorbefehl steht (anfangs `user`, `security`, `disk`, `update`, `chperm`, `reboot`, `shutdown`; `net` und `pkg` sind frei) | `Kernel.cs:508`, `Security/AccountService.cs:23,251-256` |
| Administratorprüfung | steht für `net`, `pkg`, `disk`, `update` im **Shellbefehl**; `INetworkService`, `IStorageService`, `PackageService2`, `UpdateController` prüfen keine Rechte. `AccountService` prüft selbst (`IsAdmin`) | `Shell/NetworkShellCommands.cs:31`, `Shell/PackageShellCommands.cs:113`, `Shell/StorageShellCommands.cs:43`, `Shell/UpdateShellCommands.cs:14` |
| Kennwortberechnung | läuft für Shell und Anmeldebildschirm über einen gemeinsamen Worker in `ShellService`, höchstens zwei gleichzeitig (`runningPasswordWorkers`); Ausnahmen werden ohne Text gemeldet, fehlender Hardwarezufall gesondert; Energieaktionen sind währenddessen gesperrt (`HasRunningPasswordOperations`) | `Shell/ShellService.cs:33,48,163-188`, `Runtime/LoginFlow.cs:56-58`, `Kernel.cs:669,782` |
| Konten | `CreateUserWork` liefert `Func<Func<ResultErr>>` (rechnen, dann übernehmen), `DeleteUser` (nicht das eigene Konto, meldet alle Sitzungen des Kontos ab), `ListUsers` liefert Text `"name id admin"`; Rolle ändern fehlt | `AccountService.cs` (`CreateUserWork`, `DeleteUser`, `ListUsers`); `Shell/AccountShellCommands.cs:60-74` |
| Netzwerk | `INetworkService.Status` (typisiert) und `Execute(operation, arguments, token)` mit Text; Operationen `info`, `static` (IP, Maske, Gateway, DNS), `dhcp`, `time` (Server, Port). Adresse und Zustand liest nur, wer die Netzwerksperre hält; alle anderen lesen einen veröffentlichten Schnappschuss. Zwei Test-Fakes implementieren das Interface | `Network/INetworkService.cs`, `Network/CosmosNetworkService.cs:26-57,85-125`, `ProjektZeh.Tests/NetworkAutoConfigurationTests.cs:136`, `NetworkCommandTests.cs:63` |
| Netzwerk beim Boot | immer DHCP, Zeitserver fest `pool.ntp.org`; nichts wird gespeichert. Die Automatik entsteht im Kernel-Konstruktor vor den Konten; gestartet wird sie erst nach dem Einbinden von `/data` und `accounts.Load()` | `Network/NetworkAutoConfiguration.cs:10-13`, `Kernel.cs:105,119-120,601,635,745` |
| Laufwerke | `IStorageService.GetDevices/Mount/Unmount`. `Unmount` ruft zuerst `BeforeUnmount`, dann `AppStorageGate.TryBlock()`; ein laufendes Linux-Programm oder `cp` lässt es scheitern (Prüfung im Dienst). Nur die Bestätigung `--yes` für fremde Platten steht im Befehl | `Storage/IStorageService.cs`, `Storage/CosmosStorageService.cs:369-375`, `Runtime/CosmosLinuxRun.cs:75-84`, `Shell/StorageShellCommands.cs:63-66` |
| Nach Laufwerkswechsel | Der Rückruf `storageChanged` lädt die Konten neu; `AccountService.Load()` ruft `Lock()` und meldet damit **alle Sitzungen ab**; der Desktop schließt daraufhin alle Fenster. In der Sicherheits-Recovery gilt `disk` ohne Administratorprüfung | `Kernel.cs:474`, `AccountService.cs:144,476-486`, `Desktop.cs:764-770` |
| Pakete | Zwei Bestände: v2 (`PackageService2`: `CurrentIndex`, `ReadCatalog`, `Update`, `Install`, `Upgrade`, `Remove`) und alte Wasm-Pakete v1 (`PackageStore`); `pkg remove` entfernt aus beiden. Gleichzeitige Aufträge lehnt der Dienst ab („Paketdienst v2 bearbeitet gerade einen Auftrag.“); ein laufendes v2-Paket verhindert das Entfernen nicht (Dateien bleiben bis zur Freigabe), ein laufendes Wasm-Paket schon. Nur im Befehl stehen: Kennungsprüfung, „nicht im Katalog“, „Kernel ohne LinuxRun installiert nichts“ | `Packages/PackageService2.cs:23-28,70-486,547-551,632-645`, `Packages/PackageStore.cs:29,420,518-526`, `Shell/PackageShellCommands.cs:114-115,184-240` |
| Updates | `UpdateController.CurrentVersion`, `GetSource`, `SetSource`, `Check`, `Install`; veränderlicher Zustand ohne Sperre, kein Abbruch; die Shell ruft synchron. Die Updatequelle nimmt die Netzwerksperre mit `TryEnter` („Netzwerkdienst ist belegt“) | `Update/UpdateController.cs:15-65`, `Shell/UpdateShellCommands.cs`, `Update/CosmosHttpUpdateSource.cs:24-31` |
| Builds | Installer: weder `accounts` noch `packages2` noch `updates`. Recovery und Sicherheits-Recovery: `ZEHOS_PACKAGES` aus (`packages2` existiert trotzdem), `fileTasks` null | `Kernel.cs:99-103,140-169`, `ProjektZeh/ProjektZeh.csproj:43-44,78-79` |
| Systemangaben | `VersionText` beginnt schon mit „ZehOS …“; der Taskmanager-Abschnitt „System“ nennt Version, CPU-Topologie, Speicherverwaltung, Grafik, aber keine Speicherzahlen; die liefert `CosmosSystemInfo.MemoryText()` | `Kernel.cs:438-439`, `SystemServices/CosmosSystemInfo.cs:20-47` |
| Farbschema | `UiPainter.SetTheme(dark, accent)` rufen `DesktopPreferences.Load/Apply` (Benutzer) und der Desktop für den Anmeldebildschirm. Feste Farben außerhalb der Palette: Fenster- und Menüschatten, Desktopsymbole, Zeigerumriss, Anmeldetext, Installer, Terminalprofile, Paket-Apps | `Graphics/DesktopSettings.cs:87,95`, `Desktop.cs:797,841,938,967`, `Graphics/Window.cs:81-82`, `UI/UiTileGrid.cs:159-187`, `Apps/Terminal/TerminalWorkspaceApp.cs:19-30` |
| Taskleiste | `pinned` ist ein festes Feld; `FixedSlots`, `PinnedBounds`, `TaskBounds` rechnen schon mit `pinned.Length`; `TaskSlot` hat eine Untergrenze, ein Test sichert acht Fenster bei 640 px mit drei Startern | `Desktop.cs:51,137,668-689`, `ProjektZeh.Tests/DesktopTests.cs` (`Taskbar_EightTerminalsAt640_StayLeftOfWorkspaces`) |
| Einstellungsdatei | `DesktopSettings.Parse` übergeht unbekannte Schlüssel; `Serialize` schreibt `version=2` | `Graphics/DesktopSettings.cs:24-60` |
| Geschützte Dateien | Namen mit dem Präfix `.zehos-` sind für Benutzerpfade gesperrt; `.zehos-login.conf` liegt über `accounts.MetadataFiles` neben der Kontendatei und ist in der Layout-Migration eingetragen | `Security/PathComponent.cs:12-17`, `Graphics/LoginSettings.cs:66-98`, `Storage/Migration/MigrationPlan.cs:162`, `ProjektZeh.Tests/LoginSettingsTests.cs:189`, `LayoutMigrationTests.cs:73,471` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| SE1 | Jede Seitenaktion prüft `Authorize("<befehl>")` **und** `Accounts.IsAdmin(Actor)`, mit den Befehlsnamen `user`, `net`, `disk`, `pkg`, `update` | Claude | Dieselben zwei Bedingungen wie in der Shell; `chperm` wirkt auch in den Einstellungen. |
| SE2 | Prüfungen, die heute nur im Shellbefehl stehen (Paketkennung, Katalog, LinuxRun; Belegt-Schutz der Updates), ziehen in einen gemeinsamen Baustein, den Shell und Seite nutzen | Claude | Die Seite kann nichts, was die Shell ablehnt. |
| SE3 | Fehlt ein Dienst im Build, erscheint die Seite nicht. Im Installer gibt es keine der neuen Seiten; in Recovery und Sicherheits-Recovery weder die Seite „Speicher“ noch das Programm „Apps“ | Claude | Laufwerksarbeit der Recovery bleibt in der Shell. |
| SE4 | Seiten nur für Administratoren erscheinen nur für Administratoren (wie „Anmeldebildschirm“); es gibt keine Rechteerhöhung im Fenster | Claude | Normale Benutzer sehen System, Konto, Anzeige, Personalisierung, Bedienhilfen, Desktop & Taskleiste, Tastenkürzel, Ton. |
| SE5 | Die Netzwerkseite speichert ihre Wahl; `net static`/`net dhcp` der Shell gelten weiter nur bis zum Neustart | Claude | Handbuch nennt den Unterschied. |
| SE6 | Die Paketverwaltung ist ein eigenes Programm „Apps“ im Startmenü (installierte Pakete, Katalog, Installieren, Aktualisieren, Entfernen), keine Einstellungsseite | Peter (8. Dezember) | Ein neues Fenster im Kernel und ein Eintrag im Startmenü; die Einstellungen haben keine Seite „Apps“. |
| SE7 | S0 beginnt, nachdem die Seite „Konto“ (#1032) gemergt ist, und zieht sie mit um. Kommt #1032 ohne Seite, baut S0 keine; sie bleibt Aufgabe von #1032 und entsteht dann als `SettingsPage`. Die Seite „Ton“ (AUD-6) kommt nach S0 als `SettingsPage`; ist sie vorher da, zieht S0 sie mit um | Claude | Keine zwei Umbauten derselben Datei gleichzeitig. |
| SE8 | Ohne Angabe öffnen die Einstellungen die Seite „Anzeige“ | Claude | Wie bisher; auch der Fall „Auflösung wartet auf Bestätigung“ bleibt richtig. |
| SE9 | Kennwortarbeit aller Seiten läuft über denselben Worker und Zähler wie Shell und Anmeldung (`PasswordJobs`), nicht über `UiJob` | Claude, nach der Gegenprüfung | Die Grenze von zwei Berechnungen und die Sperre der Energieaktion gelten weiter. |
| SE10 | Die gesamte Verdrahtung im Kernel geschieht in S0 und SK; die Seitenpakete ändern `Kernel.cs` nicht | Claude | Seitenpakete laufen nebeneinander. |
| SE11 | Aus- und Einhängen aus der Seite fragt vorher die Fenster (`RequestCloseAll`) und sagt ausdrücklich, dass alle Benutzer abgemeldet werden | Claude, nach der Gegenprüfung | Kein stiller Verlust von Entwürfen. |

## Bild

```
┌ Einstellungen ───────────────────────────────────────────────┐
│ System            │ Netzwerk                                 │
│ Konto             │ Adapter   e1000  52:54:00:12:34:56       │
│ Anzeige           │ Zustand   Verbunden, IPv4 10.0.2.15      │
│ Personalisierung  │ [x] Automatisch (DHCP)                   │
│ Bedienhilfen      │ Adresse   [10.0.2.15      ]              │
│ Desktop & Leiste  │ Maske     [255.255.255.0  ]              │
│ Ton               │ Gateway   [10.0.2.2       ]              │
│ Netzwerk       (A)│ DNS       [10.0.2.3       ]              │
│ Datum & Zeit   (A)│                         [ Übernehmen ]   │
│ Speicher       (A)│                                          │
│ Updates        (A)│                                          │
│ Benutzer       (A)│                                          │
│ Anmeldebildsch.(A)│                                          │
│ Tastenkürzel      │ Gespeichert.                             │
└──────────────────────────────────────────────────────────────┘
(A) nur für Administratoren sichtbar
```

## Vertrag

Paket S0 legt alles hier Genannte an (Seiten als leere Hüllen mit `Visible => false`); SK den Kennwortbaustein. Danach arbeiten S1 bis S11 nebeneinander.

```csharp
// Apps/Settings/SettingsPage.cs
internal abstract class SettingsPage
{
    public abstract string Id { get; }            // "system", "konto", "anzeige", "personalisierung", "bedienhilfen", "desktop", "ton",
                                                  // "netzwerk", "zeit", "speicher", "updates", "benutzer", "anmeldung", "kuerzel"
    public abstract string Title { get; }         // Text in der Seitenleiste und als Überschrift
    public virtual bool Visible => true;          // false: nicht in der Seitenleiste
    /// <summary>Alle Steuerelemente der Seite in Tab-Reihenfolge; SettingsApp fügt sie einmal seinem UiPanel hinzu
    /// (Seiten mit UiScrollView nennen die Ansicht in ScrollView; dann nutzt SettingsApp panel.Add(item, view)).</summary>
    public abstract IReadOnlyList<UiControl> Controls { get; }
    public virtual UiScrollView? ScrollView => null;
    /// <summary>Setzt Bounds in Fensterkoordinaten; area ist der Bereich rechts der Seitenleiste unter der Überschrift bis über die Statuszeile.</summary>
    public abstract void Layout(UiRect area, UiPainter painter);
    /// <summary>Vor jedem Zeichnen und nach jeder Eingabe: Enabled/Selected der Steuerelemente; active = diese Seite ist gewählt.
    /// Eine nicht aktive Seite setzt alle ihre Steuerelemente auf Enabled = false.</summary>
    public abstract void Refresh(bool active);
    public abstract void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active);
    public virtual void Update(long milliseconds) { }      // z. B. UiJob.Poll
    public virtual bool Handle(InputEvent value) => false; // vor dem Panel; true = verbraucht (offene Rückfrage)
    public virtual bool CapturesEscape => false;           // true, solange eine UiConfirm der Seite offen ist
    public virtual string Status => "";
    public virtual bool StatusIsError => false;
    public virtual void Close() { }                        // UiJob.Close
}

// Apps/Settings/SettingsServices.cs: alles, was Seiten außer Anzeige und Personalisierung brauchen. null = im Build nicht vorhanden.
internal sealed record SettingsServices
{
    public AccountService? Accounts { get; init; }
    public UserSession? Actor { get; init; }
    public LoginPreferences? Login { get; init; }
    public Func<string, ResultErr> Authorize { get; init; } = _ => ResultErr.CreateSuccess();   // accounts.Authorize(identity, command)
    public BackgroundTaskService? Tasks { get; init; }            // Kernel: tasks (wie net und pkg), nicht fileTasks
    public PasswordJobs? Passwords { get; init; }                 // SK
    public string Version { get; init; } = "";                    // Kernel.VersionText, unverändert anzeigen
    public Func<string[]>? SystemLines { get; init; }             // Zeilen des Abschnitts „System“ plus CosmosSystemInfo.MemoryText()
    public INetworkService? Network { get; init; }
    public NetworkPreferences? NetworkPreferences { get; init; }
    public Func<DateTime> UtcNow { get; init; } = () => SystemClock.UtcNow;
    public IStorageService? Storage { get; init; }                // null in Recovery, Sicherheits-Recovery, Installer
    public Action? StorageChanged { get; init; }                  // Kernel.OnStorageChanged, derselbe Rückruf wie bei StorageShellCommands
    public Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? DiskSpace { get; init; }
    public PackageOperations? Packages { get; init; }             // für das Programm „Apps“ (S6); null ohne ZEHOS_PACKAGES
    public UpdateController? Updates { get; init; }
    public Func<FileService>? CreateFiles { get; init; }          // für den Dateidialog der Seite Personalisierung (F10)
    public BackgroundTaskService? FileTasks { get; init; }        // Kernel: fileTasks; nur für Dateiaufträge
    // Vom Desktop in OpenSettings ergänzt (services with { … }), nicht vom Kernel:
    public Func<string, bool>? RunPower { get; init; }            // Desktop.RunPower mit der Rückfrage aus G1
    public Func<bool>? Logout { get; init; }                      // Desktop.RequestLogout
    public Func<bool>? RequestCloseAll { get; init; }             // Windows.RequestCloseAll
}

// Apps/Settings/SettingsApp.cs
public SettingsApp(UiPainter painter, DesktopPreferences preferences, DisplaySettings? display, Func<long> clock,
    SettingsServices? services = null, string? page = null);      // ersetzt die Parameter loginPreferences und actor; ohne page: "anzeige"
public string PageId { get; }                                     // Id der gewählten Seite
public void Select(string id);                                    // unbekannte oder unsichtbare Id: keine Änderung
internal T PageOf<T>() where T : SettingsPage;                    // für Tests: app.PageOf<LoginPage>().loginDark
public bool CapturesEscape { get; }                               // der aktiven Seite
// DisplayPage, PersonalizationPage, LoginPage und Page entfallen; StatusTop bleibt an SettingsApp.

// Graphics/Desktop.cs
public bool OpenSettings(string? page = null);                    // vorhandenes Fenster: nach vorn und Select(page); Zeile 133 wird () => OpenSettings()
// Neuer letzter optionaler Parameter SettingsServices? settings = null bei Desktop, DisplayService und InteractiveSession
// (im Kernel benannt übergeben: settings: …, weil davor per #if optionale Parameter entfallen).

// Kernel.cs (S0): aus Lambdas herausgelöst, von Shell und SettingsServices gemeinsam genutzt
private void OnStorageChanged();                                  // bisher inline in CreateShell (Zeile 474); zusätzlich networkPreferences.Load()
private ResultObject<IPackageSource> OpenPackageSource();         // PackageStore.ReadSource() und die HTTPS-Quelle

// Graphics/DesktopSettings.cs: neue Felder, alle in S0; Serialize schreibt sie nur, wenn sie vom Standard abweichen
public bool HighContrast { get; init; }                           // Schlüssel highContrast
public const int MaximumPins = 6;
public string[]? Pins { get; init; }                              // Schlüssel pins, Trennzeichen |; null = Standard (Dateien, Terminal, Einstellungen)
public bool IntroShown { get; init; }                             // Schlüssel introShown (für D9)

// Security/PasswordJobs.cs (SK): Worker, Zähler und Fehlerabbildung aus ShellService
internal sealed class PasswordJobs
{
    public const int MaximumRunning = 2;
    public bool HasRunning { get; }                               // bisher ShellService.HasRunningPasswordOperations
    /// <summary>Rechnet work auf dem gemeinsamen Worker. Abgelehnt bei mehr als MaximumRunning („Kennwortdienst ausgelastet …“).
    /// Ausnahmen werden zu den bisherigen Meldungen ohne Kennwortdetails; fehlender Hardwarezufall zur bisherigen eigenen Meldung.</summary>
    public ResultObject<PasswordJob> Post(Func<Func<ResultErr>> work);
}
internal sealed class PasswordJob
{
    /// <summary>Auf der Hauptschleife: true, sobald gerechnet ist; result ist dann das Ergebnis der Übernahme (läuft in Poll).</summary>
    public bool Poll(out ResultErr result);
}

// Security/AccountService.cs (S2)
internal readonly record struct AccountInfo(string Name, bool Administrator, bool IsSelf);
public AccountInfo[] Accounts(UserSession actor);                 // leer ohne IsAdmin(actor); sortiert wie LoginNames
/// <summary>Ändert die Rolle eines fremden Kontos. Abgelehnt: kein Administrator, unbekannter Name, eigenes Konto.
/// Alle Sitzungen des Kontos (auch Terminalansichten) werden abgemeldet. Gespeichert mit SaveOrUndo wie DeleteUser.</summary>
public ResultErr SetRole(UserSession actor, string name, bool administrator);

// Network/NetworkPreferences.cs (Hülle in S0, Inhalt in S3; plattformunabhängig)
internal sealed record NetworkSettings
{
    public bool Dhcp { get; init; } = true;
    public string Address { get; init; } = "", Mask { get; init; } = "", Gateway { get; init; } = "", Dns { get; init; } = "";
    public string TimeServer { get; init; } = NetworkAutoConfiguration.TimeServer;   // höchstens 253 Zeichen, nur Buchstaben, Ziffern, '.', '-'
    public string Serialize();                                    // Zeilen schlüssel=wert, version=1
    public static NetworkSettings Parse(string text);             // defekte Werte fallen einzeln auf den Standard; statisch nur, wenn Ipv4Configuration.Validate die vier Adressen annimmt
}
internal sealed class NetworkPreferences(AccountService accounts)
{
    public const string FileName = ".zehos-network.conf";         // über accounts.MetadataFiles; durch das Präfix .zehos- für Benutzer gesperrt
    public NetworkSettings Settings { get; }
    public ResultErr Load();                                      // fehlende Datei = Standard
    public ResultErr Apply(UserSession actor, NetworkSettings settings);   // Denied() ohne IsAdmin(actor)
}
// Network/INetworkService.cs (S3)
NetworkDetails? Details => null;                                  // Standardimplementierung, damit die Test-Fakes nicht brechen
internal sealed record NetworkDetails(string Adapter, string Mac, string? Address, string? Mask, string? Gateway, string[] Dns);
// CosmosNetworkService veröffentlicht Details als unveränderlichen Schnappschuss zusammen mit der Adresse (PublishStatusLocked); Lesen ohne Sperre.
// Network/NetworkAutoConfiguration.cs (S3): neuer optionaler Parameter Func<NetworkSettings>? settings (verzögert gelesen,
// weil die Automatik vor den Konten entsteht); bei Link ohne Adresse: statisch gespeichert → Execute("static", …), sonst DHCP wie bisher;
// Zeitabgleich mit settings().TimeServer.

// Packages/PackageOperations.cs (S6, erweitert in S7): typisierter Kern der pkg-Befehle für Shell und das Programm „Apps“
internal sealed record InstalledItem(string Id, string Version, bool Native);     // Native = v2; false = altes Wasm-Paket (startet nicht mehr)
internal sealed class PackageOperations(PackageStore store, PackageService2 native, Func<ResultObject<IPackageSource>> openSource, bool linuxRun)
{
    public ResultObject<InstalledItem[]> Installed();                              // beide Bestände
    public ResultObject<string> Remove(string id, CancellationToken token);        // wie pkg remove <id>; liefert den Meldungstext der Shell
    // S7:
    public ResultObject<CatalogEntry2[]> Available(CancellationToken token);       // Katalog laden, ohne Installierte
    public ResultObject<string> Install(string[] ids, CancellationToken token, Action<PackageProgress>? progress);
    public ResultObject<string> UpgradeAll(CancellationToken token, Action<PackageProgress>? progress);
}

// Update/UpdateController.cs (S8)
public bool IsBusy { get; }                                       // Check und Install lehnen ab, solange ein anderer Aufruf läuft („Update laeuft bereits.“)

// Apps/Packages/PackageManagerApp.cs (S6, S7)
/// <summary>Fenster „Apps“. Ohne Administratorrechte zeigt es die installierten Pakete nur an; alle ändernden Knöpfe fehlen dann.</summary>
internal sealed class PackageManagerApp(UiPainter painter, PackageOperations packages, SettingsServices services) : IApplication;
// Graphics/Desktop.cs (S6)
public bool OpenPackages();                                       // wie OpenSettings: vorhandenes Fenster nach vorn; nur mit services.Packages
// Eintrag „Apps“ (AppIcon.Packages, neu in Graphics/AppIcons.cs) in applications, nur wenn services.Packages vorhanden ist

// UI/UiControl.cs, UiPainter (S9)
public static void SetTheme(bool dark, int accent, bool highContrast = false);
```

## Arbeitspakete

Ein gemeinsamer Story-Branch `feature/bedienbarkeit` von `master` für alle vier Gruppen (siehe Übersicht), S0 nach G3, G4, G6 und nach dem Merge von #1032; jedes Paket auf
`feature/bedienbarkeit-s<nr>` und per Merge zurück. Stellen im Code nach Namen suchen: Die Zeilenangaben gelten für `b83ed2b6e` und verschieben sich mit jedem Merge. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| S0 | Gerüst, Vertrag, gesamte Verdrahtung, Umzug der vorhandenen Seiten | `Apps/Settings/SettingsApp.cs`, neu `Apps/Settings/SettingsPage.cs`, `SettingsServices.cs`, `Apps/Settings/Pages/{Display,Personalization,Login}Page.cs` (und `AccountPage.cs`, falls #1032 sie mitbringt), Hüllen aller übrigen Seiten, Hüllen `Network/NetworkPreferences.cs` und `Packages/PackageOperations.cs`; `Graphics/Desktop.cs` (`OpenSettings`, Konstruktor, Zeilen 133 und 740), `Graphics/DisplayService.cs`, `Runtime/InteractiveSession.cs`, `Kernel.cs`, `Graphics/DesktopSettings.cs`; `ProjektZeh.Tests/DesktopSettingsTests.cs`, `SettingsAppTests.cs`, `DesktopE2ETests.cs`, `DesktopRedesignTests.cs`, `DesktopReviewTests.cs`, `DesktopScenario.cs`, Golden `einstellungen-anmeldebildschirm` | G3, G4, G6, #1032 | – |
| SK | Kennwortbaustein `PasswordJobs` | neu `Security/PasswordJobs.cs`, `Shell/ShellService.cs`, `Kernel.cs` (Zeilen 669, 782 und `SettingsServices.Passwords`), vorhandene Kennwort- und Shelltests, neu `ProjektZeh.Tests/PasswordJobsTests.cs` | S0 (gleiche Datei `Kernel.cs`) | S1, S3–S11 |
| S1 | Seite System | `Pages/SystemPage.cs`, neu `ProjektZeh.Tests/SystemPageTests.cs` | S0 | alle S |
| S2 | Seite Benutzer | `Pages/UsersPage.cs`, `Security/AccountService.cs`, neu `ProjektZeh.Tests/UsersPageTests.cs`, `ProjektZeh.Tests/UserManagementTests.cs` | S0, SK, G5 | alle S |
| S3 | Netzwerk: Speicherung, Details, Seite | `Network/NetworkPreferences.cs`, `Network/INetworkService.cs`, `Network/CosmosNetworkService.cs`, `Network/NetworkAutoConfiguration.cs`, `Storage/Migration/MigrationPlan.cs`, `Pages/NetworkPage.cs`, neu `ProjektZeh.Tests/NetworkPreferencesTests.cs`, `NetworkPageTests.cs`, `ProjektZeh.Tests/LayoutMigrationTests.cs`, `NetworkAutoConfigurationTests.cs` | S0 | alle S außer S4 |
| S4 | Seite Datum & Zeit | `Pages/TimePage.cs`, neu `ProjektZeh.Tests/TimePageTests.cs` | S3 | alle S |
| S5 | Seite Speicher | `Pages/StoragePage.cs`, neu `ProjektZeh.Tests/StoragePageTests.cs` | S0, G5 | alle S |
| S6 | Programm „Apps“: installierte Pakete, entfernen | `Packages/PackageOperations.cs`, `Shell/PackageShellCommands.cs` (Entfernen und Liste über den Kern), neu `Apps/Packages/PackageManagerApp.cs`, `Graphics/Desktop.cs` (`OpenPackages`, Eintrag in `applications`), `Graphics/AppIcons.cs`, Golden `menue-*`, neu `ProjektZeh.Tests/PackageOperationsTests.cs`, `PackageManagerAppTests.cs` | S0, G3, G5; an `Desktop.cs` nach D0 | alle S außer S7 |
| S7 | Programm „Apps“: Katalog, installieren, aktualisieren | `Packages/PackageOperations.cs`, `Shell/PackageShellCommands.cs`, `Apps/Packages/PackageManagerApp.cs`, Tests wie S6 | S6 | alle S |
| S8 | Seite Updates | `Pages/UpdatesPage.cs`, `Update/UpdateController.cs`, neu `ProjektZeh.Tests/UpdatesPageTests.cs`, vorhandene Updatetests | S0, G5 | alle S |
| S9 | Seite Bedienhilfen: hoher Kontrast | `Pages/AccessibilityPage.cs`, `UI/UiControl.cs` (`SetTheme`), `Graphics/DesktopSettings.cs` (Aufrufer in `DesktopPreferences`), neu `ProjektZeh.Tests/AccessibilityPageTests.cs`, neues Golden `einstellungen-kontrast` | S0 | alle S |
| S10 | Seite Desktop & Taskleiste: angeheftete Apps | `Pages/TaskbarPage.cs`, `Graphics/Desktop.cs` (`pinned`), neu `ProjektZeh.Tests/TaskbarPageTests.cs`, `ProjektZeh.Tests/DesktopTests.cs` | S0, D0 (gleiche Datei; Reihenfolge an `Desktop.cs`: G1, G2, S0, D0, S10) | alle S |
| S11 | Seite Tastenkürzel | `Pages/ShortcutsPage.cs`, neu `Apps/Settings/ShortcutList.cs`, neu `ProjektZeh.Tests/ShortcutsPageTests.cs` | S0 | alle S |
| SE | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md` | Doku je Seite, Gast nach allen | – |
| SR | unabhängiges Review, dann PR | – | SE | – |

Nach S0 laufen SK, S1, S3, S5, S8, S9, S11 gleichzeitig (sieben Pakete); S2 folgt auf SK, S4 auf S3. S6 beginnt mit dem Kern (`PackageOperations`) ebenfalls nach S0 und hängt sein Fenster nach D0 in den Desktop ein; S7 folgt auf S6.
Golden-Bilder der Einstellungen ändern sich mit jeder Seite, die im jeweiligen Testszenario sichtbar ist (S1, S9, S10, S11 überall;
S2 im Bild des Administrators): Wer zuletzt mergt, erzeugt sie neu und sieht sie an. Seiten ohne Dienst bleiben im Test unsichtbar.

### S0 – Gerüst und Verdrahtung (zuerst, allein)

- `SettingsApp` behält Seitenleiste (`RowPadding` 8 statt 12, damit fünfzehn Einträge öfter passen; die Liste rollt sonst), ein `UiPanel`, Überschrift und Statuszeile. Es hält `SettingsPage[] pages` (feste Reihenfolge wie im Bild), zeigt nur `Visible`-Seiten und ruft je Seite `Layout`, `Refresh(active)`, `Draw`, `Update`, `Handle`, `Close`.
- Vorhandene Seiten unverändert umziehen: `DisplayPage` (Zeilen 172-183, 256-290, Layout 351-361), `PersonalizationPage` (291-312, 363-375), `LoginPage` (146-170, 314-329, 380-411, `Visible` = `Login?.CanEdit(Actor)`). Die internen Felder, auf die Tests zugreifen, wandern mit; Tests erreichen sie über `PageOf<T>()`.
- Tests navigieren über `Select(id)` statt Pfeiltasten und Seitennummern (`DesktopE2ETests.cs:139-142`, `DesktopSettingsTests.cs:186-187,280-281`, `SettingsAppTests.cs:96`, `DesktopRedesignTests.cs:156`); Konstruktoraufrufe anpassen (`DesktopReviewTests.cs:108`, `SettingsAppTests.cs:34`, `DesktopSettingsTests.cs:164,242,279`).
- Verdrahtung (SE10):
  - `Kernel` baut `SettingsServices` aus denselben Instanzen wie `CreateShell`: `accounts`, `desktopIdentity`, `Authorize`, `Tasks = tasks`, `networkService`, `storage` (nicht in Recovery und Sicherheits-Recovery), `DiskSpace = CosmosSystemInfo.DiskSpace`, `updates`, `CreateFiles` (dieselbe Fabrik wie für den Desktop), `FileTasks = fileTasks`, `Packages` (nur mit `ZEHOS_PACKAGES`: `new PackageOperations(packages, packages2, OpenPackageSource, linuxRun)`, in S0 als Hülle, deren Methoden „nicht implementiert“ liefern), `Version = VersionText`, `SystemLines` (Zeilen des Abschnitts „System“ ohne die Versionszeile, dazu `CosmosSystemInfo.MemoryText()`), `NetworkPreferences`.
  - `OnStorageChanged()` und `OpenPackageSource()` entstehen als Methoden; `CreateShell` nutzt sie statt der Lambdas.
  - `NetworkPreferences` (Hülle) wird nach `accounts` angelegt; `Load()` läuft im Boot nach `accounts.Load()` (Zeile 635) und in `OnStorageChanged()`; die Netzwerkautomatik bekommt `() => networkPreferences?.Settings ?? new()` (wirkt erst mit S3).
  - Unter `#if ZEHOS_INSTALLER` gibt es kein `SettingsServices` (null).
  - `InteractiveSession`, `DisplayService`, `Desktop` reichen den Wert als neuen letzten Parameter durch. `Desktop.OpenSettings` ergänzt `RunPower`, `Logout`, `RequestCloseAll` und `Login`.
- `DesktopSettings`: drei neue Felder mit Parse und Serialize. `pins` wie `shortcuts` (Namen ohne `|`).
- Hüllen für alle übrigen Seiten mit `Visible => false`.
- Neue Tests: `Settings_PageOrder_MatchesContract`; `Settings_HiddenPages_NotInSidebar`; `Settings_DefaultPage_IsAnzeige`; `Settings_Select_UnknownId_KeepsPage`; `Settings_TabOrder_SidebarThenActivePageOnly`; `Settings_Sidebar_LastEntryReachableAt1024x655`; `OpenSettings_WithPage_SelectsIt`; `OpenSettings_AlreadyOpen_SwitchesPage`; `OpenSettings_PendingDisplay_OpensAnzeige`; `DesktopSettings_NewKeys_RoundTrip`; `DesktopSettings_DefaultValues_SerializeUnchanged` (Text gleich dem bisherigen); `DesktopSettings_Pins_MoreThanSix_Truncated`.
- Abnahme: Golden `einstellungen-hell` und `einstellungen-dunkel` bitgleich; `einstellungen-anmeldebildschirm` nur dann neu erzeugt und angesehen, wenn #1032 eine Seite „Konto“ mitbringt (sie steht dann in der Seitenleiste). Hosttests grün; nativer Build, Recovery-Build und Installer-Build; im Gast Einstellungen öffnen und alle vorhandenen Seiten bedienen.

### SK – Kennwortbaustein

- `PasswordJobs` übernimmt aus `ShellService` den gemeinsamen Worker (`:33,48`), den Zähler (`:163-166`) und die Fehlerabbildung (`:181-188`) unverändert; `ShellService` ruft ihn. `Kernel.cs:669,782` fragen `passwordJobs.HasRunning`.
- Verhalten der Shell und der Anmeldung bleibt gleich; alle vorhandenen Tests zu Kennwort, Anmeldung und Energieaktion bleiben unverändert grün.
- Die Seite „Konto“ aus #1032 stellt, falls sie anders rechnet, in diesem Paket auf `PasswordJobs` um.
- Tests `PasswordJobsTests`: `Post_RunsWork_PollDeliversCompletionResult`; `Post_ThirdWhileTwoRunning_Rejected`; `Work_Throws_GenericMessageWithoutDetails`; `Work_HardwareRandomUnavailable_SpecificMessage`; `HasRunning_TrueUntilPolled`; `Shell_And_Page_ShareTheLimit`.
- Abnahme zusätzlich: `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/test-power-commands.ps1`.

### S1 – System

- Zeigt `Version` (enthält schon „ZehOS“), Laufzeit (`clock`) und die Zeilen aus `SystemLines`. Ohne `SystemLines` nur Version und Laufzeit. Ein Knopf „In Zwischenablage kopieren“ (`DesktopClipboard.Text`).
- Tests: `System_ShowsVersionAndUptime` (725000 ms → `0:12 h`); `System_VersionNotPrefixedTwice`; `System_WithoutLines_ShowsOnlyVersionAndUptime`; `System_Copy_PutsAllLinesIntoClipboard`.

### S2 – Benutzer

- `Visible` = `Accounts?.IsAdmin(Actor)`. Liste der Konten (`UiList`, Zeile `Name  Administrator|Benutzer  (Sie)`), Knöpfe „Neu“, „Löschen“, „Rolle ändern“.
- „Neu“: Name, Kennwort, Wiederholung (`UiTextBox.Masked`), `UiCheckBox` „Administrator“. `Passwords.Post(accounts.CreateUserWork(actor, name, admin, password))`, Ergebnis in `Update` über `Poll`. Kennwortfelder nach jedem Versuch leeren.
- „Löschen“ und „Rolle ändern“ über `UiConfirm` (Löschen als `danger`); für das eigene Konto gesperrt (`IsSelf`).
- Vor jeder Aktion SE1 mit dem Befehl `user`.
- `AccountService.Accounts` und `SetRole` wie im Vertrag. `SetRole` nutzt `tryBeginWrite`, `SaveOrUndo` und das Abmelden aller Sitzungen des Kontos wie `DeleteUser`. Weil das eigene Konto ausgeschlossen ist, bleibt immer ein Administrator.
- Tests `UserManagementTests`: `Accounts_NormalUser_Empty`; `Accounts_Admin_ListsSortedWithSelfFlag`; `SetRole_PromotesUser_LogsOutAllItsSessions` (auch eine Terminalsitzung des Kontos); `SetRole_OwnAccount_Rejected`; `SetRole_UnknownName_Denied`; `SetRole_SaveFails_RoleUnchanged`.
- Tests `UsersPageTests`: `Page_HiddenForNormalUser`; `Create_MismatchedPasswords_ShowsError_NoAccount`; `Create_Valid_AddsAccount_ClearsPasswordFields`; `Create_CommandDenied_ShowsError` (`Authorize` lehnt ab); `Create_PasswordServiceBusy_ShowsMessage`; `Delete_Self_Disabled`; `Delete_Confirmed_RemovesAccount`; `Delete_Cancelled_KeepsAccount`.

### S3 – Netzwerk

- `NetworkSettings`, `NetworkPreferences`, `NetworkDetails` wie im Vertrag; `CosmosNetworkService` veröffentlicht `Details` im selben Schnappschuss wie die Adresse.
- Die Datei in `MigrationPlan` neben `LoginPreferences.FileName` (Zeile 162) eintragen; Test in `LayoutMigrationTests` wie für `.zehos-login.conf`. Den Schreibschutz für normale Benutzer belegt ein Test nach dem Muster `LoginSettingsTests.cs:189`.
- `NetworkAutoConfiguration` liest `settings()` bei jedem Versuch. Die Bootreihenfolge (Einbinden, Konten laden, Automatik starten) macht die gespeicherte Wahl beim ersten Versuch lesbar, wenn `/data` eingebunden ist; sonst gilt DHCP.
- Seite (nur Administratoren): Adapter, MAC, Zustand (`NetworkStatus.Text`), `UiCheckBox` „Automatisch (DHCP)“, vier Felder (bei DHCP `Enabled = false`), „Übernehmen“. Übernehmen: SE1 mit `net`, bei statisch `Ipv4Configuration.Validate`, dann `UiJob` mit `Network.Execute("dhcp" | "static", …)`; bei Erfolg `NetworkPreferences.Apply`. Fehlertext des Dienstes in die Statuszeile. Abbruch-Knopf, solange der Auftrag läuft.
- Tests `NetworkPreferencesTests`: `Parse_Empty_IsDhcp`; `SerializeParse_RoundTrips`; `Parse_StaticWithBadMask_FallsBackToDhcp` (`255.0.255.0`); `Parse_TimeServerWithSpace_FallsBackToDefault`; `Apply_User_Denied`; `Apply_Admin_SavesAndLoads`; `File_NotWritableByNormalUser`.
- Tests `NetworkAutoConfigurationTests`: `StoredStatic_ExecutesStaticNotDhcp`; `NoFile_UsesDhcp`; `StoredTimeServer_UsedForSync`.
- Tests `NetworkPageTests`: `Page_HiddenWithoutService`; `Dhcp_Checked_DisablesAddressFields`; `Apply_InvalidAddress_ShowsError_NothingExecuted`; `Apply_Static_ExecutesAndSaves`; `Apply_ServiceFails_DoesNotSave`; `Apply_NotAdmin_ShowsError`; `Apply_CommandDenied_ShowsError`.

### S4 – Datum & Zeit

- Zeigt Ortszeit und Datum (`LocalTime`, wie die Taskleiste), Hinweis „Zeitzone Europe/Berlin“, Feld „Zeitserver“ und „Jetzt abgleichen“.
- Abgleich: SE1 mit `net`, `UiJob` mit `Network.Execute("time", [server])`; der Server wird über `NetworkPreferences.Apply` gespeichert.
- Tests: `Time_ShowsLocalTime` (`2026-01-02T03:04:05Z` → `04:04`); `Sync_RunsTimeOperationWithServer`; `Sync_Fails_ShowsServiceMessage`; `Server_Invalid_NotSaved`.

### S5 – Speicher

- Nur Administratoren, nur mit `Storage`. Liste der Laufwerke aus `Storage.GetDevices()` (`Name`, Größe, Partitionen), darunter belegt/frei von `/data` über `DiskSpace`.
- „Aushängen“ und „Einbinden“: zuerst `RequestCloseAll()` (bei `false` nichts tun; das Fenster mit dem Entwurf kommt nach vorn), dann `UiConfirm` („Alle Benutzer werden abgemeldet und alle Fenster geschlossen.“; für andere Laufwerke als `DataDiskSelector.ExistingDevice` zusätzlich der Name der Platte, das ersetzt `--yes`), dann SE1 mit `disk`, `Storage.Unmount()` bzw. `Storage.Mount(name)`, danach `StorageChanged`.
- Die Ablehnung bei laufendem Linux-Programm oder Kopiervorgang kommt aus dem Dienst und erscheint als dessen Meldung.
- Kein Formatieren, kein `UseDataDisk`.
- Tests: `Page_HiddenForNormalUser`; `Page_HiddenWithoutStorage`; `Lists_DevicesWithSizes`; `Unmount_DirtyEditor_AbortsBeforePrompt`; `Unmount_Confirmed_CallsServiceAndStorageChanged`; `Unmount_Cancelled_DoesNothing`; `Mount_OtherDisk_PromptNamesDisk`; `Unmount_ServiceFails_ShowsMessage_NoStorageChanged`; `Action_Denied_ShowsError`.

### S6 – Programm „Apps“: installiert, entfernen

- `PackageOperations.Installed` und `Remove`: der Kern aus `PackageShellCommands.List` und `.Remove` (`:214-240`) samt Kennungsprüfung (`:114-115`); `PackageShellCommands` ruft ihn und behält nur Ausgabe und Auftragsverwaltung. Verhalten der Shell bleibt gleich (vorhandene Pakettests grün).
- `PackageManagerApp`: Fenster 800 × 560 (Mindestgröße 640 × 440) mit Liste der installierten Pakete (Kennung, Version, bei alten Wasm-Paketen der Zusatz „startet nicht mehr“), Statuszeile und „Entfernen“. Entfernen über `UiConfirm`, dann `UiJob` mit `Packages.Remove(id, token)`; vorher SE1 mit `pkg`. Das Fenster meldet `CapturesEscape`, solange die Rückfrage offen ist, und bricht beim Schließen einen laufenden Auftrag ab (`RequestClose` fragt bei laufendem Auftrag nach).
- Normale Benutzer können das Programm öffnen und sehen die Liste; „Entfernen“ fehlt für sie.
- `Desktop.OpenPackages()` und der Eintrag „Apps“ in `applications` nur mit `services.Packages` (also nicht in Recovery, Sicherheits-Recovery, Installer und nicht in Hosttests ohne Dienst). Golden `menue-*` bleiben deshalb bitgleich; ein eigener Test mit Dienst prüft den Eintrag.
- Läuft schon ein Paketauftrag (Shell oder Fenster), kommt die Ablehnung des Dienstes als Meldung.
- Tests `PackageOperationsTests`: `Installed_ListsBothStores`; `Remove_NativePackage_Removes`; `Remove_WasmOnly_Removes`; `Remove_InvalidId_Rejected`; `Remove_RunningWasmPackage_Fails`; `Remove_WhileOtherJobRuns_ServiceRejects`.
- Tests `PackageManagerAppTests`: `MenuEntry_OnlyWithPackageService`; `OpenPackages_Twice_ActivatesExistingWindow`; `Lists_InstalledPackages`; `NormalUser_SeesList_NoRemoveButton`; `Remove_Confirmed_RemovesAndRefreshes`; `Remove_Fails_ShowsMessage`; `Remove_CommandDenied_ShowsError`; `Close_WhileJobRuns_AsksThenCancels`; `Confirm_Open_CapturesEscape`.

### S7 – Programm „Apps“: Katalog, installieren, aktualisieren

- `PackageOperations.Available`, `Install`, `UpgradeAll`: der Kern aus `PackageShellCommands.cs:136-216` samt der Prüfungen „nicht im Katalog“ und „Kernel ohne LinuxRun installiert nichts“ (`:184-190`); die Shell behält ihre Texte und ruft den Kern.
- Fenster: zwei Reiter „Installiert“ und „Verfügbar“ (zwei `UiButton` mit `Selected`). „Verfügbar“ lädt den Katalog (`UiJob`, abbrechbar) und zeigt Kennung, Version, Größe (`ContentBytes`); „Aktualisieren“ lädt ihn neu. „Installieren“ und „Alle aktualisieren“ nur für Administratoren. Fortschritt: Phase, Datei, Balken aus `PackageProgress.CompletedBytes/TotalBytes`; „Abbrechen“ während des Auftrags.
- Nach einer Installation erscheint das Paket im Startmenü über den vorhandenen Weg (`RefreshExternal`).
- Tests `PackageOperationsTests`: `Available_ExcludesInstalled`; `Install_UnknownId_NotInCatalog`; `Install_WithoutLinuxRun_Rejected`; `Install_ReportsProgress`; `UpgradeAll_NothingToDo_SaysCurrent`; gegen `DirectoryPackageSource`.
- Tests `PackageManagerAppTests`: `Available_ListsOnlyNotInstalled`; `Install_ShowsProgress_ThenAppearsInInstalled`; `Install_Cancel_LeavesNothingInstalled`; `Catalog_SourceUnreachable_ShowsMessage`; `NormalUser_Available_NoInstallButton`.
- Abnahme im Gast: `rechner` aus dem Fenster installieren, im Startmenü starten, entfernen; dasselbe mit einem laufenden `pkg`-Auftrag in einem Terminal (Ablehnung sichtbar).

### S8 – Updates

- `UpdateController` bekommt den Belegt-Schutz (`IsBusy`); ein zweiter Aufruf von `Check` oder `Install`, auch aus der Shell, wird abgelehnt.
- Seite: nur Administratoren, nur mit `Updates`. Zeigt laufende Version und Quelle. „Nach Updates suchen“ und „Installieren“ (nach `UiConfirm`) laufen über `UiJob`; es gibt kein Abbrechen. Nach Erfolg der Text der Shell („Kernel installiert. Bitte neu starten; die vorherige Version bleibt im Bootmenü.“) und „Neu starten“ (`RunPower("reboot")`).
- Vorher SE1 mit `update`. Ist das Netzwerk belegt, erscheint die Meldung des Dienstes („Netzwerkdienst ist belegt.“).
- Während einer Installation scheitert eine Energieaktion nach zwei Sekunden an der laufenden Aufgabe; das ist gewollt.
- Tests: `Page_HiddenWithoutUpdates`; `Check_NewerVersion_EnablesInstall`; `Check_Fails_ShowsMessage_InstallStaysDisabled`; `Install_Cancelled_DoesNothing`; `Install_Success_OffersRestart`; `Restart_CallsRunPowerOnce`; `Install_WhileShellUpdateRuns_Rejected`; `Check_NotAdmin_ShowsError`.

### S9 – Bedienhilfen

- `UiCheckBox` „Hoher Kontrast“ → `preferences.Apply(Settings with { HighContrast = … })`; `DesktopPreferences.Load/Apply` geben das Feld an `SetTheme`.
- Palette bei hohem Kontrast: Hintergrund und Fläche `0xff000000`, Text und Sekundärtext `0xffffffff`, Rahmen `0xffffffff`, `Muted` `0xff000000`, Akzent `0xffffff00` mit Akzenttext `0xff000000`, Auswahl `0xff0000ff`, `Danger` `0xffff6060`, `Success` `0xff60ff60`, `Warning` `0xffffff00`, `Dark = true`. `dark` und `accent` wirken dann nicht. Der Anmeldebildschirm bleibt bei seinen eigenen Einstellungen.
- Nicht erfasst (Grenze): Schatten, Desktopsymbole, Zeigerumriss, Terminalprofile, Paket-Apps, Installer.
- Tests: `HighContrast_SetsPalette`; `HighContrast_Off_PaletteAsBefore` (für beide Farbschemata und alle sechs Akzente gleich den bisherigen Werten); `Page_Toggle_SavesAndApplies`; `Login_AfterHighContrastUser_KeepsLoginTheme`; neues Golden `einstellungen-kontrast`.

### S10 – Desktop & Taskleiste

- Je Programm aus `applications` und den installierten Paket-Apps eine `UiCheckBox` „In der Taskleiste“ (in einem `UiScrollView`); bei `MaximumPins` gewählten sind die übrigen `ReadOnly`.
- `Desktop`: `pinned` (nicht mehr `readonly`) wird aus `Preferences.Settings.Pins` gebaut (null = Dateien, Terminal, Einstellungen) und bei geänderter `Preferences.Revision` neu; unbekannte Namen (deinstalliertes Paket) werden übersprungen, bleiben aber gespeichert. Unter 1024 px Breite zeigt die Leiste höchstens die ersten drei, damit acht Fenster weiter links der Arbeitsflächen bleiben.
- Betroffene Tests mit Leistengrenzen: `DesktopTests.cs` (13 Stellen), `DesktopRedesignTests.cs` (5), `DesktopWorkspaceTests.cs` (3), `DesktopE2ETests.cs` (1); mit Standardwerten bleiben sie unverändert.
- Tests: `Pins_Default_FilesTerminalSettings`; `Pins_Custom_ShownInOrder`; `Pins_UnknownName_SkippedButKept`; `Pins_Seventh_CheckboxReadOnly`; `Pins_Below1024_ShowsFirstThree`; `Taskbar_SixPinsEightWindows_At1024_StayLeftOfWorkspaces`; Golden `desktop-leer` und `menue-*` bitgleich mit Standardwerten.

### S11 – Tastenkürzel

- `ShortcutList.Groups`: feste Liste (Gruppe, Kürzel, Wirkung) für Desktop, Fenster, Arbeitsflächen, Terminal, Dateien, Editor, aus `docs/handbuch/BEDIENUNG.md`. Die Seite zeigt sie als Text in einem schreibgeschützten mehrzeiligen `UiTextBox` (rollt und lässt sich seit G7 markieren und kopieren); je Zeile Kürzel und Wirkung, Gruppen durch eine Leerzeile getrennt.
- Kürzel, die erst andere Pakete einführen (G7, D2, D8, F3, F7–F9), trägt das jeweilige Paket hier nach.
- Tests: `Shortcuts_AllGroupsNonEmpty`; `Shortcuts_NoDuplicateKeysWithinGroup`; `Page_ScrollsToLastEntry`.

### SE – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`: Absatz „Einstellungen“ neu (Seiten, wer sie sieht, SE5, SE11), Verweis bei den Shellbefehlen `user`, `net`, `disk`, `pkg`, `update`.
- Gast mit einer **Kopie** des Datenimages, QEMU zuerst, dann VMware: als Administrator jede Seite; Konto anlegen, Rolle ändern, löschen; feste Adresse setzen, neu starten, Adresse ist wieder da; zurück auf DHCP; Zeit abgleichen; `/data` aushängen (alle abgemeldet) und einbinden; im Programm „Apps“ ein Paket installieren und entfernen; Update suchen; hoher Kontrast; Taskleiste ändern. Als normaler Benutzer: Admin-Seiten fehlen. Recovery- und Installer-Build bauen und starten (Seiten ohne Dienst fehlen).
- Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Einstellungen der Shell (`net static`, `chperm`, `disk init/use`, `pkg source`, `update source`) bleiben dort.
- Aus- und Einhängen meldet alle Benutzer ab; das gilt ebenso für `disk mount/unmount` in der Shell, dort ohne Rückfrage an die Fenster.
- Ohne eingebundenes `/data` gibt es keine gespeicherte Netzwerkwahl; es gilt DHCP.
- Hoher Kontrast erfasst nur, was die gemeinsame Palette zeichnet.
- Updates lassen sich nicht abbrechen.
