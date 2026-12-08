# Bedienbarkeit, Gruppe S: Einstellungen (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md); baut auf [Gruppe G](2026-12-08-bedienbarkeit-g-grundlagen.md) auf.
Stand 8. Dezember 2026. Zeilenangaben beziehen sich auf `origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031);
`origin/feature/konto-seite` stand bei `08bde9e0b`. Entwurf, nichts gebaut oder im Gast geprüft.

## Ziel

Die Einstellungen decken ab, was heute nur die Shell kann: Systemangaben, Benutzer, Netzwerk, Zeit, Laufwerke, Pakete, Updates,
dazu Bedienhilfen, Taskleiste und eine Kürzelliste. Jede Seite ist eine eigene Klasse; neue Seiten ändern `SettingsApp.cs` nicht mehr.

Nicht im Umfang: Suche in den Einstellungen, Seite „Maus“, Zeitzonenwahl, Tastaturlayout, Skalierung, Befehlsrechte (`chperm` bleibt Shell),
Formatieren oder Wechseln der Datenplatte (`disk init`, `disk use` bleiben Shell), Sperren, Standard-Apps.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Aufbau | eine Klasse, eine Seitenleiste (`UiList pages`, 320 px), ein `UiPanel` für alle Seiten; `UpdateState` schaltet je Seite `Enabled` | `Apps/Settings/SettingsApp.cs:15,34-35,185-237` |
| Seiten | Anzeige, Personalisierung, Anmeldebildschirm (nur Administratoren) | `SettingsApp.cs:64-65` |
| Öffnen | `Desktop.OpenSettings()` baut `new SettingsApp(painter, Preferences, display, () => now, LoginPreferences, session?.Identity)` | `Graphics/Desktop.cs:232-233` |
| Dienste am Desktop | Der Desktop bekommt Shell- und Dateifabrik, Anzeige, Taskmanager-Abschnitte, Sitzung, Netzwerkstatus, Dateiaufträge; keine weiteren Dienste | `Desktop.cs:99-103`, `Graphics/DisplayService.cs:29-43`, `Runtime/InteractiveSession.cs:183`, `Kernel.cs:188-198` |
| Befehlsrechte | Die Shell prüft je Befehl `accounts.Authorize(identity, command)`; `user`, `security`, `disk`, `update`, `chperm`, `reboot`, `shutdown` sind anfangs nur für Administratoren | `Kernel.cs:508`, `Security/AccountService.cs:23` |
| Konten | `CreateUserWork` (Hash im Hintergrund, Übernahme danach), `DeleteUser` (nicht das eigene Konto), `ListUsers` liefert Text `"name id admin"`; Rolle ändern fehlt | `AccountService.cs` (`CreateUserWork`, `DeleteUser`, `ListUsers`); `Shell/AccountShellCommands.cs:60-74` |
| Netzwerk | `INetworkService.Status` (typisiert: Adapter, Link, Adresse) und `Execute(operation, arguments, token)` mit Text; Operationen `info`, `static` (IP, Maske, Gateway, DNS), `dhcp`, `time` (Server, Port) | `Network/INetworkService.cs`, `Network/CosmosNetworkService.cs:85-125` |
| Netzwerk beim Boot | immer DHCP, Zeitserver fest `pool.ntp.org`; nichts wird gespeichert | `Network/NetworkAutoConfiguration.cs:10-13` |
| Netzwerkrechte | `net dhcp/static/time` verlangen Administrator | `Shell/NetworkShellCommands.cs:30` |
| Laufwerke | `IStorageService.GetDevices/Mount/Unmount`; die Shell ruft danach `storageChanged` (Konten neu laden, Pakete abgleichen) und verlangt für fremde Platten `--yes` | `Storage/IStorageService.cs`, `Shell/StorageShellCommands.cs:41-67`, `Kernel.cs` (`StorageShellCommands`-Aufbau) |
| Pakete | `PackageService2.CurrentIndex()`, `ReadCatalog()`, `Update`, `Install`, `Upgrade`, `Remove` mit `CancellationToken` und `Action<PackageProgress>`; Quelle über `PackageStore.ReadSource()` (Standard `https://packages.pjoter.de/`); ändernde Befehle nur für Administratoren, ein Auftrag je Shell | `Packages/PackageService2.cs:70-486`, `Packages/PackageStore.cs:29,420`, `Shell/PackageShellCommands.cs:113,323` |
| Updates | `UpdateController.CurrentVersion`, `GetSource`, `SetSource`, `Check`, `Install`; die Shell ruft sie synchron | `Update/UpdateController.cs:20-65`, `Shell/UpdateShellCommands.cs` |
| Builds ohne Dienst | Installer: kein `updates`; Recovery, Sicherheits-Recovery, Installer: kein `pkg` (`ZEHOS_PACKAGES` aus) | `Kernel.cs:140,169,478` |
| Einstellungsdatei | `DesktopSettings.Parse` übergeht unbekannte Schlüssel; `Serialize` schreibt `version=2` | `Graphics/DesktopSettings.cs:24-60` |
| Geschützte Dateien | `.zehos-login.conf` liegt über `accounts.MetadataFiles` neben der Kontendatei und ist in der Layout-Migration eingetragen | `Graphics/LoginSettings.cs:74-98`, `Storage/Migration/MigrationPlan.cs:162` |
| Tests | `DesktopSettingsTests`, Golden `einstellungen-hell`, `einstellungen-dunkel`, `einstellungen-anmeldebildschirm` | `ProjektZeh.Tests/` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| SE1 | Seiten rufen Dienste direkt, prüfen aber vorher dieselbe Befehlsberechtigung wie die Shell (`Authorize(identity, "<befehl>")`) und dieselbe Administratorbedingung | Claude | `chperm` wirkt auch in den Einstellungen; kein Text wird geparst. |
| SE2 | Schutzprüfungen, die heute im Shellbefehl stehen und nicht im Dienst, werden vor der Nutzung in den Dienst oder einen gemeinsamen Baustein verschoben (Schritt 1 jedes Pakets) | Claude | Die Seite kann nichts, was die Shell ablehnt. |
| SE3 | Fehlt ein Dienst im Build (Recovery, Installer), erscheint die Seite nicht | Claude | Kein leerer Eintrag. |
| SE4 | Seiten nur für Administratoren erscheinen nur für Administratoren (wie „Anmeldebildschirm“); es gibt keine Rechteerhöhung im Fenster | Claude | Normale Benutzer sehen System, Konto, Anzeige, Personalisierung, Bedienhilfen, Desktop & Taskleiste, Tastenkürzel, Ton. |
| SE5 | Die Netzwerkseite speichert ihre Wahl; `net static`/`net dhcp` der Shell gelten weiter nur bis zum Neustart | Claude | Handbuch nennt den Unterschied. |
| SE6 | Katalog und Installieren stehen auf der Seite „Apps“ (kein eigenes Programm) | Claude, offen für Peter | Ein Ort für Pakete; S7 ist das größte Paket. |
| SE7 | S0 beginnt, nachdem die Seite „Konto“ (#1032) gemergt ist, und zieht sie mit um. Die Seite „Ton“ (AUD-6) kommt danach als `SettingsPage`; ist sie vorher da, zieht S0 sie mit um | Claude | Keine zwei Umbauten derselben Datei gleichzeitig. |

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
│ Apps           (A)│                                          │
│ Updates        (A)│                                          │
│ Benutzer       (A)│                                          │
│ Anmeldebildsch.(A)│                                          │
│ Tastenkürzel      │ Gespeichert.                             │
└──────────────────────────────────────────────────────────────┘
(A) nur für Administratoren sichtbar
```

## Vertrag

Paket S0 legt alles hier Genannte an (Seiten als leere Hüllen mit `Visible => false`); danach arbeiten S1 bis S11 nebeneinander.

```csharp
// Apps/Settings/SettingsPage.cs
internal abstract class SettingsPage
{
    public abstract string Id { get; }            // "system", "konto", "anzeige", "personalisierung", "bedienhilfen", "desktop", "ton",
                                                  // "netzwerk", "zeit", "speicher", "apps", "updates", "benutzer", "anmeldung", "kuerzel"
    public abstract string Title { get; }         // Text in der Seitenleiste und als Überschrift
    public virtual bool Visible => true;          // false: nicht in der Seitenleiste
    /// <summary>Alle Steuerelemente der Seite in Tab-Reihenfolge; SettingsApp fügt sie einmal seinem UiPanel hinzu.</summary>
    public abstract IReadOnlyList<UiControl> Controls { get; }
    /// <summary>Setzt Bounds in Fensterkoordinaten; area ist der Bereich rechts der Seitenleiste unter der Überschrift bis über die Statuszeile.</summary>
    public abstract void Layout(UiRect area, UiPainter painter);
    /// <summary>Vor jedem Zeichnen und nach jeder Eingabe: Enabled/Selected der Steuerelemente; active = diese Seite ist gewählt.
    /// Eine nicht aktive Seite setzt alle ihre Steuerelemente auf Enabled = false.</summary>
    public abstract void Refresh(bool active);
    public abstract void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active);
    public virtual void Update(long milliseconds) { }      // z. B. UiJob.Poll
    public virtual bool Handle(InputEvent value) => false; // vor dem Panel; true = verbraucht (offene Rückfrage)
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
    public BackgroundTaskService? Tasks { get; init; }
    public string Version { get; init; } = "";                    // Kernel.VersionText
    public Func<string[]>? SystemLines { get; init; }             // Zeilen des Taskmanager-Abschnitts mit CPU- und Speicherangaben
    public INetworkService? Network { get; init; }
    public NetworkPreferences? NetworkPreferences { get; init; }
    public Func<DateTime> UtcNow { get; init; } = () => SystemClock.UtcNow;
    public IStorageService? Storage { get; init; }
    public Action? StorageChanged { get; init; }                  // derselbe Rückruf wie bei StorageShellCommands
    public Func<string, ResultObject<(long TotalBytes, long AvailableBytes)>>? DiskSpace { get; init; }
    public PackageService2? Packages { get; init; }
    public Func<ResultObject<IPackageSource>>? OpenPackageSource { get; init; }   // aus PackageStore.ReadSource() und der HTTPS-Quelle
    public UpdateController? Updates { get; init; }
    public Func<string, bool>? RunPower { get; init; }            // "reboot"; über Desktop.RunPower mit der Rückfrage aus G1
    public Func<bool>? Logout { get; init; }                      // Desktop.RequestLogout (für Seite Konto)
}

