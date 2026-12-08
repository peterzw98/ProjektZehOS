# Bedienbarkeit, Gruppe G: Grundlagen (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md). Stand 8. Dezember 2026. Alle Zeilenangaben beziehen sich auf
`origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031). Entwurf, nichts gebaut oder im Gast geprüft.

## Ziel

Gemeinsame Bausteine und ein Fehler, die vor den Gruppen S, D und F erledigt sein müssen oder ihnen Arbeit sparen:
Rückfrage vor Abmelden und Energieaktion, wiederverwendbares Kontextmenü, Hintergrundauftrag für Fenster, Kontrollkästchen,
Bestätigungsdialog, scrollbarer Bereich, Markieren und Zwischenablage in Textfeldern, Umlaute in der Oberfläche.

Nicht im Umfang: Dropdown, Regler (kommt als AUD-5 `UiSlider`), Dateidialog (F10), Tooltip (D3), Sperren ohne Abmelden.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Abmelden | `LoginScreen.Logout()` ruft `Identity.Logout()`; danach schließt `Desktop.SyncSession` alle Fenster über `WindowManager.CloseAll()`, das `Application.Close()` ohne `RequestClose()` ruft | `Graphics/LoginScreen.cs:254-258`, `Graphics/Desktop.cs:764-780`, `Graphics/WindowManager.cs:354-375` |
| Energie | `Desktop.RunPower` führt `reboot`/`shutdown` über eine neue Shell aus, ohne Fenster zu fragen | `Graphics/Desktop.cs:598-613` |
| Rückfrage vorhanden | `IApplication.RequestClose()` (Standard `true`); der Editor fragt bei ungespeichertem Entwurf; `WindowManager.RequestClose(Window)` holt das Fenster nach vorn | `Apps/IApplication.cs`, `Apps/TextEditor/TextEditorApp.cs:177`, `Graphics/WindowManager.cs:43-52` |
| Kontextmenü | private Felder `popup`, `popupBounds`, `popupIndex` und `OpenPopup`, `ClosePopup`, `HandlePopup`, `RunPopup`, `RenderPopup`, `PopupWidth`, `PopupRowHeight` im Desktop; nur bei offenem Startmenü erreichbar | `Graphics/Desktop.cs:45-48`, `:366-426`, `:529`, `:964-975` |
| Hintergrundarbeit | `BackgroundTaskService.Start(name, Action<BackgroundTaskContext>, finished)`, 8 Plätze, 4 Worker ab Boot; `FileJob` als Muster (Start, `Poll` auf der Schleife, `Cancel`, `Close`) ist an `FileService` gebunden | `Scheduling/BackgroundTaskService.cs:31-69`, `Storage/FileJob.cs` |
| Kontrollkästchen | `SetupCheckBox` im Installer, mit `SetupWizard.CheckMark` | `Installer/SetupWizard.cs:703-745` |
| Textfeld | `UiTextBox` kennt nur `SelectAll` (`selectedAll`); kein Markieren, kein Kopieren/Einfügen. `UiPanel` behandelt Strg+A (Code 30) | `UI/UiTextBox.cs:39-45,96-110`, `UI/UiPanel.cs:57-61` |
| Strg+Buchstabe | Das Terminal wertet `down && control && !value.IsTextKey` aus; mit Strg entsteht also kein Textzeichen | `Apps/Terminal/TerminalWorkspaceApp.cs:280` |
| Zwischenablage | `DesktopClipboard.Text` (nur Text, 64 KiB, threadsicher), wird bei Sitzungswechsel geleert | `Apps/DesktopClipboard.cs` |
| Scrollen | `UiPanel` reicht `PointerScroll` nur an das Steuerelement unter dem Zeiger; Seiten haben eine feste Höhe | `UI/UiPanel.cs:63-68` |
| Umlaute | Schrift kann `äöüÄÖÜß€§°²³µ`; Beschriftungen stehen trotzdem als `Uebernehmen`, `Aufloesung`, `Loeschen`. Zeichen über 255 werden zu `?` | `Graphics/GermanFont.cs:19-28`, `Graphics/LoginWidgets/DateWidget.cs:13`, `Apps/Settings/SettingsApp.cs:86-90` |
| Hosttests | `UI/**`, `Apps/**`, `Input/**`, `Shell/**`, `Security/**` sind per Platzhalter eingebunden; Dateien unter `Graphics/` einzeln | `ProjektZeh.Tests/ProjektZeh.Tests.csproj:118-139` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| GE1 | Die Rückfrage läuft **vor** `Identity.Logout()` und vor dem Energiebefehl, nicht in `SyncSession` | Claude | In `SyncSession` ist die Sitzung schon weg; der Editor könnte nicht mehr speichern. |
| GE2 | Wege, die die Sitzung ohne den Desktop beenden, fragen nicht; sie sind dokumentierte Grenze (Tabelle unten) | Claude | Kein Eingriff in Shell und `AccountService`; Handbuch nennt die Grenze. |
| GE3 | Das Kontextmenü zeichnet der Desktop über allen Fenstern; Apps bekommen es nicht als eigenes Fenster | Claude | Ein Menü darf über den Fensterrand ragen. |
| GE4 | Markierung liegt im `TextBuffer` (ein Anker), nicht im `UiTextBox` | Claude | Suchen (F9) und Rückgängig (F8) bauen auf demselben Zustand auf. |
| GE5 | Maskierte Felder (`Masked`) kopieren und schneiden nicht aus | Claude | Kennwörter gelangen nicht in die Zwischenablage. |

### Wege, die eine Sitzung beenden (zu GE1/GE2)

| Weg | Stelle | Verhalten nach G1 |
| --- | --- | --- |
| Startmenü „Abmelden“ | `Desktop.cs:156` → `login.Logout()` | fragt |
| Startmenü „Neu starten“, „Herunterfahren“ | `Desktop.RunPower` | fragt |
| Knopf „Abmelden“ der Seite Konto (#1032) | ruft denselben Weg | fragt (über `Desktop.RequestLogout`) |
| `logout`, `reboot`, `shutdown` in einem Terminalfenster oder der Textshell | Shell | fragt nicht; Grenze im Handbuch |
| `user del <Name>` eines angemeldeten Kontos, Umbenennen (#1032) | `AccountService` meldet alle Sitzungen des Kontos ab | fragt nicht; #1032 warnt vor dem Umbenennen selbst |
| Verlorener Münzwurf | niemand angemeldet | entfällt |

## Vertrag

Paket G0 legt diese Signaturen als leere Hüllen an; danach arbeiten G1 bis G7 nebeneinander.

```csharp
// Graphics/WindowManager.cs (G1)
/// <summary>Fragt alle Fenster in Z-Reihenfolge von vorn nach hinten. Das erste, das ablehnt, wird wie bei RequestClose(Window)
/// nach vorn geholt; dann false und kein weiteres Fenster wird gefragt. Schließt selbst nichts.</summary>
public bool RequestCloseAll();

// Graphics/Desktop.cs (G1)
/// <summary>Abmelden mit Rückfrage; false, wenn ein Fenster ablehnt (dann bleibt die Sitzung).</summary>
public bool RequestLogout();
// RunPower(command) ruft vor dem Befehl Windows.RequestCloseAll(); bei false: SetMenuStatus("Ungespeicherte Aenderungen: zuerst speichern oder verwerfen.").

// UI/UiPopupMenu.cs (G2)
internal sealed class UiPopupMenu(UiPainter painter)
{
    public bool IsOpen { get; }
    public UiRect Bounds { get; }
    /// <summary>Öffnet bei (x, y), in area hineingeschoben. Breite max(200, längste Beschriftung * GlyphWidth + 40), Zeile GlyphHeight + 20, Rand 4.</summary>
    public void Open((string Label, Action Run)[] items, int x, int y, UiRect area);
    public bool Close();                               // true, wenn es offen war
    /// <summary>Hoch/Runter wählt, Enter (ohne Wiederholung) führt aus, Linksklick auf eine Zeile führt aus, jeder andere Klick schließt.
    /// Liefert true, wenn das Ereignis verbraucht ist.</summary>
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
    /// <summary>work läuft auf dem Worker; danach genau einmal done oder failed aus Poll (wie FileJob). Fehler von Start: kein Rückruf.
    /// Ausnahmen von work werden zu ResultErr.CreateFromException, Abbruch zu UiJob.Cancelled.</summary>
    public ResultErr Start<T>(string name, Func<BackgroundTaskContext, T> work, Action<T> done, Action<ResultErr> failed);
    public bool Poll();                                // true, wenn done oder failed lief; nach Close oder Generationswechsel verfällt das Ergebnis
    public void Cancel();
    public void Close();
    internal static readonly ResultErr Cancelled;      // Meldung „Abgebrochen.“
}

// UI/UiCheckBox.cs (G4): SetupCheckBox unverändert umbenannt und verschoben, Häkchen als UiCheckBox.CheckMark
internal sealed class UiCheckBox(string label) : UiControl
{
    public string Label { get; set; }
    public bool Checked { get; set; }
    public Action? Changed { get; set; }               // neu: nach jedem Umschalten durch den Benutzer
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
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active);   // Karte 420 x (Text + 96), zentriert
}

// UI/UiScrollView.cs (G6)
/// <summary>Verschiebt eine Gruppe von Steuerelementen senkrecht. Die Seite legt Bounds in Inhaltskoordinaten (ab 0) fest.</summary>
internal sealed class UiScrollView : UiControl
{
    public int ContentHeight { get; set; }
    public int Offset { get; }                         // 0 .. max(0, ContentHeight - Bounds.Height)
    public void Add(UiControl item);
    public void ScrollTo(UiControl item);              // bringt item ganz ins Bild (bei Fokuswechsel per Tab)
    // Handle: PointerScroll 3 Zeilen je Raster; Zeigerereignisse um Offset verschoben an das Kind unter dem Zeiger; Tasten an das fokussierte Kind.
    // DrawContent: Kinder mit y - Offset, auf Bounds beschnitten (PixelSurface-Clipping); Balken 10 px rechts wie UiTileGrid.Thumb.
}

// Input/TextBuffer.cs (G7)
public int Anchor { get; }                             // gleich Cursor, wenn nichts markiert ist
public bool HasSelection { get; }
public (int Start, int Length) Selection { get; }
public string SelectedText { get; }
public void Select(int anchor, int cursor);            // geklemmt
public void ClearSelection();
public bool DeleteSelection();                         // true, wenn etwas entfernt wurde
public bool Insert(string value);                      // ersetzt die Markierung; kürzt auf maximumLength; ohne Zeilenumbruch, wenn !multiline
// Handle(value, bool extend = false): mit extend bleiben Anchor stehen und Cursor wandert (Umschalt+Pfeil/Pos1/Ende);
// ohne extend heben Bewegungen die Markierung auf; Text, Backspace, Entf und Enter ersetzen bzw. löschen die Markierung.

// UI/UiTextBox.cs (G7)
public bool HasSelection { get; }
public string SelectedText { get; }
public void Copy();                                    // DesktopClipboard.Text = SelectedText; nichts bei Masked oder ohne Markierung
public void Cut();                                     // Copy + DeleteSelection; nichts bei readOnly oder Masked
public void Paste();                                   // buffer.Insert(DesktopClipboard.Text); nichts bei readOnly
```

## Arbeitspakete

Story-Branch `feature/bedienbarkeit-g` von `feature/anmeldebildschirm` (nach dessen Merge von `master`); jedes Paket auf
`feature/bedienbarkeit-g-<nr>` und per Merge zurück. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| G0 | Vertrag: leere Hüllen | neu `UI/UiPopupMenu.cs`, `UI/UiJob.cs`, `UI/UiConfirm.cs`, `UI/UiScrollView.cs`; Signaturen in `Graphics/WindowManager.cs`, `Graphics/Desktop.cs`, `Input/TextBuffer.cs`, `UI/UiTextBox.cs` | – | – |
| G1 | Rückfrage vor Abmelden und Energieaktion | `Graphics/WindowManager.cs`, `Graphics/Desktop.cs` (`RequestLogout`, `RunPower`, Zeile 156), `Tests/WindowManagerTests.cs`, neu `Tests/DesktopCloseGuardTests.cs`, `docs/handbuch/BEDIENUNG.md` | G0 | G3–G7 |
| G2 | `UiPopupMenu` herauslösen | `UI/UiPopupMenu.cs`, `Graphics/Desktop.cs` (Popup-Teile), neu `Tests/UiPopupMenuTests.cs` | G1 (gleiche Datei) | G3–G7 |
| G3 | `UiJob` | `UI/UiJob.cs`, neu `Tests/UiJobTests.cs` | G0 | alle |
| G4 | `UiCheckBox` | neu `UI/UiCheckBox.cs`, `Installer/SetupWizard.cs`, Tests des Installers, die `SetupCheckBox` nennen | G0 | alle |
| G5 | `UiConfirm` | `UI/UiConfirm.cs`, neu `Tests/UiConfirmTests.cs` | G0 | alle |
| G6 | `UiScrollView` | `UI/UiScrollView.cs`, neu `Tests/UiScrollViewTests.cs` | G0 | alle |
| G7 | Markieren und Zwischenablage | `Input/TextBuffer.cs`, `UI/UiTextBox.cs`, `UI/UiPanel.cs`, `Tests/TextBufferTests.cs`, `Tests/UiTextBoxTests.cs` (anlegen, falls es sie nicht gibt) | G0 | G1–G6 |
| G8 | Umlaute | alle Dateien mit sichtbaren Beschriftungen unter `Apps/`, `Graphics/`, `UI/`, `Installer/`; alle Golden-Bilder | **alle anderen Pakete dieser Gruppe und S0** | – (läuft allein) |
| GR | unabhängiges Review je PR | – | je Paket | – |

Nach G0 laufen G1, G3, G4, G5, G6 und G7 gleichzeitig; G2 folgt auf G1. G8 läuft allein, wenn kein anderes Paket der Geschichte offen ist,
weil es fast jede Oberflächendatei und fast jedes Golden-Bild ändert.

Für die anderen Gruppen: D1, D2, D6, F1, F2 und F13 brauchen nichts aus G. S0 braucht G3, G4 und G6. D4 braucht G2.

### G0 – Vertrag (klein, zuerst)

- Hüllen mit den Signaturen oben; Methoden ohne Wirkung (`RequestCloseAll` liefert `true`, `UiJob.Start` einen Fehler „nicht implementiert“).
- Kein bestehender Aufrufer ändert sich. Abnahme: Hosttests grün.

### G1 – Rückfrage vor Abmelden und Energieaktion

- `WindowManager.RequestCloseAll()`: über `zOrder` von vorn nach hinten, je Fenster `Application.RequestClose()`; bei `false`
  `Reset()`, `IsMinimized = false`, `Activate(window)`, `CurrentWorkspace = window.Workspace`, dann `false`.
- `Desktop.RequestLogout()`: `CloseMenu()`, dann `if (!Windows.RequestCloseAll()) { sceneDirty = true; return false; }`, sonst `login!.Logout()`.
  Der Menüeintrag „Abmelden“ (Zeile 156) ruft `RequestLogout()`.
- `Desktop.RunPower(command)`: zuerst `Windows.RequestCloseAll()`; bei `false` das Startmenü schließen (die Rückfrage des Fensters muss sichtbar sein) und nichts ausführen.
- Die Antworten des Editors bleiben wie sie sind: „Zurück“ bricht ab, „Verwerfen“ und „Speichern“ erlauben danach ein erneutes Abmelden. Kein automatisches Fortsetzen.
- Tests `WindowManagerTests`: `RequestCloseAll_AllAgree_ReturnsTrue_ClosesNothing`; `RequestCloseAll_OneRefuses_ActivatesItAndStops` (drei Fenster, das mittlere lehnt ab → aktiv, das hintere nie gefragt); `RequestCloseAll_RefusingWindowOnOtherWorkspace_SwitchesWorkspace`; `RequestCloseAll_MinimizedRefusing_IsRestored`.
- Tests `DesktopCloseGuardTests` (mit `DesktopScenario(withLogin: true)`): `Logout_WithDirtyEditor_StaysLoggedIn_ShowsEditorPrompt`; `Logout_AfterDiscard_LogsOut`; `Logout_WithoutDirtyWindows_LogsOutAsBefore`; `Shutdown_WithDirtyEditor_DoesNotRunPowerCommand` (zählender Energie-Delegat bleibt 0); `Reboot_WithoutDirtyWindows_RunsPowerCommandOnce`.
- Handbuch: Absatz zu „Abmelden“ ergänzen; Grenze aus GE2 nennen (Shellbefehle fragen nicht).
- Abnahme zusätzlich: `powershell -NoProfile -ExecutionPolicy Bypass -File ./scripts/test-power-commands.ps1`; im Gast: Editor mit Entwurf, Abmelden und Herunterfahren je einmal mit „Zurück“ und mit „Verwerfen“.

### G2 – `UiPopupMenu` herauslösen

- Logik aus `Desktop.cs:366-426` und `:964-975` unverändert in die Klasse verschieben. `Desktop` hält `private readonly UiPopupMenu popupMenu` und ersetzt `popup.Length > 0` durch `popupMenu.IsOpen`.
- Der Schatten (`0xff0c0f14`, Versatz 3/6), Radius 10 und die Auswahlfarbe bleiben pixelgleich.
- Die Bindung an das offene Startmenü (`Desktop.cs:529`) bleibt in diesem Paket; D4 löst sie.
- Tests `UiPopupMenuTests`: `Open_ClampsIntoArea`; `Down_WrapsToFirst`; `Enter_RunsSelected_AndCloses`; `EnterRepeat_DoesNothing`; `ClickOnRow_RunsThatRow`; `ClickOnTopPadding_RunsNothing` (die 4 px über der ersten Zeile); `ClickOutside_Closes`; `Width_FollowsLongestLabel` (`"Vom Desktop entfernen"` bei 8 px → 208).
- Abnahme: Golden `menue-800x600`, `menue-1024x768`, `menue-1920x1080` bitgleich; bestehende Startmenü- und Ein/Aus-Tests unverändert grün.

### G3 – `UiJob`

- Aufbau wie `FileJob` ohne `FileService`: `Volatile.Write`/`Read` eines `Action? finished`; `Poll` liefert auf der Schleife aus.
- `generation` (Standard: keine Prüfung) verwirft Ergebnisse nach einem Kontowechsel, wie `FileJob.CurrentGeneration`.
- `BackgroundTaskService.Start` kann ablehnen (alle Plätze belegt): `Start` gibt den Fehler zurück, der Besitzer zeigt ihn an.
- Tests `UiJobTests`: `Start_WithoutService_RunsSynchronously_DoneOnce`; `Start_WhileBusy_Fails_NoCallback`; `Poll_DeliversResultOnLoopThread` (mit echtem `BackgroundTaskService` wie `FileJobTests`); `Work_Throws_BecomesFailureResult`; `Cancel_DeliversCancelled`; `Close_DiscardsResult`; `GenerationChanged_DiscardsResult`; `Report_UpdatesProgress`; `ServiceFull_StartReturnsError`.

### G4 – `UiCheckBox`

- Klasse und `CheckMark` verschieben und umbenennen; `SetupWizard` verwendet `UiCheckBox`. Neu nur `Changed`.
- Abnahme: alle `setup-*`-Golden-Bilder bitgleich; `SetupWizardTests` grün.
- Test `UiCheckBoxTests`: `Click_Toggles_AndRaisesChanged`; `Space_Toggles`; `SpaceRepeat_DoesNotToggle`; `PressInside_ReleaseOutside_DoesNotToggle`; `Disabled_DrawsNothing`.

### G5 – `UiConfirm`

- Zwei `UiButton` („Abbrechen“ und `confirmLabel`) in einem eigenen `UiPanel`; Text über `UiPainter.Paragraph`, Karte über `UiPainter.RoundFrame` (Radius 12), dahinter der Fensterinhalt mit `UiPainter.Mix(…, Background, 50)` abgedunkelt.
- Der Besitzer ruft in `Handle` zuerst `confirm.Handle(value)` und hört bei `true` auf; in `Draw` zuletzt `confirm.Draw(...)`.
- Tests `UiConfirmTests`: `Ask_FocusesCancel`; `Enter_OnCancel_ClosesWithoutCallback`; `Tab_Enter_Confirms_Once`; `Escape_Cancels`; `WhileOpen_ConsumesAllInput`; `Closed_ConsumesNothing`; `LongMessage_WrapsInsideCard` (120 Zeichen, Karte bleibt 420 breit).

### G6 – `UiScrollView`

- Kinder behalten ihre `Bounds` in Inhaltskoordinaten; die Ansicht übersetzt Zeiger (`value with { Y = value.Y + Offset - Bounds.Y, X = value.X - Bounds.X }`) und zeichnet mit Versatz.
- Fokus und Tab bleiben beim `UiPanel` des Besitzers: Der Besitzer fügt die Kinder weiter seinem Panel hinzu **und** der Ansicht; die Ansicht ist nur Zeichen- und Zeigerbereich. Nach einem Fokuswechsel ruft der Besitzer `ScrollTo(panel.Focused)`.
- Kinder außerhalb des sichtbaren Bereichs bekommen keine Klicks.
- Tests `UiScrollViewTests`: `Scroll_ClampsAtEnds`; `ContentFits_NoScrollbar_OffsetStaysZero`; `Click_HitsChildAtScrolledPosition`; `Click_OnHiddenChild_Ignored`; `ScrollTo_BringsChildIntoView`; `Draw_ClipsChildrenToBounds` (Pixel oberhalb und unterhalb der Ansicht bleiben unverändert).

### G7 – Markieren und Zwischenablage in Textfeldern

- `TextBuffer`: Anker und Operationen wie im Vertrag. `SetText` setzt `Anchor = Cursor`.
- `UiTextBox`: `selectedAll` entfällt zugunsten von `buffer.Select(0, Length)`; das bisherige Verhalten (Tippen ersetzt alles, Pfeil links/rechts hebt auf) folgt dann aus der allgemeinen Markierung.
- `UiTextBox` merkt sich Umschalt (`LeftShift`/`RightShift` aus `KeyDown`/`KeyUp`, zurückgesetzt bei `Reset`) und gibt `extend` an `buffer.Handle`. Ziehen mit gedrückter linker Taste (`PointerDown` setzt Anker und Cursor, `PointerMove` nur den Cursor); Doppelklick markiert das Wort (450 ms, wie `UiList`).
- Markierung zeichnen: Rechteck `UiPainter.Selection` je Zeile hinter dem Text.
- `UiPanel` (Zeile 57): neben Code 30 (Strg+A) die Codes 46 (C), 45 (X), 47 (V) an `box.Copy()`, `box.Cut()`, `box.Paste()`.
- Einfügen in einzeilige Felder ersetzt Zeilenumbrüche durch Leerzeichen (wie das Terminal).
- Schritt 1 des Pakets, im Gast: belegen, dass Strg+C/X/V/A kein `Text`-Ereignis erzeugen (Annahme aus `TerminalWorkspaceApp.cs:280`). Erzeugen sie doch eines, verwirft `UiPanel` das auf ein verbrauchtes Strg-Kürzel folgende `Text`-Ereignis.
- Tests `TextBufferTests`: `ShiftRight_ExtendsSelection`; `Right_WithoutShift_ClearsSelection`; `Type_ReplacesSelection`; `Backspace_DeletesSelectionOnly`; `Insert_ReplacesSelection_TruncatesAtMaximum` (Grenze 10, Inhalt 8, 5 einfügen → 10); `Insert_SingleLine_DropsLineBreaks`; `Select_ClampsToLength`; `SetText_ClearsSelection`.
- Tests `UiTextBoxTests`: `CtrlA_ThenType_ReplacesAll` (bisheriges Verhalten); `Drag_SelectsRange`; `DoubleClick_SelectsWord`; `Copy_PutsSelectionIntoClipboard`; `Cut_RemovesAndCopies`; `Paste_InsertsAtCursor`; `Masked_CopyAndCut_LeaveClipboardUntouched`; `ReadOnly_CutAndPaste_DoNothing_CopyWorks`; `Paste_LongerThanMaximum_Truncates`.
- Abnahme: Golden-Bilder ohne Markierung bleiben bitgleich; `DesktopE2ETests` grün.

### G8 – Umlaute in der Oberfläche

- Nur sichtbare Beschriftungen und Meldungen der Oberfläche (`UiButton`-Texte, `painter.Text`/`Paragraph`, Statuszeilen). Nicht: Kommentare, Protokolltexte, Shell-Ausgaben, Fehlermeldungen aus Diensten (`ResultErr`), Dateinamen.
- Zeichen außerhalb der Schrift (`–`, `„`, `“`, `…`) nicht einführen; `...` und `"` bleiben.
- Layouts, die mit Textlängen rechnen, anpassen (`SettingsApp.cs:408`: `"Uebernehmen".Length`).
- Vorgehen: `git grep -nE '"[^"]*(ae|oe|ue|Ae|Oe|Ue|ss)[^"]*"' -- ProjektZeh/Apps ProjektZeh/Graphics ProjektZeh/UI ProjektZeh/Installer`, jede Fundstelle einzeln beurteilen (kein blindes Ersetzen: `neue`, `aktuell`, `Feuer`, `muss`).
- Tests, die Beschriftungen vergleichen, mitziehen. Alle betroffenen Golden-Bilder neu erzeugen und einzeln ansehen (`ZEHOS_UPDATE_GOLDEN=1`, getrennt für `DesktopE2ETests` und `SetupWizardTests`).
- Abnahme: Hosttests grün; nativer Build; im Gast Desktop, Einstellungen, Dateimanager, Editor und Recovery-Setup kurz ansehen (Umlaute lesbar in beiden Schriftgrößen).
- Eigener PR, damit die Bildänderungen prüfbar bleiben.

## Grenzen

- `logout`, `reboot` und `shutdown` aus einer Shell verwerfen Entwürfe weiterhin ohne Rückfrage (GE2).
- Kein Verlauf der Zwischenablage, nur Text.
- `UiScrollView` scrollt nur senkrecht.
- Offen bis zur Gastprüfung: Verhalten von Strg+Buchstabe (G7, Schritt 1).
