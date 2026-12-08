# Anmeldebildschirm mit Benutzerauswahl und Münzwurf (Plan)

Stand 8. Dezember 2026, `master` @`48db76a7e`. Entwurf, nichts gebaut oder im Gast geprüft. Alle Zeilenangaben beziehen sich auf diesen Stand von `master`.

## Ziel

1. **Anmeldebildschirm wie KDE/Windows:** Hintergrundbild, Uhr, Liste der Benutzer zum Anklicken, Kreis mit Initiale, Kennwortfeld. Der Name wird nicht mehr getippt.
2. **Münzwurf als Scherz-Anmeldung:** Kopf oder Zahl wählen. Richtig: angemeldet ohne Kennwort. Falsch: ZehOS fährt herunter.
3. **Einstellbar:** Hintergrund, Farben und Widgets des Anmeldebildschirms legt ein Administrator für alle fest. Fünf Widgets: Uhr, Datum, Netzwerk, System, Begrüßung.

Nicht im Umfang: Benutzerbilder, eigenes Bild (BMP) als Anmeldehintergrund, frei verschiebbare Widgets, Ein/Aus-Knöpfe auf dem Anmeldebildschirm, Sitzungs- oder Sprachauswahl, Änderungen an der Textshell-Anmeldung (`InteractiveSession`, `LoginFlow`), Änderungen am Format der Kontendatei.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Anmeldefenster | ein Rahmen 720 px, Name und Kennwort nacheinander in dasselbe Textfeld, einfarbiger Hintergrund | `Graphics/LoginScreen.cs`, `Graphics/Desktop.cs:786-787` |
| Ablauf | `LoginFlow.Submit(name)`, dann `Submit(kennwort)` startet `login <Name>` der Shell; Prüfung im Hintergrund, Ergebnis über `Shell.Poll` | `Runtime/LoginFlow.cs`, `LoginScreen.Update()` |
| Kontonamen | nur für Administratoren lesbar (`ListUsers`), unbekannte Namen rechnen gleich lang | `Security/AccountService.cs:425`, `LoginWork` |
| Ersteinrichtung, gesperrte Konten | eigener Dreischritt (Name, Kennwort, Wiederholung) bzw. Text „Konten gesperrt“ | `LoginFlow`, `LoginScreen.Render` |
| Sitzung an den Desktop | `new DesktopSession(accounts, shell, identity)` an genau einer Stelle im Produkt | `Runtime/InteractiveSession.cs:183` |
| Ausschalten | `shutdown` ist anfangs nur für Administratoren erlaubt; ein abgemeldeter Bildschirm darf es über die Shell nicht | `AccountService.AdministrativeCommands`, `Shell/PowerShellCommands.cs` |
| Vorbereitung vor dem Ausschalten | `PowerShellCommands.Execute` hängt aus, nimmt bei Fehlschlag zurück | `Shell/PowerShellCommands.cs`, `Kernel.cs:466-468` |
| Zufall | `CosmosSaltSource.Fill(byte[])`, wirft `CryptographicException` ohne RDSEED/RDRAND/virtio-rng | `Security/CosmosSaltSource.cs`, `Security/HardwareRandom.cs` |
| Hintergrund, Uhr, Initiale | `PrepareWallpaper()`, `getUtcNow`, Kreis mit Initiale im Startmenü | `Desktop.cs:835`, `:101`, `:922-925` |
| Neuzeichnen | gesperrt alle 500 ms oder wenn `login.Update()` wahr liefert | `Desktop.cs:717-735` |
| Bestehende Tests | zwei Desktop-Anmeldetests tippen den Namen, dazu `DesktopScenario` und Golden-Bilder | `UserManagementTests.cs:416,449`, `DesktopScenario.cs` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| E1 | Kontonamen stehen ohne Anmeldung auf dem Bildschirm | Benutzer (gewünscht) | Der Schutz vor dem Erraten von Namen entfällt am Desktop; die Textshell bleibt wie bisher. |
| E2 | Ein verlorener Münzwurf schaltet aus, ohne dass jemand angemeldet ist | Benutzer (gewünscht) | Jeder vor dem Bildschirm kann den Rechner ausschalten. Eigener Weg an der Befehlsrechteprüfung vorbei, aber mit derselben Vorbereitung wie `shutdown`. |
| E3 | Ein gewonnener Münzwurf ersetzt das Kennwort, aber nur bei Konten ohne Administratorrechte | Benutzer (8. Dezember) | Wer neu startet und wieder wirft, kommt irgendwann in jedes normale Konto. Administratorkonten zeigen den Münzwurf nicht; gibt es nur den Administrator, erscheint er gar nicht. |
| E4 | Hintergrund, Farben und Widgets stellt ein Administrator für alle ein | Claude | Vor der Anmeldung ist noch kein Benutzer bekannt, und persönliche Einstellungen samt privatem Hintergrundbild liegen im geschützten Heimatverzeichnis; sie abgemeldet zu lesen, würde diesen Schutz aufweichen. Der Desktop nach der Anmeldung bleibt je Benutzer einstellbar wie bisher. |
| E5 | Widgets stehen in einer Spalte oben rechts, ein- und ausschaltbar, Reihenfolge wählbar | Claude | Kein freies Verschieben; dafür passt jede Auswahl in jede Auflösung ab 640 px. |