// Apps/Settings/SettingsApp.cs
public SettingsApp(UiPainter painter, DesktopPreferences preferences, DisplaySettings? display, Func<long> clock,
    SettingsServices? services = null, string? page = null);      // ersetzt die Parameter loginPreferences und actor
public string PageId { get; }                                     // Id der gewählten Seite
public void Select(string id);                                    // unbekannte oder unsichtbare Id: keine Änderung
public const int DisplayPage = 0, PersonalizationPage = 1, LoginPage = 2;   // entfallen; Tests wählen über Select("anzeige") usw.

// Graphics/Desktop.cs
public bool OpenSettings(string? page = null);                    // vorhandenes Fenster: nach vorn und Select(page)
// Konstruktor: neuer optionaler Parameter SettingsServices? settings = null (durchgereicht von Kernel → InteractiveSession → DisplayService)

// Graphics/DesktopSettings.cs: neue Felder, alle in S0; Serialize schreibt sie nur, wenn sie vom Standard abweichen
public bool HighContrast { get; init; }                           // Schlüssel highContrast
public string[]? Pins { get; init; }                              // Schlüssel pins, Trennzeichen |, höchstens MaximumPins = 6; null = Standard (Dateien, Terminal, Einstellungen)
public bool IntroShown { get; init; }                             // Schlüssel introShown (für D9)

