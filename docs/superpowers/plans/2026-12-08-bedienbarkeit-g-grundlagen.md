# Bedienbarkeit, Gruppe G: Grundlagen (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md). Stand 8. Dezember 2026. Alle Zeilenangaben beziehen sich auf
`origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031). Entwurf, nichts gebaut oder im Gast geprüft; ein unabhängiger Agent hat
den Plan gegen den Code gelesen, seine Befunde sind eingearbeitet.

## Ziel

Gemeinsame Bausteine und ein Fehler, die vor den Gruppen S, D und F erledigt sein müssen oder ihnen Arbeit sparen:
Rückfrage vor Abmelden und Energieaktion, wiederverwendbares Kontextmenü, Hintergrundauftrag für Fenster, Kontrollkästchen,
Bestätigungsdialog, scrollbarer Bereich, Markieren und Zwischenablage in Textfeldern, Umlaute in der Oberfläche.

Nicht im Umfang: Dropdown, Regler (kommt als AUD-5 `UiSlider`), Dateidialog (F10), Tooltip (D3), Sperren ohne Abmelden.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Abmelden | `LoginScreen.Logout()` ruft `Identity.Logout()`; danach schließt `Desktop.SyncSession` alle Fenster über `WindowManager.CloseAll()`, das `Application.Close()` ohne `RequestClose()` ruft. `CloseAll` hat zwei Aufrufer: `Desktop.cs:770` und `DisplayService.CloseWindows` (aus `InteractiveSession.SyncSession`, wenn der Wechsel in der Textshell geschieht) | `Graphics/LoginScreen.cs:254-258`, `Graphics/Desktop.cs:764-780`, `Graphics/WindowManager.cs:354-375`, `Graphics/DisplayService.cs:78`, `Runtime/InteractiveSession.cs:239` |
| Energie | `Desktop.RunPower` führt `reboot`/`shutdown` über eine neue Shell aus, ohne Fenster zu fragen | `Graphics/Desktop.cs:598-613` |
| Rückfrage vorhanden | `IApplication.RequestClose()` (Standard `true`); der Editor fragt bei ungespeichertem Entwurf (`IsDirty`); `WindowManager.RequestClose(Window)` holt das Fenster nach vorn, stellt es wieder her und wechselt die Arbeitsfläche | `Apps/IApplication.cs`, `Apps/TextEditor/TextEditorApp.cs:40,177-190`, `Graphics/WindowManager.cs:43-52` |
| `RequestClose` hat Nebenwirkungen | Bei nativen Programmen meldet es dem Programm das Schließen und liefert immer `true`; beim Editor merkt „Speichern“ ein Schließen nach dem Speichern vor. Als bloße Abfrage taugt es nicht | `Apps/Native/NativeWindowApp.cs:343-366`, `TextEditorApp.cs:174-184` |
| Esc | Esc erreicht eine App nur, solange sie `CapturesEscape` meldet; sonst führt es zur Textshell | `Graphics/Desktop.cs:276-287`, `Runtime/InteractiveSession.cs:75-77` |
| Kontextmenü | private Felder `popup`, `popupBounds`, `popupIndex` und `PopupRowHeight`, `PopupWidth`, `OpenPopup`, `ClosePopup`, `HandlePopup`, `RunPopup`, `RenderPopup` im Desktop; nur bei offenem Startmenü erreichbar. Das offene Popup verbraucht jedes Ereignis; Esc schließt es über `ClosePopup`. Kein Golden-Bild zeigt ein offenes Popup | `Graphics/Desktop.cs:46-48`, `:270`, `:282`, `:373-425`, `:488`, `:524-526`, `:952-975` |
| Hintergrundarbeit | `BackgroundTaskService.Start(name, Action<BackgroundTaskContext>, finished)`, 8 Plätze, 4 Worker ab Boot, Name höchstens 40 Zeichen; `FileJob` als Muster (Start, `Poll` auf der Schleife, `Cancel`, `Close`) ist an `FileService` gebunden und ruft ohne Dienst `done` schon in `Start` | `Scheduling/BackgroundTaskService.cs:31-71`, `Storage/FileJob.cs:19,41-44` |
| Kontrollkästchen | `SetupCheckBox` im Installer (zeichnet deaktiviert nichts); das Häkchen `SetupWizard.CheckMark` nutzt der Wizard auch selbst. Tests vergleichen den Typ `SetupCheckBox` | `Installer/SetupWizard.cs:703-745` (Klasse), `:650` (`CheckMark`), `:563,584,619` (Aufrufer); `ProjektZeh.Tests/GptInstallTests.cs:453-496`, `ProjektZeh.Tests/SetupWizardTests.cs:70,97` |
| Textfeld | `UiTextBox` kennt nur `SelectAll` (`selectedAll`, bei `readOnly` wirkungslos, gezeichnet mit `UiPainter.Muted`); kein Markieren, kein Kopieren/Einfügen. Der Cursor wandert an mehreren Stellen über `buffer.MoveTo` (Klick, Hoch/Runter im Umbruch). `UiPanel` behandelt Strg+A (Code 30) | `UI/UiTextBox.cs:39-45,63,75,96-110,131`, `UI/UiPanel.cs:57-61` |
| Weitere Nutzer von `TextBuffer` | `LineEditor` (Textshell, Terminal) und die Terminalsuche | `Input/LineEditor.cs:10`, `Apps/Terminal/TerminalWorkspaceApp.cs:42` |
| Vorhandene Tests dazu | `TextBuffer_MultilineEditingAndLimit_…`, `TextBox_SelectAllReplaceAndNumLockText_DoNotApplyNavigationTwice`, `TextBox_SelectionNavigationAndNestedClip_…` (erwartet nach Links und Tippen `"xalt"`) | `ProjektZeh.Tests/UiTests.cs:53,74,110` |
| Strg+Buchstabe | erzeugt kein `Text`-Ereignis und `IsTextKey = false`: `CosmosInputService` übersetzt mit `ctrl`, das deutsche Cosmos-Layout legt Buchstaben ohne Strg-Zeichen an (`'\0'`), `GermanKeyboard.Translate` reicht das durch, `InputService.ReportKey` veröffentlicht dann nur `KeyDown`. Gelesen in Cosmos 3.0.97 und `3.0.97-zehos.6-smp.17`; die angeheftete `smp.22` lag nicht lokal vor | `Input/CosmosInputService.cs:47-53`, `Input/InputService.cs:49-50`, Cosmos `KeyboardLayout.ConvertScanCode`, `DEStandardLayout` |
| Zwischenablage | `DesktopClipboard.Text` (nur Text, 64 KiB, threadsicher), wird bei Sitzungswechsel geleert | `Apps/DesktopClipboard.cs` |
| Scrollen | `UiPanel` reicht `PointerScroll` nur an das Steuerelement unter dem Zeiger; es zeichnet alle seine Steuerelemente selbst und prüft Klicks gegen deren `Bounds` ohne Versatz; Seiten haben eine feste Höhe | `UI/UiPanel.cs:63-95` |
| Zeichenfläche | `PixelSurface` kann füllen, Pixel und Text zeichnen und beschneiden, aber vorhandene Pixel weder lesen noch mischen | `Graphics/PixelSurface.cs` |
| Umlaute | Schrift kann `äöüÄÖÜß€§°²³µ`; Beschriftungen stehen trotzdem als `Uebernehmen`, `Aufloesung`, `Loeschen`. Zeichen über 255 werden zu `?` | `Graphics/GermanFont.cs:19-28`, `Graphics/LoginWidgets/DateWidget.cs:13`, `Apps/Settings/SettingsApp.cs:86-90` |
| Hosttests | `Input/**` (118), `UI/**` (129), `Apps/**` (130), `Shell/**` (44), `Security/**` (165) sind per Platzhalter eingebunden, `Installer/SetupWizard.cs` einzeln (168), Dateien unter `Graphics/` einzeln oder per Namensmuster | `ProjektZeh.Tests/ProjektZeh.Tests.csproj` |
| Golden-Bilder | erzeugen `DesktopE2ETests`, `SetupWizardTests`, `LoginScreenTests` (`anmeldebildschirm-*`), `DesktopSettingsTests` (`einstellungen-anmeldebildschirm`), `GoldenTests` | `ProjektZeh.Tests/` |
| Energiebefehle im Test | Die Shell des `DesktopScenario` hat nur Dateibefehle; ein zählender Energieweg braucht `new PowerShellCommands(prepare, reboot, shutdown)` | `ProjektZeh.Tests/DesktopScenario.cs:59-60`, `Shell/PowerShellCommands.cs:11` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| GE1 | Die Rückfrage läuft **vor** `Identity.Logout()` und vor dem Energiebefehl, nicht in `SyncSession` | Claude | In `SyncSession` ist die Sitzung schon weg; der Editor könnte nicht mehr speichern. |
| GE2 | Wege, die die Sitzung ohne den Desktop beenden, fragen nicht; sie sind dokumentierte Grenze (Tabelle unten) | Claude | Kein Eingriff in Shell und `AccountService`; Handbuch nennt die Grenze. |
| GE3 | Das Kontextmenü zeichnet der Desktop über allen Fenstern; Apps bekommen es nicht als eigenes Fenster | Claude | Ein Menü darf über den Fensterrand ragen. |
| GE4 | Markierung liegt im `TextBuffer` (ein Anker), nicht im `UiTextBox` | Claude | Suchen (F9) und Rückgängig (F8) bauen auf demselben Zustand auf. |
| GE5 | Maskierte Felder (`Masked`) kopieren und schneiden nicht aus | Claude | Kennwörter gelangen nicht in die Zwischenablage. |
| GE6 | Ob ein Fenster ungespeicherte Arbeit hat, fragt eine neue Eigenschaft ohne Nebenwirkung (`IApplication.HasUnsavedWork`), nicht `RequestClose()` | Claude, nach der Gegenprüfung | Ein abgebrochenes Abmelden beendet kein natives Programm. |
| GE7 | Schreibgeschützte Textfelder (Vorschau im Dateimanager) lassen sich markieren und kopieren | Claude | Bewusste Änderung: Strg+A wirkt dort künftig. |
| GE8 | Die Markierung behält die Farbe `UiPainter.Muted` | Claude | Kein Bild ändert sich durch G7. |
| GE9 | `UiCheckBox` zeichnet deaktiviert weiterhin nichts (Seiten blenden so ihre Steuerelemente aus); für „sichtbar, aber gesperrt“ gibt es `ReadOnly` | Claude | Installer unverändert. |

### Wege, die eine Sitzung beenden (zu GE1/GE2)

| Weg | Stelle | Verhalten nach G1 |
| --- | --- | --- |
| Startmenü „Abmelden“ | `Desktop.cs:156` → `login.Logout()` | fragt |
| Startmenü „Neu starten“, „Herunterfahren“ | `Desktop.RunPower` | fragt |
| Knopf „Abmelden“ der Seite Konto (#1032) | ruft denselben Weg | fragt, sobald S0 `Desktop.RequestLogout` an die Seite reicht; bis dahin wie heute |
| `logout` oder `login <Name>` in der Textshell | ändert die Desktopidentität; `InteractiveSession.SyncSession` → `DisplayService.CloseWindows` | fragt nicht; Grenze im Handbuch |
| `logout` in einem Terminalfenster | betrifft nur die Sitzung dieser Ansicht | betrifft den Desktop nicht |
| `reboot`, `shutdown` in einem Terminalfenster oder der Textshell | Shell | fragt nicht; Grenze im Handbuch |
| `user del <Name>` eines angemeldeten Kontos, Umbenennen (#1032) | `AccountService` meldet alle Sitzungen des Kontos ab | fragt nicht; #1032 warnt vor dem Umbenennen selbst |
| `AccountService.Lock()` (Kontendatei nicht lesbar oder nicht speicherbar) | meldet alle Sitzungen ab | fragt nicht; Entwürfe gehen verloren (Grenze) |
| Verlorener Münzwurf | niemand angemeldet | entfällt |

## Vertrag

Paket G0 legt diese Signaturen als leere Hüllen an; danach arbeiten die Pakete laut Tabelle nebeneinander.

```csharp
// Apps/IApplication.cs (G1)
/// <summary>true, solange das Schließen Arbeit des Benutzers verwerfen würde. Reine Abfrage ohne Nebenwirkung.</summary>
bool HasUnsavedWork => false;                      // TextEditorApp: IsDirty oder laufendes Speichern

// Graphics/WindowManager.cs (G1)
/// <summary>Sucht vom vordersten Fenster nach hinten das erste mit HasUnsavedWork und ruft dafür das vorhandene RequestClose(Window)
/// (holt nach vorn, stellt wieder her, wechselt die Arbeitsfläche, zeigt die Rückfrage der App); dann false.
/// Gibt es keines: true, und kein Fenster wird gefragt oder geschlossen.</summary>
public bool RequestCloseAll();

// Graphics/Desktop.cs (G1)
/// <summary>Abmelden mit Rückfrage; false, wenn ein Fenster ungespeicherte Arbeit hat (dann bleibt die Sitzung).</summary>
public bool RequestLogout();
// RunPower(command) ruft vor dem Befehl Windows.RequestCloseAll(); bei false schließt es das Startmenü und führt nichts aus.
// Keine Statusmeldung: Die Rückfrage des Fensters ist die Meldung.

// UI/UiPopupMenu.cs (G2)
internal sealed class UiPopupMenu(UiPainter painter)
{
    public bool IsOpen { get; }
    public UiRect Bounds { get; }
    /// <summary>Öffnet bei (x, y), in area hineingeschoben. Breite max(200, längste Beschriftung * GlyphWidth + 40), Zeile GlyphHeight + 20, Rand 4.</summary>
    public void Open((string Label, Action Run)[] items, int x, int y, UiRect area);
    /// <summary>Größe, die Open für diese Einträge verwendet (zum Ausrichten über einem Knopf).</summary>
    public (int Width, int Height) Measure((string Label, Action Run)[] items);
    public bool Close();                               // true, wenn es offen war
    /// <summary>Hoch/Runter wählt, Enter (ohne Wiederholung) führt aus, Linksklick auf eine Zeile führt aus, jeder andere Klick
    /// (auch ein Rechtsklick innerhalb) schließt, Esc schließt. Solange IsOpen gilt, liefert Handle für jedes Ereignis true
    /// (auch Text, PointerMove, KeyUp). Der Besitzer zeichnet nach Open, Close und Handle neu.</summary>
    public bool Handle(InputEvent value);
    public void Draw(PixelSurface surface);
}

// UI/UiJob.cs (G3)
/// <summary>Eine Hintergrundarbeit je Besitzer (Seite, Fenster). Ohne Dienst (Hosttests, Recovery) läuft alles synchron in Start.</summary>
internal sealed class UiJob(BackgroundTaskService? tasks, Func<int>? generation = null)
{
    public bool IsBusy { get; }
    public string Name { get; }                        // leer ohne laufende Arbeit
    public long Progress { get; }                      // zuletzt gemeldeter Wert aus BackgroundTaskContext.Report
    /// <summary>work läuft auf dem Worker; danach genau einmal done oder failed aus Poll. Ohne Dienst laufen work und der Rückruf
    /// schon in Start (wie FileJob). Fehler von Start: kein Rückruf. name höchstens 40 Zeichen (Grenze des Dienstes).
    /// Ausnahmen von work werden zu ResultErr.CreateFromException, Abbruch zu FileJob.Cancelled (dieselbe Instanz, keine zweite Meldung).</summary>
    public ResultErr Start<T>(string name, Func<BackgroundTaskContext, T> work, Action<T> done, Action<ResultErr> failed);
    public bool Poll();                                // true, wenn done oder failed lief; nach Close oder Generationswechsel verfällt das Ergebnis
    public void Cancel();
    public void Close();
}

// UI/UiCheckBox.cs (G4): SetupCheckBox umbenannt und verschoben, Häkchen als UiCheckBox.CheckMark
internal sealed class UiCheckBox(string label) : UiControl
{
    public string Label { get; set; }
    public bool Checked { get; set; }
    public Action? Changed { get; set; }               // neu: nach jedem Umschalten durch den Benutzer
    public bool ReadOnly { get; set; }                 // neu: sichtbar in UiPainter.Secondary, schaltet nicht um
    internal static void CheckMark(PixelSurface surface, int x, int y, int color);
}

// UI/UiConfirm.cs (G5)
/// <summary>Rückfrage als Karte über dem Fensterinhalt; solange IsOpen gilt, bekommt nur sie Eingaben.</summary>
internal sealed class UiConfirm(UiPainter painter)
{
    public bool IsOpen { get; }
    /// <summary>danger färbt den bestätigenden Knopf mit UiPainter.Danger. Fokus liegt anfangs auf „Abbrechen“.</summary>
    public void Ask(string title, string message, string confirmLabel, Action confirmed, bool danger = false);
    public void Cancel();
    public bool Handle(InputEvent value);              // Esc = Abbrechen, Tab wechselt, Enter löst den fokussierten Knopf aus
    /// <summary>Karte zentriert, Breite min(width - 32, max(420, 40 * GlyphWidth)), Höhe Text + 96; die Fläche dahinter deckend in UiPainter.Panel.</summary>
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active);
}
// Der Besitzer meldet CapturesEscape, solange IsOpen gilt; sonst führt Esc zur Textshell statt zum Abbrechen. F4 führt immer zur Textshell.

// UI/UiScrollView.cs (G6)
/// <summary>Verschiebt eine Gruppe von Steuerelementen senkrecht. Die Seite legt deren Bounds in Inhaltskoordinaten (ab 0) fest.</summary>
internal sealed class UiScrollView : UiControl
{
    public int ContentHeight { get; set; }
    public int Offset { get; }                         // 0 .. max(0, ContentHeight - Bounds.Height)
    public void ScrollTo(UiControl item);              // bringt item ganz ins Bild
    // Handle: PointerScroll 3 Zeilen je Raster.
    // DrawContent: Kinder mit y - Offset, auf Bounds beschnitten (PixelSurface-Clipping); Balken 10 px rechts wie UiTileGrid.Thumb.
}
// UI/UiPanel.cs (G6)
/// <summary>Das Kind nimmt an Tab und Fokus des Panels teil; Zeichnen und Zeiger laufen über die Ansicht
/// (Trefferprüfung mit Y + view.Offset - view.Bounds.Y, auch für das gefangene Steuerelement bei PointerMove/Up).
/// Panel.Draw zeichnet solche Kinder nicht selbst. Nach einem Fokuswechsel ruft das Panel view.ScrollTo(kind).</summary>
public void Add(UiControl item, UiScrollView view);

// Input/TextBuffer.cs (G7)
public int Anchor { get; }                             // gleich Cursor, wenn nichts markiert ist
public bool HasSelection { get; }
public (int Start, int Length) Selection { get; }
public string SelectedText { get; }
public void Select(int anchor, int cursor);            // geklemmt
public void ClearSelection();
// MoveTo(position) hebt die Markierung auf.
public bool DeleteSelection();                         // true, wenn etwas entfernt wurde
public bool Insert(string value);                      // ersetzt die Markierung; kürzt auf maximumLength; ohne Zeilenumbruch, wenn !multiline
// Handle(value, bool extend = false): mit extend bleibt Anchor stehen und Cursor wandert (Umschalt+Pfeil/Pos1/Ende).
// Ohne extend und mit Markierung: Links setzt den Cursor an Selection.Start, Rechts an Start + Length, Pos1/Ende wie bisher; danach
// keine Markierung. Text, Backspace, Entf und Enter ersetzen bzw. löschen die Markierung.
// Ohne Markierung und ohne extend verhält sich Handle exakt wie bisher (LineEditor, Terminalsuche). KeyDown mit IsTextKey ändert nichts.

// UI/UiTextBox.cs (G7)
public Func<long> GetMilliseconds { get; set; } = () => Environment.TickCount64;   // für den Doppelklick, wie UiList
public bool HasSelection { get; }
public string SelectedText { get; }
// SelectAll und Ziehen markieren auch bei readOnly (GE7); nur Ändern bleibt gesperrt.
// Umschalt+Hoch/Runter im mehrzeiligen Feld: buffer.Select(Anchor, ziel) (dieser Weg läuft nicht durch buffer.Handle).
public void Copy();                                    // DesktopClipboard.Text = SelectedText; nichts bei Masked oder ohne Markierung
public void Cut();                                     // Copy + DeleteSelection; nichts bei readOnly oder Masked
public void Paste();                                   // buffer.Insert(DesktopClipboard.Text); nichts bei readOnly
```

## Arbeitspakete

Ein gemeinsamer Story-Branch `feature/bedienbarkeit` von `master` für alle vier Gruppen (siehe Übersicht); jedes Paket auf
`feature/bedienbarkeit-g<nr>` und per Merge zurück. Stellen im Code nach Namen suchen: Die Zeilenangaben gelten für `b83ed2b6e` und verschieben sich mit jedem Merge. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| G0 | Vertrag: leere Hüllen | neu `UI/UiPopupMenu.cs`, `UI/UiJob.cs`, `UI/UiConfirm.cs`, `UI/UiScrollView.cs`; Signaturen in `Apps/IApplication.cs`, `Graphics/WindowManager.cs`, `Graphics/Desktop.cs`, `Input/TextBuffer.cs`, `UI/UiTextBox.cs`, `UI/UiPanel.cs` | – | – |
| G1 | Rückfrage vor Abmelden und Energieaktion | `Apps/IApplication.cs`, `Apps/TextEditor/TextEditorApp.cs` (`HasUnsavedWork`), `Graphics/WindowManager.cs`, `Graphics/Desktop.cs` (`RequestLogout`, `RunPower`, Zeile 156), `ProjektZeh.Tests/WindowManagerTests.cs`, `ProjektZeh.Tests/DesktopScenario.cs`, neu `ProjektZeh.Tests/DesktopCloseGuardTests.cs`, `docs/handbuch/BEDIENUNG.md` (Abschnitt Benutzer), `ProjektZeh.Tests/BedienbarkeitVertragTests.cs` | G0 | G3, G4, G5, G7 |
| G2 | `UiPopupMenu` herauslösen | `UI/UiPopupMenu.cs`, `Graphics/Desktop.cs` (Popup-Teile), neu `ProjektZeh.Tests/UiPopupMenuTests.cs`, `ProjektZeh.Tests/DesktopTests.cs` (Hash-Tests) | G1 (gleiche Datei) | G3–G7 |
| G3 | `UiJob` | `UI/UiJob.cs`, neu `ProjektZeh.Tests/UiJobTests.cs`, `ProjektZeh.Tests/BedienbarkeitVertragTests.cs` | G0 | alle |
| G4 | `UiCheckBox` | neu `UI/UiCheckBox.cs`, `Installer/SetupWizard.cs`, `ProjektZeh.Tests/GptInstallTests.cs`, `ProjektZeh.Tests/SetupWizardTests.cs`, neu `ProjektZeh.Tests/UiCheckBoxTests.cs` | G0 | alle |
| G5 | `UiConfirm` | `UI/UiConfirm.cs`, neu `ProjektZeh.Tests/UiConfirmTests.cs` | G0 | alle |
| G6 | `UiScrollView` | `UI/UiScrollView.cs`, `UI/UiPanel.cs`, neu `ProjektZeh.Tests/UiScrollViewTests.cs` | G7 (gleiche Datei `UiPanel.cs`) | G1–G5 |
| G7 | Markieren und Zwischenablage | `Input/TextBuffer.cs`, `UI/UiTextBox.cs`, `UI/UiPanel.cs`, `ProjektZeh.Tests/UiTests.cs`, `docs/handbuch/BEDIENUNG.md` (Abschnitt Dateibetrachter, Texteditor) | G0 | G1–G5 |
| G8 | Umlaute | alle Dateien mit sichtbaren Beschriftungen unter `Apps/`, `Graphics/`, `UI/`, `Installer/`; alle Golden-Bilder | **alle anderen Pakete dieser Gruppe und S0** | – (läuft allein) |
| GR | unabhängiges Review je PR | – | je Paket | – |

Nach G0 laufen G1, G3, G4, G5 und G7 gleichzeitig; G2 folgt auf G1, G6 auf G7. G8 läuft allein, wenn kein anderes Paket der Geschichte
offen ist, weil es fast jede Oberflächendatei und fast jedes Golden-Bild ändert.

Für die anderen Gruppen: F1 braucht nichts aus G. S0 braucht G3, G4 und G6. D0 braucht G1, G2 und S0. F0 braucht G2.

### G0 – Vertrag (klein, zuerst)

- Hüllen mit den Signaturen oben; Methoden ohne Wirkung (`RequestCloseAll` liefert `true`, `UiJob.Start` einen Fehler „nicht implementiert“, `UiPanel.Add(item, view)` wie `Add(item)`).
- Kein bestehender Aufrufer ändert sich. Abnahme: Hosttests grün.

### G1 – Rückfrage vor Abmelden und Energieaktion

- `IApplication.HasUnsavedWork` (Standard `false`); `TextEditorApp` liefert `IsDirty` oder ein laufendes Speichern.
- `WindowManager.RequestCloseAll()`: über `zOrder` vom vordersten Fenster nach hinten das erste mit `HasUnsavedWork` suchen und dafür `RequestClose(window)` (Zeilen 43-52) rufen, dann `false`. Andere Fenster werden nicht gefragt (GE6).
- `Desktop.RequestLogout()`: `CloseMenu()`, dann `if (!Windows.RequestCloseAll()) { sceneDirty = true; return false; }`, sonst `login!.Logout()`. G0 hat davor schon `if (login == null) return false;` eingefügt (Desktop ohne Anmeldung, etwa in Hosttests); G1 behält das und testet es nicht noch einmal. Der Menüeintrag „Abmelden“ (Zeile 156) ruft `RequestLogout()`.
- `Desktop.RunPower(command)`: zuerst `Windows.RequestCloseAll()`; bei `false` das Startmenü schließen (die Rückfrage des Fensters muss sichtbar sein) und nichts ausführen; keine Statusmeldung.
- Die Antworten des Editors bleiben wie sie sind: „Zurück“ bricht ab, „Verwerfen“ und „Speichern“ erlauben danach ein erneutes Abmelden. Kein automatisches Fortsetzen.
- `DesktopScenario` bekommt den optionalen Parameter `Func<ShellService>? createShell`, damit ein Test eine Shell mit zählenden Energiebefehlen einsetzen kann.
- Tests `WindowManagerTests`: `RequestCloseAll_NoUnsavedWork_ReturnsTrue_AsksNoWindow` (ersetzt `BedienbarkeitVertragTests.RequestCloseAll_NoUnsavedWork_ReturnsTrue_ClosesNothing` aus G0, der dabei entfällt); `RequestCloseAll_OneUnsaved_ActivatesItAndStops` (drei Fenster, das mittlere hat Arbeit → aktiv, bei den anderen wird `RequestClose` nie gerufen); `RequestCloseAll_UnsavedOnOtherWorkspace_SwitchesWorkspace`; `RequestCloseAll_MinimizedUnsaved_IsRestored`; `RequestCloseAll_NativeInFront_DirtyEditorBehind_NativeNotClosed`.
- Tests `DesktopCloseGuardTests` (mit `DesktopScenario(withLogin: true)`): `Logout_WithDirtyEditor_StaysLoggedIn_ShowsEditorPrompt`; `Logout_AfterDiscard_LogsOut`; `Logout_WithoutDirtyWindows_LogsOutAsBefore`; `Shutdown_WithDirtyEditor_DoesNotRunPowerCommand` (zählender Energie-Delegat bleibt 0); `Reboot_WithoutDirtyWindows_RunsPowerCommandOnce`.
- Handbuch: Absatz zu „Abmelden“ ergänzen; Grenzen aus der Tabelle oben nennen.
- Abnahme zusätzlich: `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/test-power-commands.ps1` als Regressionsprüfung (es nutzt die Textshell und prüft den neuen Weg nicht). Den neuen Weg belegt der Gastschritt: Editor mit Entwurf, Abmelden und Herunterfahren über das Startmenü, je einmal mit „Zurück“ und mit „Verwerfen“; dazu ein natives Programm vor dem Editor, das beim abgebrochenen Abmelden weiterläuft.

### G2 – `UiPopupMenu` herauslösen

- Zuerst, vor dem Umbau: zwei Hash-Tests in `DesktopTests` (`scenario.Hash()` mit offenem Ein/Aus-Popup und mit offenem Kachelmenü); ihre Werte müssen nach dem Umbau gleich sein.
- Logik aus `Desktop.cs:373-425` (`PopupRowHeight` bis `RunPopup`) und `:964-975` in die Klasse verschieben; `OpenTileMenu` und `OpenPowerMenu` (`:359-371`) bleiben im Desktop und richten sich über `Measure` aus. Umzustellen sind die Stellen `:46-48, 270, 282, 382-425, 488, 526, 952, 961, 964-975`. Der Desktop setzt nach `Open`, `Close` und `Handle` selbst `sceneDirty = true`.
- Der Schatten (`0xff0c0f14`, Versatz 3/6), Radius 10 und die Auswahlfarbe bleiben pixelgleich.
- Die Bindung an das offene Startmenü (`Desktop.cs:524-526`) bleibt in diesem Paket; D4 löst sie.
- Tests `UiPopupMenuTests`: `Open_ClampsIntoArea`; `Down_WrapsToFirst`; `Enter_RunsSelected_AndCloses`; `EnterRepeat_DoesNothing`; `ClickOnRow_RunsThatRow`; `ClickOnTopPadding_RunsNothing` (die 4 px über der ersten Zeile); `ClickOutside_Closes`; `RightClickInside_Closes`; `Escape_Closes`; `WhileOpen_ConsumesTextAndPointerMove`; `Measure_EqualsBoundsAfterOpen`; `Width_FollowsLongestLabel` (`"Vom Desktop entfernen"` bei 8 px → 208).
- Abnahme: die beiden Popup-Hashes vor und nach dem Umbau gleich; Golden `menue-*` bitgleich (sie zeigen kein Popup und sichern nur das Menü); bestehende Startmenü- und Ein/Aus-Tests unverändert grün.

### G3 – `UiJob`

- Aufbau wie `FileJob` ohne `FileService`: `Volatile.Write`/`Read` eines `Action? finished`; `Poll` liefert auf der Schleife aus. Abbruch liefert `FileJob.Cancelled`.
- `generation` (Standard: keine Prüfung) verwirft Ergebnisse nach einem Kontowechsel, wie `FileJob.CurrentGeneration`.
- `BackgroundTaskService.Start` kann ablehnen (alle Plätze belegt, Name zu lang): `Start` gibt den Fehler zurück, der Besitzer zeigt ihn an.
- Tests `UiJobTests`: `Start_WithoutService_RunsSynchronously_DoneInsideStart`; `Start_WhileBusy_Fails_NoCallback`; `Poll_DeliversResultOnLoopThread` (mit echtem `BackgroundTaskService` wie `FileJobTests`); `Work_Throws_BecomesFailureResult`; `Cancel_DeliversFileJobCancelled`; `Close_DiscardsResult`; `GenerationChanged_DiscardsResult`; `Report_UpdatesProgress`; `ServiceFull_StartReturnsError`; `Name_LongerThan40_StartReturnsError`. Dabei entfällt `BedienbarkeitVertragTests.UiJob_Huelle_StartFails_WithoutCallback` aus G0, der das Gegenteil (Start schlägt fehl) prüft.

### G4 – `UiCheckBox`

- Klasse und `CheckMark` verschieben und umbenennen; `SetupWizard` verwendet `UiCheckBox` und ruft an den Stellen `:563, 584, 619` `UiCheckBox.CheckMark`. Die Typvergleiche in `GptInstallTests` und `SetupWizardTests` mitziehen. Neu nur `Changed` und `ReadOnly`.
- Abnahme: alle `setup-*`-Golden-Bilder bitgleich; `SetupWizardTests` und `GptInstallTests` grün.
- Tests `UiCheckBoxTests`: `Click_Toggles_AndRaisesChanged`; `Space_Toggles`; `SpaceRepeat_DoesNotToggle`; `PressInside_ReleaseOutside_DoesNotToggle`; `Disabled_DrawsNothing`; `ReadOnly_DrawsDimmed_DoesNotToggle`.

### G5 – `UiConfirm`

- Zwei `UiButton` („Abbrechen“ und `confirmLabel`) in einem eigenen `UiPanel`; Text über `UiPainter.Paragraph`, Karte über `UiPainter.RoundFrame` (Radius 12); die Fläche dahinter deckend in `UiPainter.Panel` (wie die Rückfrage des Editors, `TextEditorApp.cs:200-205`; `PixelSurface` kann nicht abdunkeln).
- Der Besitzer ruft in `Handle` zuerst `confirm.Handle(value)` und hört bei `true` auf; in `Draw` zuletzt `confirm.Draw(...)`; er meldet `CapturesEscape`, solange die Rückfrage offen ist.
- Tests `UiConfirmTests`: `Ask_FocusesCancel`; `Enter_OnCancel_ClosesWithoutCallback`; `Tab_Enter_Confirms_Once`; `Escape_Cancels`; `WhileOpen_ConsumesAllInput`; `Closed_ConsumesNothing`; `LongMessage_WrapsInsideCard` (120 Zeichen bei 8 px Glyphenbreite, Karte 420 breit); `LargeFont_CardIs640Wide` (16 px); `NarrowWindow_CardShrinksToWidthMinus32`; `Owner_CapturesEscapeWhileOpen_EscapeCancelsViaDesktop` (Testbesitzer in einem Fenster, Esc über `Desktop.HandleEscape`).

### G6 – `UiScrollView`

- Kinder behalten ihre `Bounds` in Inhaltskoordinaten; die Ansicht zeichnet sie mit Versatz und beschnitten.
- Fokus und Tab bleiben beim `UiPanel` des Besitzers: Der Besitzer fügt Kinder mit `panel.Add(item, view)` hinzu. Das Panel zeichnet sie nicht selbst und prüft Zeiger für sie über die Ansicht (verschobene Koordinaten, auch beim Ziehen); nach einem Fokuswechsel ruft es `view.ScrollTo(item)`.
- Kinder außerhalb des sichtbaren Bereichs bekommen keine Klicks.
- Tests `UiScrollViewTests`: `Scroll_ClampsAtEnds`; `ContentFits_NoScrollbar_OffsetStaysZero`; `Click_HitsChildAtScrolledPosition`; `Click_OnHiddenChild_Ignored`; `ScrollTo_BringsChildIntoView`; `Draw_ClipsChildrenToBounds` (Pixel oberhalb und unterhalb der Ansicht bleiben unverändert); `Panel_DoesNotDrawScrolledChildTwice`; `Panel_Tab_IntoHiddenChild_ScrollsItIntoView`; `Panel_DragInsideScrolledTextBox_UsesShiftedCoordinates`; `Panel_Add_WithoutView_AsBefore`.

### G7 – Markieren und Zwischenablage in Textfeldern

- `TextBuffer`: Anker und Operationen wie im Vertrag. `SetText` setzt `Anchor = Cursor`.
- `UiTextBox`: `selectedAll` entfällt zugunsten von `buffer.Select(0, Length)`; das bisherige Verhalten (Tippen ersetzt alles, Links/Pos1 an den Anfang, Rechts/Ende ans Ende) folgt aus der allgemeinen Markierung. Die drei vorhandenen Tests in `UiTests.cs` (Zeilen 53, 74, 110) bleiben unverändert grün, ebenso alle `LineEditor`-Tests.
- `UiTextBox` merkt sich Umschalt (`LeftShift`/`RightShift` aus `KeyDown`/`KeyUp`, zurückgesetzt bei `Reset`) und gibt `extend` an `buffer.Handle`. Ziehen mit gedrückter linker Taste (`PointerDown` setzt Anker und Cursor, `PointerMove` nur den Cursor); Doppelklick markiert das Wort (450 ms, wie `UiList`, Zeit aus `GetMilliseconds`).
- Markierung zeichnen: Rechteck `UiPainter.Muted` je Zeile hinter dem Text (GE8).
- `UiPanel` (Zeile 57): neben Code 30 (Strg+A) die Codes 46 (C), 45 (X), 47 (V) an `box.Copy()`, `box.Cut()`, `box.Paste()`.
- Einfügen in einzeilige Felder ersetzt Zeilenumbrüche durch Leerzeichen (wie das Terminal).
- Im Gast nur bestätigen, dass Strg+C/X/V/A kein Zeichen einfügen (im Code belegt, siehe Befund).
- Handbuch: den Satz zu Strg+A (`BEDIENUNG.md:130`) um Markieren und Strg+C/X/V ergänzen.
- Tests in `UiTests.cs`, Puffer: `ShiftRight_ExtendsSelection`; `Right_WithoutShift_ClearsSelection`; `Type_ReplacesSelection`; `Backspace_DeletesSelectionOnly`; `Insert_ReplacesSelection_TruncatesAtMaximum` (Grenze 10, Inhalt 8, 5 einfügen → 10); `Insert_SingleLine_DropsLineBreaks`; `Select_ClampsToLength`; `SetText_ClearsSelection`; `MoveTo_ClearsSelection`; `Left_WithSelection_GoesToSelectionStart`; `Right_WithSelection_GoesToSelectionEnd`; `KeyDownWithIsTextKey_ChangesNothing`.
- Tests in `UiTests.cs`, Textfeld: `CtrlA_ThenType_ReplacesAll` (bisheriges Verhalten); `CtrlC_KeyDownWithoutText_CopiesOnly` (`KeyDown(46, IsTextKey: false)`, kein `Text`-Ereignis); `ShiftDown_InWrappedText_ExtendsSelection`; `ReadOnly_CtrlA_SelectsAll`; `Drag_SelectsRange`; `DoubleClick_SelectsWord`; `Copy_PutsSelectionIntoClipboard`; `Cut_RemovesAndCopies`; `Paste_InsertsAtCursor`; `Masked_CopyAndCut_LeaveClipboardUntouched`; `ReadOnly_CutAndPaste_DoNothing_CopyWorks`; `Paste_LongerThanMaximum_Truncates`.
- Abnahme: alle Golden-Bilder bitgleich; `DesktopE2ETests` grün.

### G8 – Umlaute in der Oberfläche

- Nur sichtbare Beschriftungen und Meldungen der Oberfläche (`UiButton`-Texte, `painter.Text`/`Paragraph`, Statuszeilen). Nicht: Kommentare, Protokolltexte, Shell-Ausgaben, Fehlermeldungen aus Diensten (`ResultErr`), Dateinamen.
- Zeichen außerhalb der Schrift (`–`, `„`, `“`, `…`) nicht einführen; `...` und `"` bleiben.
- Layouts, die mit Textlängen rechnen, anpassen (`SettingsApp.cs:408`: `"Uebernehmen".Length`).
- Vorgehen: `git grep -nE '"[^"]*(ae|oe|ue|Ae|Oe|Ue)[^"]*"' -- ProjektZeh/Apps ProjektZeh/Graphics ProjektZeh/UI ProjektZeh/Installer`, jede Fundstelle einzeln beurteilen (kein blindes Ersetzen: `neue`, `aktuell`, `Feuer`). `ss` getrennt suchen und nur nach Wörterbuch zu `ß` machen (`Schliessen`, `Groesse` ja; `muss`, `Klasse` nein).
- Tests, die Beschriftungen vergleichen, mitziehen. Alle betroffenen Golden-Bilder neu erzeugen und einzeln ansehen (`ZEHOS_UPDATE_GOLDEN=1`, getrennt für `DesktopE2ETests`, `SetupWizardTests`, `LoginScreenTests`, `DesktopSettingsTests` und `GoldenTests`).
- Abnahme: Hosttests grün; nativer Build; im Gast Desktop, Einstellungen, Dateimanager, Editor und Recovery-Setup kurz ansehen (Umlaute lesbar in beiden Schriftgrößen).
- Eigener PR, damit die Bildänderungen prüfbar bleiben.

## Grenzen

- `logout`/`login` in der Textshell, `reboot` und `shutdown` aus einer Shell sowie `AccountService.Lock()` schließen Fenster weiterhin ohne Rückfrage (GE2).
- Kein Verlauf der Zwischenablage, nur Text.
- `UiScrollView` scrollt nur senkrecht.
- Strg+Buchstabe ohne Textzeichen ist im Code für Cosmos 3.0.97 und `zehos.6-smp.17` belegt; die angeheftete `smp.22` und der Gast sind ungeprüft.