## Bild

```
┌──────────────────────────────────────────────────────────┐
│                                      ┌────────────────┐  │
│                                      │ 14:32          │  │
│                                      │ Di, 8. Dezember│  │
│                                      │ Netz: 10.0.2.15│  │
│                                      │ Willkommen!    │  │
│                                      └────────────────┘  │
│                          ( P )                           │
│                          peter                           │
│               [ Kennwort ••••••••        ]               │
│               Meldung, höchstens zwei Zeilen             │
│                      [ Münzwurf ]                        │
│                                                          │
│  (a) admin                                               │
│  (p) peter  ◄                                            │
│  (l) lars                                                │
└──────────────────────────────────────────────────────────┘

Münzwurf:            ( K )            nach falschem Tipp:
              [ Kopf ]  [ Zahl ]      „Falsch. ZehOS wird ausgeschaltet.“
```

## Vertrag

Paket V legt diese Signaturen zuerst auf den Story-Branch; danach arbeiten A, B und C nebeneinander.

```csharp
// Security/AccountService.cs
/// <summary>Kontonamen für die Auswahl im Anmeldefenster, ohne Anmeldung lesbar; keine Ids, keine Rollen.</summary>
public string[] LoginNames();                 // leer, solange !IsReady; sortiert mit StringComparer.OrdinalIgnoreCase

/// <summary>Ob dieses Konto den Münzwurf anbieten darf (E3 b: kein Administrator).</summary>
public bool AllowsCoinLogin(string name);

/// <summary>Meldet nach gewonnenem Münzwurf ohne Kennwort an; verweigert alles, was AllowsCoinLogin verweigert.</summary>
public ResultErr CoinLogin(UserSession session, string name);
// Denied() bei !AllowsCoinLogin(name) oder session.UserId != null; sonst session.Login(...) wie LoginWork.

// Graphics/LoginSettings.cs (Paket V vollständig, mit Tests)
internal sealed record LoginSettings
{
    public const int MaximumGreeting = 80;
    public bool Dark { get; init; } = true;
    public int Accent { get; init; }                            // wie DesktopSettings
    public int Wallpaper { get; init; }                         // 0..3, WallpaperImage.BuiltInNames
    public string[] Widgets { get; init; } = ["clock", "date"]; // Reihenfolge = Anzeige; unbekannte und doppelte Ids verworfen
    public string Greeting { get; init; } = "";
    public string Serialize();                                  // Zeilen schlüssel=wert wie DesktopSettings, version=1
    public static LoginSettings Parse(string text);             // defekte Werte fallen einzeln auf den Standard
}
internal sealed class LoginPreferences(AccountService accounts)
{
    public const string FileName = ".zehos-login.conf";         // neben .zehos-commands.db, über accounts.MetadataFiles
    public LoginSettings Settings { get; }
    public int Revision { get; }                                // steigt bei jeder sichtbaren Änderung
    public ResultErr Load();                                    // ohne Anmeldung; fehlende Datei = Standard
    public ResultErr Apply(UserSession actor, LoginSettings settings);  // Denied() ohne accounts.IsAdmin(actor)
}

// Graphics/LoginWidgets/LoginWidget.cs (Paket V; die fünf Widgetdateien als leere Hüllen mit Höhe 0)
internal readonly record struct LoginWidgetContext(DateTime UtcNow, long Milliseconds, NetworkStatus? Network, string Greeting);
internal abstract class LoginWidget
{
    public const int Width = 320;
    public abstract string Id { get; }                          // "clock", "date", "network", "system", "greeting"
    public abstract string Title { get; }                       // Anzeige in den Einstellungen
    public abstract int Height(UiPainter painter, in LoginWidgetContext context);   // 0 = nichts anzuzeigen
    public abstract void Draw(PixelSurface surface, UiPainter painter, UiRect bounds, in LoginWidgetContext context);
    public static readonly LoginWidget[] All;                   // feste Reihenfolge der fünf
    /// <summary>Zeichnet die gewählten Widgets untereinander (Abstand 12 px) und hört auf, sobald eines nicht mehr passt.</summary>
    public static void DrawColumn(PixelSurface surface, UiPainter painter, UiRect area, string[] ids, in LoginWidgetContext context);
}

// Graphics/LoginScreen.cs
internal sealed record DesktopSession(AccountService Accounts, ShellService Shell, UserSession Identity,
    Func<ResultErr>? Shutdown = null, Action<byte[]>? FillRandom = null);
// Münzwurf wird nur angeboten, wenn Shutdown und FillRandom gesetzt sind. Bestehende Aufrufer bleiben unverändert.

// Runtime/CoinFlip.cs (Paket A)
internal enum CoinSide { Kopf, Zahl }
internal enum CoinState { Choosing, Flipping, Won, Lost }
internal sealed class CoinFlip(Action<byte[]> fillRandom)
{
    public const int FlipMilliseconds = 1500;
    public CoinState State { get; }
    public ResultErr Choose(CoinSide guess, long milliseconds); // zieht sofort 1 Byte, Bit 0: 0 = Kopf, 1 = Zahl
    public bool Update(long milliseconds);                      // wahr, solange geworfen wird oder der Zustand wechselt
    public CoinSide Face(long milliseconds);                    // beim Werfen alle 100 ms wechselnd, danach das Ergebnis
    public void Reset();
}

// Graphics/CoinPanel.cs (Paket A)
internal sealed class CoinPanel(CoinFlip coin, UiPainter painter)
{
    public UiRect Bounds { get; set; }                          // 320 x 200
    public void Handle(InputEvent value, long milliseconds);    // Tasten K/Z und Klick auf die zwei Knöpfe, nur in Choosing
    public void Render(PixelSurface surface, long milliseconds);
}

// Shell/PowerShellCommands.cs (Paket B)
/// <summary>Ausschalten ohne Befehlsrechteprüfung, für den verlorenen Münzwurf; gleiche Vorbereitung wie shutdown.</summary>
public ResultErr ShutdownNow(ITextOutput output);               // = Execute("shutdown", [], prepare, restore, shutdown, ...)

// Graphics/LoginScreen.cs (Paket C)
public LoginScreen(DesktopSession session, UiPainter painter, int width, int height, Func<DateTime> getUtcNow);
public bool Update(long milliseconds);                          // bisher Update()
public void Render(PixelSurface surface, long milliseconds);    // bisher Render(surface)
```