// Security/AccountService.cs (S2)
internal readonly record struct AccountInfo(string Name, bool Administrator, bool IsSelf);
public AccountInfo[] Accounts(UserSession actor);                 // leer ohne IsAdmin(actor); sortiert wie LoginNames
/// <summary>Ändert die Rolle eines fremden Kontos. Abgelehnt: kein Administrator, unbekannter Name, eigenes Konto.
/// Alle Sitzungen des Kontos werden abgemeldet. Gespeichert mit SaveOrUndo wie DeleteUser.</summary>
public ResultErr SetRole(UserSession actor, string name, bool administrator);

// Network/NetworkPreferences.cs (S3; plattformunabhängig)
internal sealed record NetworkSettings
{
    public bool Dhcp { get; init; } = true;
    public string Address { get; init; } = "", Mask { get; init; } = "", Gateway { get; init; } = "", Dns { get; init; } = "";
    public string TimeServer { get; init; } = NetworkAutoConfiguration.TimeServer;   // höchstens 253 Zeichen, nur Hostzeichen
    public string Serialize();                                    // Zeilen schlüssel=wert, version=1
    public static NetworkSettings Parse(string text);             // defekte Werte fallen einzeln auf den Standard; statisch nur, wenn Ipv4Configuration.Validate die vier Adressen annimmt
}
internal sealed class NetworkPreferences(AccountService accounts)
{
    public const string FileName = ".zehos-network.conf";         // über accounts.MetadataFiles, wie .zehos-login.conf
    public NetworkSettings Settings { get; }
    public ResultErr Load();                                      // fehlende Datei = Standard
    public ResultErr Apply(UserSession actor, NetworkSettings settings);   // Denied() ohne IsAdmin(actor)
}
// Network/INetworkService.cs (S3)
NetworkDetails? Details { get; }                                  // null ohne Adapter
internal sealed record NetworkDetails(string Adapter, string Mac, string? Address, string? Mask, string? Gateway, string[] Dns);
// Network/NetworkAutoConfiguration.cs (S3): neuer optionaler Parameter Func<NetworkSettings>? settings;
// bei Link ohne Adresse: statisch gespeichert → Execute("static", …), sonst DHCP wie bisher; Zeitabgleich mit settings().TimeServer.

// Graphics/UiPainter (UI/UiControl.cs) (S9)
public static void SetTheme(bool dark, int accent, bool highContrast = false);
```

## Arbeitspakete

Story-Branch `feature/bedienbarkeit-s` von `feature/bedienbarkeit-g` (nach G3, G4, G5, G6 und nach dem Merge von #1032); jedes Paket auf
`feature/bedienbarkeit-s-<nr>` und per Merge zurück. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| S0 | Gerüst, Vertrag, Verdrahtung, Umzug der vorhandenen Seiten | `Apps/Settings/SettingsApp.cs`, neu `Apps/Settings/SettingsPage.cs`, `SettingsServices.cs`, `Apps/Settings/Pages/{Display,Personalization,Login,Account}Page.cs` und Hüllen aller übrigen Seiten; `Graphics/Desktop.cs` (`OpenSettings`, Konstruktor), `Graphics/DisplayService.cs`, `Runtime/InteractiveSession.cs`, `Kernel.cs`, `Graphics/DesktopSettings.cs`; `Tests/DesktopSettingsTests.cs`, `Tests/DesktopScenario.cs` | G3, G4, G6, #1032 | – |
| S1 | Seite System | `Pages/SystemPage.cs`, neu `Tests/SystemPageTests.cs` | S0 | alle S |
| S2 | Seite Benutzer | `Pages/UsersPage.cs`, `Security/AccountService.cs`, neu `Tests/UsersPageTests.cs`, `Tests/UserManagementTests.cs` | S0, G5 | alle S außer S0 |
| S3 | Netzwerk: Speicherung, Details, Seite | neu `Network/NetworkPreferences.cs`, `Network/INetworkService.cs`, `Network/CosmosNetworkService.cs`, `Network/NetworkAutoConfiguration.cs`, `Storage/Migration/MigrationPlan.cs`, `Kernel.cs` (nur Aufbau von `NetworkPreferences`), `Pages/NetworkPage.cs`, neu `Tests/NetworkPreferencesTests.cs`, `Tests/NetworkPageTests.cs`, Netzwerk-Fakes der Tests | S0 | alle S außer S4 |
| S4 | Seite Datum & Zeit | `Pages/TimePage.cs`, neu `Tests/TimePageTests.cs` | S3 | alle S |
| S5 | Seite Speicher | `Pages/StoragePage.cs`, neu `Tests/StoragePageTests.cs` | S0, G5 | alle S |
| S6 | Seite Apps: installiert, entfernen | `Pages/AppsPage.cs`, neu `Tests/AppsPageTests.cs` | S0, G5 | alle S außer S7 |
| S7 | Seite Apps: Katalog, installieren, aktualisieren | `Pages/AppsPage.cs`, neu `Packages/PackageOperations.cs`, `Shell/PackageShellCommands.cs`, `Tests/AppsPageTests.cs`, neu `Tests/PackageOperationsTests.cs` | S6 | alle S |
| S8 | Seite Updates | `Pages/UpdatesPage.cs`, neu `Tests/UpdatesPageTests.cs` | S0, G5 | alle S |
| S9 | Seite Bedienhilfen: hoher Kontrast | `Pages/AccessibilityPage.cs`, `UI/UiControl.cs` (`SetTheme`), Aufrufer von `SetTheme` in `Graphics/Desktop.cs`, neu `Tests/AccessibilityPageTests.cs`, neues Golden `einstellungen-kontrast` | S0 | alle S außer S10 (beide `Desktop.cs`) |
| S10 | Seite Desktop & Taskleiste: angeheftete Apps | `Pages/TaskbarPage.cs`, `Graphics/Desktop.cs` (`pinned`, `PinnedBounds`, `TaskBounds`), neu `Tests/TaskbarPageTests.cs` | S0, S9 | alle S |
| S11 | Seite Tastenkürzel | `Pages/ShortcutsPage.cs`, neu `Apps/Settings/ShortcutList.cs`, neu `Tests/ShortcutsPageTests.cs` | S0 | alle S |
| SE | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md` | Doku je Seite, Gast nach allen | – |
| SR | unabhängiges Review, dann PR | – | SE | – |