## Arbeitspakete

Story-Branch `feature/anmeldebildschirm` von `master`; jedes Paket auf `feature/anmeldebildschirm-<kürzel>` und per Merge zurück. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| V | Vertrag, Einstellungen, Widget-Hüllen | `Security/AccountService.cs`, Zeile 11 von `Graphics/LoginScreen.cs`, neu `Graphics/LoginSettings.cs`, `Graphics/LoginWidgets/*.cs`, `Tests/LoginNamesTests.cs`, `Tests/LoginSettingsTests.cs`; `ProjektZeh.Tests.csproj` (alle neuen Produktdateien dieses Plans, auch die von A) | – | – |
| A | Münze: Logik und Bild | neu `Runtime/CoinFlip.cs`, `Graphics/CoinPanel.cs`, `Tests/CoinFlipTests.cs` | V | B, C, W1–W5 |
| B | Ausschaltweg | `Shell/PowerShellCommands.cs`, `Kernel.cs`, `Runtime/InteractiveSession.cs`, `Tests/PowerShellCommandsTests.cs` | V | A, C, W1–W5 |
| C | Anmeldebild | `Graphics/LoginScreen.cs`, `Graphics/Desktop.cs`, `Tests/UserManagementTests.cs`, `Tests/DesktopScenario.cs`, Golden-Bilder | V | A, B, W1–W5 |
| W1 | Widget Uhr | `Graphics/LoginWidgets/ClockWidget.cs`, neu `Tests/ClockWidgetTests.cs` | V | alle |
| W2 | Widget Datum | `Graphics/LoginWidgets/DateWidget.cs`, neu `Tests/DateWidgetTests.cs` | V | alle |
| W3 | Widget Netzwerk | `Graphics/LoginWidgets/NetworkWidget.cs`, neu `Tests/NetworkWidgetTests.cs` | V | alle |
| W4 | Widget System | `Graphics/LoginWidgets/SystemWidget.cs`, neu `Tests/SystemWidgetTests.cs` | V | alle |
| W5 | Widget Begrüßung | `Graphics/LoginWidgets/GreetingWidget.cs`, neu `Tests/GreetingWidgetTests.cs` | V | alle |
| D | Münzwurf einbauen | `Graphics/LoginScreen.cs`, neu `Tests/CoinLoginTests.cs` | A, C | B, S, W1–W5 |
| S | Seite „Anmeldebildschirm“ in den Einstellungen | `Apps/Settings/SettingsApp.cs`, `Graphics/Desktop.cs` (nur `OpenSettings`), `Tests/DesktopSettingsTests.cs` | C | D, B, W1–W5 |
| E | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md` (Absätze Zeile 45 und 69) | Doku ab C, Gast nach allen | – |
| R | unabhängiges Review, dann PR | – | E | – |

Nach V können bis zu acht Pakete gleichzeitig laufen (A, B, C, W1–W5); danach D und S nebeneinander.

### V – Vertrag (klein, zuerst)

- `LoginNames`, `AllowsCoinLogin`, `CoinLogin` wie oben; die zwei neuen Felder am Record `DesktopSession`.
- Tests `LoginNamesTests`: `LoginNames_NotReady_IsEmpty`; `LoginNames_SortedWithoutIdsOrRoles` (Konten `zoe`, `Admin`, `bob` → `Admin`, `bob`, `zoe`); `CoinLogin_User_LogsInWithHome`; `CoinLogin_Administrator_Denied`; `CoinLogin_UnknownName_Denied`; `CoinLogin_AlreadyLoggedIn_Denied`.
- `LoginSettings`, `LoginPreferences`, `LoginWidget` mit `DrawColumn` und fünf leere Widgetklassen, damit W1–W5 nur ihre eigene Datei anfassen.
- Prüfen und im Paket belegen: `.zehos-login.conf` ist für Nicht-Administratoren über Dateien-App und Shell so wenig schreibbar wie `.zehos-commands.db`. Wenn nicht, den vorhandenen Schutz der reservierten Dateien um diesen Namen ergänzen.
- Tests `LoginSettingsTests`: `Parse_Empty_GivesDefaults` (dunkel, Hintergrund 0, Widgets `clock`, `date`); `SerializeParse_RoundTrips`; `Parse_UnknownAndDuplicateWidgets_Dropped` (`clock,foo,clock,system` → `clock`, `system`); `Parse_WallpaperOutOfRange_FallsBackToZero`; `Parse_GreetingLongerThan80_Truncated`; `Load_MissingFile_DefaultsAndOk`; `Apply_User_Denied_SettingsUnchanged`; `Apply_Administrator_SavesAndRaisesRevision`; `Load_AfterApply_ReturnsSavedValues`; `DrawColumn_StopsBeforeWidgetThatDoesNotFit`.
- Abnahme: Hosttests grün, kein bestehender Aufrufer geändert.

### A – Münze

- `CoinFlip`: `Choose` in einem anderen Zustand als `Choosing` liefert `InvalidArgument`. Wirft `fillRandom` eine `CryptographicException`, bleibt der Zustand `Choosing` und das Ergebnis trägt die Meldung; es wird dann nie ausgeschaltet.
- `CoinPanel`: Kreis über `UiPainter.RoundRect` mit `K` oder `Z`, darunter zwei `UiButton`. Keine neuen Zeichenfunktionen.
- Tests `CoinFlipTests`: `Choose_RightGuess_WinsAfterFlipTime` (Byte `0x00`, Tipp Kopf, bei 1499 ms `Flipping`, bei 1500 ms `Won`); `Choose_WrongGuess_Loses` (Byte `0x01`, Tipp Kopf → `Lost`); `Choose_UsesOnlyLowestBit` (Byte `0xFE` = Kopf); `Choose_RandomFails_StaysChoosing`; `Choose_Twice_Rejected`; `Face_AlternatesWhileFlipping_ThenShowsResult`; `Reset_ReturnsToChoosing`.

### B – Ausschaltweg

- `ShutdownNow` in `PowerShellCommands`; `Kernel.cs:466-468` behält die Instanz und reicht `() => power.ShutdownNow(verwerfende Ausgabe)` sowie `CosmosSaltSource.Fill` über `InteractiveSession` bis zu `new DesktopSession(...)` in Zeile 183.
- Recovery-, Installer- und Sicherheits-Recovery-Builds bekommen beides nicht (dort kein Münzwurf).
- Tests in `PowerShellCommandsTests`: `ShutdownNow_PreparesThenPowersOff`; `ShutdownNow_PreparationFails_DoesNotPowerOff`; `ShutdownNow_PowerActionReturns_RestoresAndFails`.
- Abnahme zusätzlich: `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/test-power-commands.ps1` und nativer Build.

### C – Anmeldebild

- `Desktop` hält bei vorhandener Sitzung ein `LoginPreferences(session.Accounts)` (öffentlich als `LoginPreferences`, für S) und lädt es im Konstruktor und in `SyncSession`.
- `Desktop.Render`, gesperrter Zweig: Hintergrund aus `LoginSettings` über `WallpaperImage.Create` in den vorhandenen Puffer und `surface.DrawPixels(wallpaper, ...)` statt der einfarbigen Fläche; der Puffer wird bei geänderter `Revision` und bei jedem Wechsel zwischen gesperrt und angemeldet neu gefüllt. Gesperrt gilt `UiPainter.SetTheme(Dark, Accent)` aus `LoginSettings`, nach der Anmeldung wieder das des Benutzers.
- `Desktop.Update` reicht `milliseconds` weiter, `Render` zusätzlich den `LoginWidgetContext` (Zeit aus `getUtcNow`, Netz aus dem vorhandenen `networkStatus`, Begrüßung aus den Einstellungen).
- Oben rechts ruft `LoginScreen` `LoginWidget.DrawColumn` mit `Settings.Widgets` auf (Rand 24 px). Mit den leeren Hüllen aus V bleibt die Spalte bis zum Merge der Widgets leer.
- Konten bereit: `UiList` unten links mit `LoginNames()`, in der Mitte Kreis mit Initiale (wie `Desktop.cs:922-925`, 96 px), Name, verdecktes Kennwortfeld. Vorausgewählt ist der zuletzt angemeldete Name dieser Laufzeit, sonst der erste. Pfeil hoch/runter und Klick wechseln den Benutzer; Tippen geht immer ins Kennwortfeld.
- Abschicken: `login.Reset(); login.Submit(ausgewählt); login.Submit(kennwort)`. `LoginFlow` bleibt unverändert.
- Die Liste wird im Konstruktor und in `Reset()` neu gelesen (`Reset` läuft bei jedem Identitätswechsel).
- Ersteinrichtung und „Konten gesperrt“ behalten Ablauf und Texte und stehen in derselben Karte ohne Benutzerliste.
- Bestehende Tests anpassen: `Desktop_LoginScreenGatesInputAndIdentityChangeClosesWindows`, `Desktop_LoginScreen_UsesSceneCacheForPointerMoves_AndRedrawsOnInputAndCompletion`, Anmeldehelfer in `DesktopScenario`, betroffene Golden-Bilder neu erzeugen und ansehen.
- Neue Tests: `LoginScreen_ListsUsersAndPreselectsFirst`; `LoginScreen_ArrowDownSelectsNextUser`; `LoginScreen_ClickOnUserSelectsIt`; `LoginScreen_WrongPassword_KeepsUserAndShowsMessage`; `LoginScreen_Setup_StillAsksNameAndTwoPasswords`; `LoginScreen_AfterLogout_PreselectsLastUser`; `LoginScreen_Small640x464_FitsWithoutOverlap`; `LoginScreen_UsesLoginWallpaper_NotUserWallpaper`; `LoginScreen_ThemeFollowsLoginSettings_ThenUserSettingsAfterLogin`.

### W1 bis W5 – Widgets

Jedes Widget füllt nur seine Datei, zeichnet auf eine Karte (`UiPainter.RoundFrame`, Radius 12) und hat eine eigene Testdatei, die auf eine `PixelSurface` zeichnet und Höhe sowie gezeichneten Text prüft.

| Paket | Id | Zeigt | Höhe 0, wenn | Tests |
| --- | --- | --- | --- | --- |
| W1 | `clock` | Uhrzeit `HH:mm`, doppelt so groß wie der Systemtext (Glyphen skaliert), Zeitumrechnung wie die Taskleiste | – | `Clock_ShowsHoursAndMinutes` (feste Zeit → `14:32`); `Clock_HeightIsTwoLinesPlusPadding` |
| W2 | `date` | Wochentag und Datum deutsch, `Dienstag, 8. Dezember 2026` | – | `Date_GermanWeekdayAndMonth`; `Date_FitsIn320Pixels_ForLongestMonthAndWeekday` |
| W3 | `network` | `Netz: <Adresse>`, `Netz: keine Verbindung`, `Netz: kein Adapter` | `Network == null` | `Network_Address`; `Network_NoLink`; `Network_NoAdapter`; `Network_Unknown_HeightZero` |
| W4 | `system` | `ZehOS <Version>` und Laufzeit `Läuft seit 0:12 h`; die Versionsquelle klärt das Paket (dieselbe wie die Systemangaben der Einstellungen), sonst nur die Laufzeit | – | `System_UptimeHoursAndMinutes` (725000 ms → `0:12`); `System_WithoutVersion_ShowsOnlyUptime` |
| W5 | `greeting` | Begrüßungstext des Administrators, bis zwei Zeilen über `UiTileGrid.Wrap` | Text leer | `Greeting_Empty_HeightZero`; `Greeting_LongText_WrapsToTwoLines` |

### S – Seite „Anmeldebildschirm“ in den Einstellungen

- Dritte Seite in `SettingsApp` (`pages.SetItems`, Zeile 46), nur für Administratoren in der Liste. `Desktop.OpenSettings` gibt `LoginPreferences` und die Sitzungsidentität mit.
- Bedienelemente wie auf „Personalisierung“: hell/dunkel, Akzentfarbe, vier Hintergründe (`WallpaperImage.BuiltInNames`), je Widget aus `LoginWidget.All` ein Schalter, „nach oben“ für die Reihenfolge, Textfeld für die Begrüßung (80 Zeichen). Jede Änderung ruft `LoginPreferences.Apply`; dessen Fehlermeldung steht in der Statuszeile.
- Tests in `DesktopSettingsTests`: `LoginPage_HiddenForNormalUser`; `LoginPage_Administrator_ChangesWallpaperAndSaves`; `LoginPage_ToggleWidget_UpdatesOrder`; `LoginPage_SaveFails_ShowsError`; `LoginPage_AfterLogout_LoginScreenShowsNewSettings`.

### D – Münzwurf einbauen

- Knopf „Münzwurf“ nur, wenn `session.Shutdown`, `session.FillRandom` gesetzt sind und `AllowsCoinLogin(ausgewählt)` gilt. Klick tauscht das Kennwortfeld gegen `CoinPanel`; Esc oder Benutzerwechsel geht zurück, solange nicht geworfen wurde.
- `Update` liefert während des Wurfs wahr (Bild je Durchlauf).
- Gewonnen: `Accounts.CoinLogin(Identity, ausgewählt)`; der Desktop entsperrt über den vorhandenen Generationswechsel.
- Verloren: ein Bild mit „Falsch. ZehOS wird ausgeschaltet.“, dann `session.Shutdown()`. Kehrt der Aufruf zurück, Meldung des Ergebnisses zeigen, `coin.Reset()`, zurück zum Kennwortfeld; die Anmeldung bleibt bedienbar.
- Tests `CoinLoginTests` (Desktop mit festem Zufall und zählendem `Shutdown`): `Coin_Hidden_WithoutShutdownOrRandom`; `Coin_Hidden_ForAdministrator`; `Coin_Win_LogsInWithoutPassword_NoShutdown`; `Coin_Lose_CallsShutdownOnce_StaysLocked`; `Coin_Lose_ShutdownFails_ShowsMessageAndAllowsPasswordLogin`; `Coin_RandomUnavailable_ShowsMessage_NoShutdown`; `Coin_Escape_ReturnsToPassword`.

### E – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`, Absatz ab Zeile 45: Benutzerauswahl statt Namenseingabe, Münzwurf mit seinen Folgen (E1 bis E3), Verhalten ohne Zufallsquelle. Absatz Zeile 69: Seite „Anmeldebildschirm“, die fünf Widgets, Datei `/data/.zehos-login.conf`.
- Gast mit einer **Kopie** des Datenimages: Start, Benutzer wählen, als Administrator Hintergrund und Widgets ändern und nach Abmelden sowie nach Neustart wiederfinden, als normaler Benutzer die Seite nicht sehen, falsches und richtiges Kennwort, Abmelden, Esc/F4 zur Textshell und zurück, Ersteinrichtung auf leerem Image, Münzwurf gewonnen, Münzwurf verloren (QEMU endet, Image danach sauber einbindbar).
- QEMU zuerst, dann VMware; Recovery-Build bauen und starten (Anzeigeänderung). Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Der Münzwurf steht nur am Desktop, nicht in der Textshell.
- Wer den Münzwurf gewinnt, hat die Rechte des Kontos, auch Lesezugriff auf dessen Dateien.
- Der Anmeldehintergrund ist einer der vier eingebauten; ein eigenes Bild müsste abgemeldet lesbar abgelegt werden und ist ein späteres Paket.
- Ohne eingebundenes `/data` gelten die Standardeinstellungen (Uhr und Datum, Hintergrund „Kanten“).
- Mehr Konten als in die Liste passen (höchstens 32) werden über das Rollen der `UiList` erreicht.
- Keine Versionsänderung im PR (`ProjektZeh.csproj:11-13`: die Version folgt den Merges).