Nach S0 laufen bis zu acht Pakete gleichzeitig (S1, S2, S3, S5, S6, S8, S9, S11). Die drei vorhandenen Golden-Bilder der Einstellungen
ändern sich mit jeder Seite, die im Testszenario sichtbar ist (S1, S9, S10, S11): Wer zuletzt mergt, erzeugt sie neu und sieht sie an.

### S0 – Gerüst (zuerst, allein)

- `SettingsApp` behält Seitenleiste, ein `UiPanel`, Überschrift und Statuszeile. Es hält `SettingsPage[] pages` (feste Reihenfolge wie im Bild), zeigt nur `Visible`-Seiten und ruft je Seite `Layout`, `Refresh(active)`, `Draw`, `Update`, `Handle`, `Close`.
- Vorhandene Seiten unverändert umziehen: `DisplayPage` (Zeilen 172-183, 256-290, Layout 351-361), `PersonalizationPage` (291-312, 363-375), `LoginPage` (146-170, 314-329, 380-411, `Visible` = `Login?.CanEdit(Actor)`), dazu die Seite „Konto“ aus #1032. `LoginControlBounds`, `LoginErrorShown`, `LoginStatusText` wandern zur `LoginPage`.
- Verdrahtung: `Kernel.InitializeServices` baut `SettingsServices` aus denselben Instanzen, die `CreateShell` verwendet (`accounts`, `desktopIdentity`, `networkService`, `storage`, `packages2`, `updates`, `fileTasks`), und reicht ihn über `InteractiveSession` und `DisplayService` an `Desktop`. Unter `#if ZEHOS_INSTALLER` bleibt `Updates` null, ohne `ZEHOS_PACKAGES` bleiben `Packages` und `OpenPackageSource` null.
- `DesktopSettings`: drei neue Felder mit Parse und Serialize. `pins` wie `shortcuts` (Namen ohne `|`).
- Hüllen für alle übrigen Seiten mit `Visible => false`.
- Tests anpassen: `DesktopSettingsTests` wählen Seiten über `Select(id)`; neu `Settings_PageOrder_MatchesContract`; `Settings_HiddenPages_NotInSidebar`; `Settings_Select_UnknownId_KeepsPage`; `Settings_TabOrder_SidebarThenActivePageOnly`; `OpenSettings_WithPage_SelectsIt`; `OpenSettings_AlreadyOpen_SwitchesPage`; `DesktopSettings_NewKeys_RoundTrip`; `DesktopSettings_DefaultValues_SerializeUnchanged` (Text gleich dem bisherigen); `DesktopSettings_Pins_MoreThanSix_Truncated`.
- Abnahme: Golden `einstellungen-hell`, `einstellungen-dunkel`, `einstellungen-anmeldebildschirm` bitgleich; Hosttests grün; nativer Build und Recovery-Build; im Gast Einstellungen öffnen und alle vorhandenen Seiten bedienen.

### S1 – System

- Zeigt `ZehOS <Version>`, Laufzeit (`clock`), und die Zeilen aus `SystemLines` (CPU, Arbeitsspeicher). Ohne `SystemLines` nur Version und Laufzeit. Keine Bedienelemente außer „In Zwischenablage kopieren“ (`DesktopClipboard.Text`).
- Schritt 1: den Abschnitt in `CosmosSystemInfo.Sections` bestimmen, der CPU und Speicher trägt, und in `Kernel` als `SystemLines` übergeben.
- Tests: `System_ShowsVersionAndUptime` (725000 ms → `0:12 h`); `System_WithoutLines_ShowsOnlyVersionAndUptime`; `System_Copy_PutsAllLinesIntoClipboard`.

### S2 – Benutzer

- `Visible` = `Accounts?.IsAdmin(Actor)`. Liste der Konten (`UiList`, Zeile `Name  Administrator|Benutzer  (Sie)`), Knöpfe „Neu“, „Löschen“, „Rolle ändern“.
- „Neu“: Name, Kennwort, Wiederholung (`UiTextBox.Masked`), `UiCheckBox` „Administrator“. Start über `UiJob`: `accounts.CreateUserWork(actor, name, admin, password)` liefert die Rechenarbeit; deren Ergebnis (`Func<ResultErr>`) läuft in `done` auf der Schleife. Kennwortfelder nach jedem Versuch leeren.
- „Löschen“ und „Rolle ändern“ über `UiConfirm` (Löschen als `danger`); für das eigene Konto gesperrt (`IsSelf`).
- Vor jeder Aktion `Authorize("user")`.
- `AccountService.Accounts` und `SetRole` wie im Vertrag. `SetRole` nutzt `tryBeginWrite`, `SaveOrUndo` und das Abmelden der Sitzungen wie `DeleteUser`. Weil das eigene Konto ausgeschlossen ist, bleibt immer ein Administrator.
- Schritt 1: prüfen, wo die Shell die Zahl gleichzeitiger Kennwortberechnungen begrenzt (`ShellService.runningPasswordWorkers`, höchstens 2) und ob die Seite dieselbe Grenze braucht; wenn ja, den Zähler in den `AccountService` verlegen.
- Tests `UserManagementTests`: `Accounts_NormalUser_Empty`; `Accounts_Admin_ListsSortedWithSelfFlag`; `SetRole_PromotesUser_LogsOutItsSessions`; `SetRole_OwnAccount_Rejected`; `SetRole_UnknownName_Denied`; `SetRole_SaveFails_RoleUnchanged`.
- Tests `UsersPageTests`: `Page_HiddenForNormalUser`; `Create_MismatchedPasswords_ShowsError_NoAccount`; `Create_Valid_AddsAccount_ClearsPasswordFields`; `Create_CommandDenied_ShowsError` (`Authorize` lehnt ab); `Delete_Self_Disabled`; `Delete_Confirmed_RemovesAccount`; `Delete_Cancelled_KeepsAccount`.

### S3 – Netzwerk

- `NetworkSettings`, `NetworkPreferences`, `NetworkDetails` wie im Vertrag. `CosmosNetworkService.Details` liest dieselben Werte wie `info` (Zeilen 85-92).
- Die Datei `.zehos-network.conf` in `MigrationPlan` neben `LoginPreferences.FileName` (Zeile 162) eintragen und im Paket belegen, dass normale Benutzer sie weder über die Dateien-App noch über die Shell schreiben können (wie bei `.zehos-login.conf` in #1031).
- `NetworkAutoConfiguration`: liest `settings()` bei jedem Versuch (die Datei ist erst nach dem Einbinden von `/data` lesbar; vorher gilt DHCP). Schritt 1: Reihenfolge von Netzwerkautomatik, Einbinden und `accounts.Load()` im Boot belegen.
- Seite (nur Administratoren): Adapter, MAC, Zustand (`NetworkStatus.Text`), `UiCheckBox` „Automatisch (DHCP)“, vier Felder, „Übernehmen“. Übernehmen: `Authorize("net")`, bei statisch `Ipv4Configuration.Validate`, dann `UiJob` mit `Network.Execute("dhcp" | "static", …)`; bei Erfolg `NetworkPreferences.Apply`. Fehlertext des Dienstes in die Statuszeile. Abbruch-Knopf, solange der Auftrag läuft.
- Tests `NetworkPreferencesTests`: `Parse_Empty_IsDhcp`; `SerializeParse_RoundTrips`; `Parse_StaticWithBadMask_FallsBackToDhcp` (`255.0.255.0`); `Parse_TimeServerWithSpace_FallsBackToDefault`; `Apply_User_Denied`; `Apply_Admin_SavesAndLoads`; `AutoConfiguration_StoredStatic_ExecutesStaticNotDhcp`; `AutoConfiguration_NoFile_UsesDhcp`.
- Tests `NetworkPageTests`: `Page_HiddenWithoutService`; `Dhcp_Checked_DisablesAddressFields`; `Apply_InvalidAddress_ShowsError_NothingExecuted`; `Apply_Static_ExecutesAndSaves`; `Apply_ServiceFails_DoesNotSave`; `Apply_Denied_ShowsError`.

### S4 – Datum & Zeit

- Zeigt Ortszeit und Datum (`LocalTime`, wie die Taskleiste), Hinweis „Zeitzone Europe/Berlin“, Feld „Zeitserver“ und „Jetzt abgleichen“.
- Abgleich: `Authorize("net")`, `UiJob` mit `Network.Execute("time", [server])`; der Server wird über `NetworkPreferences.Apply` gespeichert.
- Tests: `Time_ShowsLocalTime` (`2026-01-02T03:04:05Z` → `04:04`); `Sync_RunsTimeOperationWithServer`; `Sync_Fails_ShowsServiceMessage`; `Server_Invalid_NotSaved`.

### S5 – Speicher

- Nur Administratoren. Liste der Laufwerke aus `Storage.GetDevices()` (`Name`, Größe, Partitionen), darunter belegt/frei von `/data` über `DiskSpace`.
- „Aushängen“: `UiConfirm` („Offene Dateien können danach nicht mehr gespeichert werden.“), `Authorize("disk")`, `Storage.Unmount()`, danach `StorageChanged`. „Einbinden“: `Storage.Mount(name)`; für andere Laufwerke als `DataDiskSelector.ExistingDevice` zuerst `UiConfirm` (entspricht `--yes`).
- Kein Formatieren, kein `UseDataDisk`.
- Schritt 1: belegen, dass die Ablehnung von `Unmount` bei laufendem Linux-Programm im Dienst (`storage.BeforeUnmount`, `CosmosStorageService.Unmount`) liegt und nicht im Befehl; sonst dorthin verschieben (SE2).
- Tests: `Page_HiddenForNormalUser`; `Lists_DevicesWithSizes`; `Unmount_Confirmed_CallsServiceAndStorageChanged`; `Unmount_Cancelled_DoesNothing`; `Mount_OtherDisk_AsksFirst`; `Unmount_ServiceFails_ShowsMessage_NoStorageChanged`; `Action_Denied_ShowsError`.

### S6 – Apps: installiert, entfernen

- Nur Administratoren, nur mit `Packages`. Liste aus `Packages.CurrentIndex().Value.Packages` (Kennung, Version). „Entfernen“ über `UiConfirm`, dann `UiJob` mit `Packages.Remove(id, token)`; Ergebnis `PackageChange2.Removed` in der Statuszeile.
- Vor der Aktion `Authorize("pkg")`.
- Schritt 1: belegen, (a) wo ein laufendes Paket das Entfernen verhindert und (b) ob `PackageService2` gleichzeitige Aufträge aus Shell und Seite ausschließt. Liegt eine der beiden Prüfungen nur in `PackageShellCommands`, in den Dienst verschieben (SE2).
- Tests: `Page_HiddenWithoutPackages`; `Lists_InstalledPackages`; `Remove_Confirmed_RemovesAndRefreshes`; `Remove_Fails_ShowsMessage`; `Remove_WhileBusy_Rejected`; `Close_CancelsJob`.

### S7 – Apps: Katalog, installieren, aktualisieren

- Schritt 1: `Shell/PackageShellCommands.cs:136-216` lesen und den typisierten Kern (Katalog laden, Installieren, Aktualisieren, je mit `CancellationToken` und `Action<PackageProgress>`) nach `Packages/PackageOperations.cs` ziehen; die Shell behält nur ihre Texte. Verhalten der Shell bleibt gleich (bestehende Pakettests grün).
- Seite: Umschalter „Installiert | Verfügbar“. „Verfügbar“ lädt über `OpenPackageSource` und `PackageOperations` den Katalog (`UiJob`, abbrechbar) und zeigt Einträge, die nicht installiert sind (Kennung, Version, Größe aus `ContentBytes`). „Installieren“, „Alle aktualisieren“. Fortschritt: Phase, Datei, Balken aus `PackageProgress.CompletedBytes/TotalBytes`.
- Tests `PackageOperationsTests`: Übernahme der bestehenden Fälle für Installieren und Aktualisieren gegen `DirectoryPackageSource`.
- Tests `AppsPageTests`: `Available_ListsOnlyNotInstalled`; `Install_ShowsProgress_ThenAppearsInInstalled`; `Install_Cancel_LeavesNothingInstalled`; `Catalog_SourceUnreachable_ShowsMessage`; `UpgradeAll_NothingToDo_SaysCurrent`.
- Abnahme im Gast: `rechner` installieren, im Startmenü starten, entfernen.

### S8 – Updates

- Nur Administratoren, nur mit `Updates`. Zeigt laufende Version (`CurrentVersion`) und Quelle (`GetSource`). „Nach Updates suchen“ (`Check`), danach „Installieren“ (über `UiConfirm`), nach Erfolg der Text der Shell („Kernel installiert. Bitte neu starten; die vorherige Version bleibt im Bootmenü.“) und „Neu starten“ (`RunPower("reboot")`).
- Vor jeder Aktion `Authorize("update")`.
- Schritt 1: belegen, ob `Check` und `Install` außerhalb der Hauptschleife laufen dürfen (Netzwerksperre, `StorageLock`). Wenn ja, über `UiJob`; wenn nein, synchron wie die Shell mit vorherigem Bild „Bitte warten ...“.
- Tests: `Page_HiddenWithoutUpdates`; `Check_NewerVersion_EnablesInstall`; `Check_Fails_ShowsMessage_InstallStaysDisabled`; `Install_Cancelled_DoesNothing`; `Install_Success_OffersRestart`; `Restart_CallsRunPowerOnce`.

### S9 – Bedienhilfen

- `UiCheckBox` „Hoher Kontrast“ → `preferences.Apply(Settings with { HighContrast = … })`.
- `UiPainter.SetTheme(dark, accent, highContrast)`: bei hohem Kontrast Hintergrund `0xff000000`, Fläche `0xff000000`, Text `0xffffffff`, Rahmen `0xffffffff`, Sekundärtext `0xffffffff`, Akzent `0xffffff00` mit schwarzem Akzenttext, Auswahl `0xff0000ff`; `dark` und `accent` wirken dann nicht. Alle Aufrufer von `SetTheme` mit `Preferences.Settings` geben das Feld mit; der Anmeldebildschirm bleibt bei seinen eigenen Einstellungen.
- Tests: `HighContrast_SetsPalette`; `HighContrast_Off_PaletteAsBefore` (für beide Farbschemata und alle sechs Akzente gleich den bisherigen Werten); `Page_Toggle_SavesAndApplies`; neues Golden `einstellungen-kontrast`.

### S10 – Desktop & Taskleiste

- Je Programm aus `applications` und den installierten Paket-Apps eine `UiCheckBox` „In der Taskleiste“ (in einem `UiScrollView`); höchstens `MaximumPins` gewählt, weitere sind gesperrt.
- `Desktop`: `pinned` wird aus `Preferences.Settings.Pins` gebaut (null = Dateien, Terminal, Einstellungen) und bei geänderter `Preferences.Revision` neu; unbekannte Namen (deinstalliertes Paket) werden übersprungen, bleiben aber gespeichert. `PinnedBounds` und `TaskBounds` rechnen mit der tatsächlichen Zahl.
- Tests: `Pins_Default_FilesTerminalSettings`; `Pins_Custom_ShownInOrder`; `Pins_UnknownName_SkippedButKept`; `Pins_Seventh_CheckboxDisabled`; `TaskBounds_ShiftWithPinCount`; Golden `desktop-leer` und `menue-*` bitgleich mit Standardwerten.

### S11 – Tastenkürzel

- `ShortcutList.Groups`: feste Liste (Gruppe, Kürzel, Wirkung) für Desktop, Fenster, Arbeitsflächen, Terminal, Dateien, Editor, aus `docs/handbuch/BEDIENUNG.md`. Seite zeigt sie zweispaltig in einem `UiScrollView`.
- Kürzel, die erst andere Pakete einführen (D2, F7), trägt das jeweilige Paket hier nach.
- Tests: `Shortcuts_AllGroupsNonEmpty`; `Shortcuts_NoDuplicateKeysWithinGroup`; `Page_ScrollsToLastEntry`.

### SE – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`: Absatz „Einstellungen“ neu (Seiten, wer sie sieht, SE5), Verweis bei den Shellbefehlen `user`, `net`, `disk`, `pkg`, `update`.
- Gast mit einer **Kopie** des Datenimages, QEMU zuerst, dann VMware: als Administrator jede Seite; Konto anlegen, Rolle ändern, löschen; feste Adresse setzen, neu starten, Adresse ist wieder da; zurück auf DHCP; Zeit abgleichen; `/data` aushängen und einbinden; Paket installieren und entfernen; Update suchen; hoher Kontrast; Taskleiste ändern. Als normaler Benutzer: Admin-Seiten fehlen. Recovery-Build bauen und starten (Seiten ohne Dienst fehlen).
- Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Einstellungen der Shell (`net static`, `chperm`, `disk init/use`, `pkg source`, `update source`) bleiben dort.
- Kontobefehle und Laufwerksaktionen, die synchron laufen, halten die Anzeige wie in der Shell kurz an.
- Ohne eingebundenes `/data` gibt es keine gespeicherte Netzwerkwahl; es gilt DHCP.
- Offen bis zu den jeweiligen „Schritt 1“-Prüfungen: Ort der Schutzprüfungen (S5, S6), Nebenläufigkeit von Paket- und Updateaufträgen (S6, S8), Grenze der Kennwortberechnungen (S2).
