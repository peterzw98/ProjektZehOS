# Bedienbarkeit, Gruppe D: Desktop und Fenster (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md). Stand 8. Dezember 2026. Zeilenangaben beziehen sich auf
`origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031). Entwurf, nichts gebaut oder im Gast geprüft; ein unabhängiger Agent hat
den Plan gegen den Code gelesen, seine Befunde sind eingearbeitet.

## Ziel

Der Desktop verhält sich bei den häufigsten Handgriffen wie Windows oder KDE: Fenster andocken, Win-Taste, Tooltips,
Rechtsklickmenüs, Meldungen statt stillem Scheitern, Bildschirmfoto, eine kurze Einführung.

Nicht im Umfang: Alt+F4 (F4 bleibt der Wechsel zur Textshell), Viertel-Andocken, Sperren (Win+L), Kalender, Autostart,
Verlauf der Zwischenablage, Dateisuche im Startmenü.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Klasse | `internal sealed class Desktop`; im Testprojekt einzeln eingebunden (`Desktop.cs`, `DesktopSettings.cs`, `DesktopMetrics.cs`), `Graphics/Window*.cs` per Platzhalter | `Graphics/Desktop.cs:20`, `ProjektZeh.Tests/ProjektZeh.Tests.csproj:122-125` |
| Tastenweg | F4 und Esc wertet `InteractiveSession` vor dem Desktop aus. Esc ruft im Betrieb `Desktop.HandleEscape` (schließt Ausklapper, Popup, Menü, sonst Textshell) und erreicht `Handle` nicht; Zeile 488 erreichen nur Hosttests | `Runtime/InteractiveSession.cs:71-77`, `Desktop.cs:276-287`, `:488` |
| Reset | Der Reset-Zweig kehrt vor allem anderen zurück; auch F4/Esc lösen ihn über `Suspend` aus | `Desktop.cs:289-295`, `:454-460` |
| Tastenblock | führt `alt`, `control`, Umschalt nach (Alt geht zusätzlich an `Windows.HandleNativeAlt`), dann Strg+Alt-Arbeitsflächen, Alt+F1, Alt+Tab, Esc; danach verwirft `if (alt && KeyDown oder Text) return;` jede Taste mit Alt | `Desktop.cs:467-496` |
| Win-Taste | `PhysicalKey` kennt sie nicht; `InputService.ReportKey` nimmt jeden Code unter der Puffergröße an. PS/2-Treiber und USB-Tabelle von Cosmos liefern LWin = 91, RWin = 92; das deutsche Layout führt beide ohne Zeichen (kein Text-Ereignis). Gelesen in 3.0.97 und `zehos.6-smp.17`; `smp.22` und der Gast sind ungeprüft | `Input/InputEvent.cs`, `Input/InputService.cs:43`, Cosmos `Ps2KeyboardState.Decode`, `UsbKeyboardKeyMap`, `DEStandardLayout` |
| Scancodes | E = 18, D = 32, I = 23, P = 25; Strg+Alt+P erzeugt kein Text-Ereignis und ist nirgends belegt | Cosmos `DEStandardLayout`; Suche nach Code 25 ohne Treffer |
| Vollbild | Im Vollbild geht jede Eingabe an das Fenster | `Desktop.cs:497` |
| Fenster öffnen | Sechs Stellen prüfen `Windows.Count < MaximumWindows` vor `OpenApplication`, `OpenTerminal` und `OpenExternal` prüfen selbst; `OpenApplication` scheitert auch bei zu kleiner Fläche; native Fenster melden über `menuStatus`. Eine Meldung sieht man nur im offenen Startmenü | `Desktop.cs:184,197,199,201,223,232,234,254,632,703-706` |
| Maximieren, Minimieren | `WindowManager.Maximize` merkt `RestoreBounds` bedingungslos und setzt `(0, 0, width, height)`; `Minimize` und `Maximize` sind privat; `ToggleTask` minimiert nur das aktive Fenster, sonst aktiviert es | `Graphics/WindowManager.cs:138-147,317-336` |
| Ziehen | `Move` klemmt das Fenster in den Bereich (x ≥ 0), der Zeiger erreicht x = 0; Ende bei `PointerUp`. Nicht maximierte Fenster haben Größenränder von 5 px | `WindowManager.cs:231-236,268-272,291-300` |
| Mindestbreiten | Dateien, Editor, Einstellungen 640 px; Terminal und native Fenster 320 px. Native Fenster lassen sich in der Größe ändern (das Bild wird skaliert) | `Desktop.cs:192,197-199,232-233,703`, `Apps/Native/NativeWindowApp.cs:318` |
| Taskleiste | nur Symbole: Start, angeheftete Starter, Fenster der Arbeitsfläche, vier Punkte, Netzwerk, Uhr; Grenzen über `MenuButtonBounds`, `PinnedBounds`, `TaskBounds`, `PagerBounds`, `TrayBounds`; `tasks` wird durch `TaskWindows()` aufgefrischt | `Desktop.cs:585,667-691,872-934` |
| Klicks auf der Leiste | Linksklick auf Start, Starter, Punkte, Fenster; alles andere auf der Leiste (auch die Uhr) wird verworfen | `Desktop.cs:517-525,545-553` |
| Rechtsklick | nur im offenen Startmenü auf einer Kachel; `TogglePinned` arbeitet auf der Auswahl der Programmliste. Ein Rechtsklick auf freie Fläche geht an die Fensterverwaltung und nimmt dem aktiven Fenster den Fokus | `Desktop.cs:427-443,528-533`, `WindowManager.cs:252-254` |
| Netzwerk-Ausklapper | 320 × 112 px mit Zustand und Adresse; jeder Klick schließt ihn. Der Zustand wird alle 500 ms gelesen und setzt jedes Mal `sceneDirty` | `Desktop.cs:505-514,714-724,985-992` |
| Bild und Zeiger | `Update(long)` kennt den Zeiger nicht; er kommt über `Render(…, pointerX, pointerY, …)` und `PointerMove`. `Render` zeichnet bei `sceneDirty` neu und kopiert das Bild nach `scene`; sonst stellt es nur die Zeigerflächen aus `scene` wieder her (ein Test sichert das) | `Desktop.cs:787-829`, `ProjektZeh.Tests/UserManagementTests.cs:449` |
| Nach der Anmeldung | Der Block `if (!IsLocked && restoreDisplay)` läuft genau einmal je Anmeldung | `Desktop.cs:732-742` |
| Schreiben | `FileService.WriteBytes(path, data)` (intern) prüft Schreibrecht wie `WriteText` und **ersetzt** ein vorhandenes Ziel | `Storage/FileService.cs:562-589` |
| Druck-Taste | kommt nicht als eigene Taste an (PS/2 als Umschalt + Ziffernblock-Stern, USB gar nicht) | Cosmos-Treiber |
| Datumstext | Wochentage und Monate sind in `DateWidget` privat | `Graphics/LoginWidgets/DateWidget.cs:12-13` |
| Tests | `DesktopTests`, `DesktopWorkspaceTests`, `WindowManagerTests`, `DesktopE2ETests` mit `DesktopScenario` (`Key`, `Chord` mit einem Modifier, `Click` nur links, `Drag`, `Frame`); Golden `menue-*` zeigen die Programmliste | `ProjektZeh.Tests/DesktopScenario.cs:71-124`, `DesktopE2ETests.cs:131,246` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| DE1 | Alt+F1 bleibt neben der Win-Taste | Claude | Ein Windows-Host fängt die Win-Taste teilweise selbst ab; ohne gefangene Tastatur kommt sie im Gast nicht an. |
| DE2 | Im Vollbild wirken Win-Kürzel nicht | Claude | Die bestehende Regel „im Vollbild geht alles an das Fenster“ bleibt. |
| DE3 | Verbraucht der Desktop ein Win-Kürzel, bekommt kein Fenster die Win-Taste oder die Kürzeltaste. Alt, Strg und Umschalt werden nie verbraucht | Claude | Native Programme sehen kein einzelnes Win-Ereignis; die Zustände der Modifier bleiben richtig. |
| DE4 | Bildschirmfoto mit **Strg+Alt+P** | Claude | Druck kommt nicht an, Win+Umschalt+S gehört dem Windows-Host. |
| DE5 | Eine Meldung zur Zeit, unten rechts über der Leiste, 5 s; Verlauf der letzten 10 hinter der Uhr | Claude | Kein Stapel, kein Ton, keine Aktionen in der Meldung. |
| DE6 | Meldungen entstehen nur aus Ereignissen des Desktops, nicht aus dem Systemprotokoll | Claude | Kein Technikertext, kein zweiter Empfänger im Protokollweg. |
| DE7 | `Desktop` wird `partial`; D0 setzt alle Einhängepunkte, jedes Paket füllt eine eigene Teildatei | Claude | Nach D0 berührt kein D-Paket mehr `Desktop.cs` selbst. |
| DE8 | Die Einführung zeigt nur der normale Kernel: `Desktop` bekommt den Schalter `introduce` (Standard `false`), den `DisplayService` außerhalb der Recovery setzt | Claude | Hosttests, Recovery und Golden-Bilder bleiben unverändert. |
| DE9 | Andocken verlangt, dass die halbe Breite die Mindestbreite des Fensters deckt; Mindestbreiten bleiben | Claude, von Peter bestätigt (8. Dezember) | Bei 1024 px lassen sich nur Terminal und native Fenster andocken; ab 1280 px alle. |
| DE10 | Reihenfolge an `Desktop.cs`: G1, G2, dann S0, dann D0, dann S10. Konstruktorparameter in der Reihenfolge `(…, fileTasks, settings, introduce)` | Claude | Keine zwei Pakete ändern Konstruktor oder Eingabeweg gleichzeitig. |
| DE11 | Alt+Tab, Alt+F1 und Strg+Alt-Arbeitsflächen schließen ein offenes Kontextmenü zuerst | Claude | Kein Menü bleibt über einem anderen Fenster stehen. |

## Bild

```
Ziehen an den linken Rand:        Rechtsklick auf freie Fläche:     Meldung:
┌───────────┬───────────┐         ┌──────────────────────┐          ┌─────────────────────────────┐
│ Fenster   │           │         │ Hintergrund ändern   │          │ Netzwerk: Keine Verbindung  │
│ (halb)    │           │         │ Einstellungen        │          └─────────────────────────────┘
│           │           │         │ Terminal öffnen      │                       [::] [Netz] 14:32
└───────────┴───────────┘         └──────────────────────┘

Rechtsklick auf ein Fenstersymbol: [ Minimieren | Schließen ]      Tooltip: [ Texteditor ]
```

## Vertrag

Paket D0 legt alles hier Genannte an; Methoden der Teildateien als leere Hüllen. Danach arbeiten D1 bis D9 laut Tabelle nebeneinander.

```csharp
// Input/InputEvent.cs
// PhysicalKey: LeftWin = 91, RightWin = 92

// Graphics/Window.cs (D1)
internal enum SnapZone { None, Left, Right }
public SnapZone Snap { get; internal set; }        // None nach Wiederherstellen, Maximieren oder Größenänderung von Hand

// Graphics/WindowManager.cs (D1)
/// <summary>Legt das Fenster auf die linke oder rechte Hälfte des Bereichs; None stellt RestoreBounds wieder her.
/// Merkt RestoreBounds nur, wenn das Fenster weder angedockt noch maximiert ist. Kein Andocken im Vollbild oder wenn
/// die halbe Breite unter MinimumWidth liegt (dann false).</summary>
public bool SnapWindow(Window window, SnapZone zone);
public void Minimize(Window window);                // bisher private
public void ToggleMaximize(Window window);          // bisher private Maximize; merkt RestoreBounds nur ohne Snap
/// <summary>Minimiert alle sichtbaren Fenster der aktuellen Arbeitsfläche und merkt sie; ein zweiter Aufruf stellt genau diese wieder her,
/// solange seither kein Fenster geöffnet, aktiviert oder geschlossen wurde.</summary>
public void ToggleShowDesktop();

// Graphics/Desktop.cs (D0): internal sealed partial class Desktop; neuer letzter Konstruktorparameter bool introduce = false.
// Einhängepunkte, alle in D0 gesetzt:
//   Handle, bei jedem PointerMove vor HandleInput:      hoverX = value.X; hoverY = value.Y;   (ohne sceneDirty)
//   HandleInput, Reset-Zweig (454-460):                 ResetOverlays();
//   HandleInput, nach SyncSession/IsLocked:             if (HandleWinKey(value)) return;                               // Desktop.Keys.cs (D2)
//   Tastenblock, nach WorkspaceShortcut (477):          if (alt && control && down && HandleScreenshotKey(value)) return;  // Desktop.Screenshot.cs (D8)
//   Tastenblock, bei Alt+F1, Alt+Tab, WorkspaceShortcut: CloseContext();
//   nach dem Vollbild- und Zeigerfang-Zweig:            if (HandleContext(value)) return;                              // Desktop.Context.cs (D4)
//                                                       if (HandleTray(value)) return;                                 // Desktop.Tray.cs (D5, D7): ersetzt 505-514
//   HandleEscape, nach CloseNetworkFlyout():            if (CloseOverlays()) return true;
//   SyncSession (764-780):                              ClearOverlays();
//   Update:                                             if (notices.Update(ms)) sceneDirty = true;
//                                                       if (tooltip.Update(ms, hoverX, hoverY, LabelAt)) sceneDirty = true;
//                                                       im if (status != networkStatus) (718): NetworkChanged(alt, neu);
//                                                       im Block if (!IsLocked && restoreDisplay) (732-742): ShowIntroIfNeeded();
//   Render, im sceneDirty-Zweig außerhalb des Vollbilds nach RenderNetworkFlyout (816), vor surface.CopyTo(scene):
//                                                       RenderOverlays(surface);   danach, nach CopyTo(scene): FinishScreenshot();
//   Fenster öffnen:                                     private bool CanOpenWindow() ersetzt die Prüfungen 184, 197, 199, 201, 223, 232, 234, 254
//                                                       und meldet über Notify; Zeile 705 ruft zusätzlich Notify.
//   RunPower (Fehlerfall) und abgelehnter Start einer Paket-App (227): zusätzlich Notify(text, error: true).

/// <summary>Text unter dem Zeiger für den Tooltip (ruft zuerst TaskWindows()): „Start“, Name eines Starters, Fenstertitel,
/// „Arbeitsfläche n“, Netzwerkzustand, langes Datum über der Uhr; null außerhalb der Leiste.</summary>
internal string? LabelAt(int x, int y);                                         // D0 vollständig
public void Notify(string text, bool error = false);                            // D0 als Durchreicher an notices
internal UiRect ClockBounds { get; }                                            // D0: Fläche der Uhr rechts neben TrayBounds
private void ToggleShortcut(string name);                                       // D0: Kern aus TogglePinned (427-443); TogglePinned ruft ihn
// Hüllen in Teildateien: HandleWinKey, HandleScreenshotKey, FinishScreenshot, HandleContext, CloseContext, HandleTray,
// NetworkChanged, ShowIntroIfNeeded, ResetOverlays (Win-Zustand, Tooltip, Kontextmenü, Verlauf), CloseOverlays (true, wenn etwas offen war),
// ClearOverlays (Warteschlange, Verlauf, Tooltip), RenderOverlays (Meldung, Verlauf, Tooltip, Kontextmenü).

// Graphics/LoginWidgets/DateWidget.cs (D0)
internal static string LongDate(DateTime local);                                // „Freitag, 2. Januar 2026“; DateWidget und LabelAt nutzen es

// Graphics/DesktopTooltip.cs (D3)
internal sealed class DesktopTooltip(UiPainter painter)
{
    public const int DelayMilliseconds = 600;
    /// <summary>true, wenn sich die Anzeige geändert hat (dann neu zeichnen). Zeigt nach 600 ms Ruhe über demselben Text;
    /// verschwindet bei anderem Text, bei null und bei Hide.</summary>
    public bool Update(long milliseconds, int x, int y, Func<int, int, string?> labelAt);
    public bool Hide();                                                          // bei jeder Taste und jedem Klick (aus Handle), bei Reset
    public void Draw(PixelSurface surface, int width, int height);              // über dem Zeiger, in den Bildschirm geschoben
}

// Graphics/DesktopNotices.cs (D7)
internal sealed class DesktopNotices(UiPainter painter, Func<DateTime> getUtcNow)
{
    public const int ShowMilliseconds = 5000, MaximumQueued = 8, MaximumHistory = 10, MaximumLength = 120;
    public void Add(string text, bool error);                                    // kürzt auf MaximumLength; gleiche Meldung direkt hintereinander nur einmal
    public bool Update(long milliseconds);                                       // true bei Wechsel der Anzeige
    public bool IsHistoryOpen { get; }
    public void ToggleHistory();
    public bool CloseHistory();
    public void Clear();                                                         // bei Sitzungswechsel
    public void Draw(PixelSurface surface, int width, int height, UiRect clock); // Meldung 360 x (Zeilen + 24); Verlauf als Liste über der Uhr
}

// Graphics/BmpWriter.cs (D8)
internal static class BmpWriter
{
    /// <summary>24-Bit-BMP ohne Kompression, Zeilen von unten nach oben, auf 4 Byte aufgefüllt; pixels als 0xAARRGGBB in Zeilenreihenfolge von oben.</summary>
    public static byte[] Encode(ReadOnlySpan<int> pixels, int width, int height);
}

// Apps/Intro/IntroApp.cs (D9)
internal sealed class IntroApp(UiPainter painter, Action<bool> closed) : IApplication;   // closed(nichtMehrZeigen)
```

## Arbeitspakete

Ein gemeinsamer Story-Branch `feature/bedienbarkeit` von `master` für alle vier Gruppen (siehe Übersicht), D0 nach G1, G2 und S0; jedes Paket auf
`feature/bedienbarkeit-d<nr>` und per Merge zurück. Stellen im Code nach Namen suchen: Die Zeilenangaben gelten für `b83ed2b6e` und verschieben sich mit jedem Merge. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| D0 | Vertrag, alle Einhängepunkte, `LabelAt`, `Notify`, `CanOpenWindow`, `ToggleShortcut` | `Input/InputEvent.cs`, `Graphics/Desktop.cs`, `Graphics/DisplayService.cs` (`introduce`), `Graphics/LoginWidgets/DateWidget.cs`, Hüllen `Graphics/Desktop.{Keys,Context,Tray,Screenshot,Intro}.cs`, `Graphics/DesktopTooltip.cs`, `Graphics/DesktopNotices.cs`, `Graphics/BmpWriter.cs`, `Apps/Intro/IntroApp.cs`, `Graphics/Window.cs`, `Graphics/WindowManager.cs` (Signaturen); `ProjektZeh.Tests/ProjektZeh.Tests.csproj`, `ProjektZeh.Tests/DesktopScenario.cs`; neu `ProjektZeh.Tests/DesktopLabelTests.cs` | G1, G2, S0 | – |
| D1 | Andocken und „Desktop zeigen“ in der Fensterverwaltung | `Graphics/WindowManager.cs`, `Graphics/Window.cs`, `ProjektZeh.Tests/WindowManagerTests.cs` | D0 | alle D |
| D2 | Win-Kürzel | `Graphics/Desktop.Keys.cs`, neu `ProjektZeh.Tests/DesktopWinKeyTests.cs` | D0, D1 | alle D |
| D3 | Tooltips | `Graphics/DesktopTooltip.cs`, neu `ProjektZeh.Tests/DesktopTooltipTests.cs` | D0 | alle D |
| D4 | Rechtsklickmenüs | `Graphics/Desktop.Context.cs`, neu `ProjektZeh.Tests/DesktopContextMenuTests.cs` | D0, D1 (`Minimize`) | alle D |
| D5 | Netzwerk-Ausklapper mit Verweis auf die Einstellungen | `Graphics/Desktop.Tray.cs` (Netzwerkteil), neu `ProjektZeh.Tests/DesktopTrayTests.cs` | D0 (S3 für die Zielseite) | alle D außer D7 |
| D7 | Meldungen und Verlauf (enthält D6: Meldung bei vollem Fensterlimit) | `Graphics/DesktopNotices.cs`, `Graphics/Desktop.Tray.cs` (Uhrteil, `NetworkChanged`, Überlagerungen), neu `ProjektZeh.Tests/DesktopNoticesTests.cs` | D5 (gleiche Teildatei) | alle D |
| D8 | Bildschirmfoto | `Graphics/BmpWriter.cs`, `Graphics/Desktop.Screenshot.cs`, neu `ProjektZeh.Tests/BmpWriterTests.cs`, `DesktopScreenshotTests.cs` | D0 | alle D |
| D9 | Einführung | `Apps/Intro/IntroApp.cs`, `Graphics/Desktop.Intro.cs`, `Graphics/Desktop.cs` (ein Eintrag in `applications`), Golden `menue-*`, neu `ProjektZeh.Tests/IntroTests.cs` | D0; vor F12 (beide ändern `applications`) | alle D |
| DE | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md`, `Apps/Settings/ShortcutList.cs` (falls S11 gemergt) | Doku je Paket, Gast nach allen | – |
| DR | unabhängiges Review, dann PR | – | DE | – |

Nach D0 laufen D1, D3, D5, D8, D9 gleichzeitig; D2 und D4 folgen auf D1, D7 auf D5. D6 aus der Übersicht ist in D0 (`CanOpenWindow`) und D7 (Anzeige) aufgegangen.

### D0 – Vertrag und Einhängepunkte (zuerst, allein)

- `Desktop` wird `internal sealed partial`. Die Einhängepunkte stehen wie im Vertrag; alle `Handle…`-Hüllen liefern `false`, `CloseOverlays` liefert `false`. Die bisherigen Zeilen 505-514 (Klick auf das Netzwerksymbol, Schließen des Ausklappers) ziehen unverändert nach `Desktop.Tray.cs`.
- Testprojekt: `<Compile Include="..\ProjektZeh\Graphics\Desktop.*.cs" Link="Graphics\%(Filename)%(Extension)" />` (der Punkt verhindert Doppelungen mit `DesktopSettings` und `DesktopMetrics`) und Einzeleinträge für `DesktopTooltip.cs`, `DesktopNotices.cs`, `BmpWriter.cs`. `Apps/Intro/` ist über `Apps/**` schon eingebunden.
- `DesktopScenario`: `Chord` mit mehreren Modifiern, `RightClick(x, y)`, `Escape()` über `desktop.HandleEscape(...)`.
- `LabelAt` vollständig: Start → „Start“; Starter → `pinned[i].Name`; Fenster → `Window.Title`; Punkte → „Arbeitsfläche n“; Netzwerksymbol → `networkStatus.Text`; Uhr → `DateWidget.LongDate`.
- `CanOpenWindow()`: `false` mit `Notify("Es sind schon acht Fenster offen. Bitte zuerst eines schliessen.", error: true)` bei vollem Limit und mit `Notify("Der Bildschirm ist fuer weitere Fenster zu klein.", error: true)` bei zu kleiner Fläche.
- `Notify` reicht an `notices.Add` (leere Hülle bis D7).
- Im Gast (QEMU mit gefangener Tastatur und VMware) nur bestätigen, dass die Win-Tasten als 91 und 92 ankommen; kommen sie nicht an, bleibt D2 ohne Wirkung und die Entscheidung über Ersatzkürzel geht an Peter.
- Tests `DesktopLabelTests`: `LabelAt_MenuButton_IsStart`; `LabelAt_PinnedFiles_IsDateien`; `LabelAt_TaskWindow_IsWindowTitle`; `LabelAt_Pager2_IsArbeitsflaeche2`; `LabelAt_Clock_IsGermanLongDate` (feste Zeit `2026-01-02` → `Freitag, 2. Januar 2026`); `LabelAt_Desktop_IsNull`; `OpenNinthWindow_NotifiesOnce_ForEveryOpener` (Terminal, Dateien, Editor, Einstellungen, Taskmanager, Pong); `TogglePinned_StillPinsAndUnpins`; `DateWidget_Lines_Unchanged`.
- Abnahme: alle Golden-Bilder bitgleich; `Desktop_LoginScreen_UsesSceneCacheForPointerMoves…` unverändert grün; Hosttests grün; nativer Build und Recovery-Build.

### D1 – Andocken und „Desktop zeigen“

- `SnapWindow`: links `(0, 0, width / 2, height)`, rechts `(width - width / 2, 0, width / 2, height)`; danach `Application.Resize`. `IsMaximized` wird dabei `false`.
- `ToggleMaximize` (bisher `Maximize`, Zeilen 324-336) merkt `RestoreBounds` nur, wenn `Snap == None`; `Minimize` wird öffentlich.
- Ziehen: Endet ein Verschieben (`edges == 0`) mit dem **Zeiger** aus `PointerUp` bei `x <= 0` → links, `x >= width - 1` → rechts, `y <= 0` → maximieren. Ein angedocktes Fenster lässt sich an der Titelleiste greifen: Es bekommt sofort Breite und Höhe aus `RestoreBounds`, bleibt unter dem Zeiger (gleicher relativer Abstand in der Titelleiste) und `Snap = None`.
- Ränder angedockter Fenster bleiben Größenränder (auch die Kante am Bildschirmrand); eine Größenänderung von Hand setzt `Snap = None`.
- `ToggleShowDesktop` wie im Vertrag; gemerkte Fenster verfallen bei `Add`, `Activate`, `CloseWindow`, `SwitchWorkspace`.
- `Resize` der Fensterverwaltung (Auflösungswechsel) legt angedockte Fenster auf die neue Hälfte; passt die Mindestbreite dann nicht mehr, wird das Fenster wiederhergestellt.
- Tests `WindowManagerTests`: `Snap_Left_UsesLeftHalf_KeepsRestoreBounds`; `Snap_None_RestoresBounds`; `Snap_TooNarrowForMinimum_ReturnsFalse_Unchanged` (Breite 1024, Mindestbreite 640); `Snap_MinimumFits_At1280` (640); `Snap_Fullscreen_Rejected`; `Drag_ReleaseWithPointerAtLeftEdge_Snaps`; `Drag_ReleaseAtTop_Maximizes`; `Drag_SnappedWindowByTitle_RestoresSizeUnderPointer`; `ResizeSnappedWindowByEdge_ClearsSnap`; `Maximize_AfterSnap_ThenRestore_ReturnsToOriginalBounds`; `ScreenResize_KeepsSnapZone`; `ScreenResize_TooNarrow_RestoresWindow`; `ShowDesktop_MinimizesAll_ThenRestoresSameSet`; `ShowDesktop_AfterOpeningWindow_DoesNotRestore`; `ShowDesktop_OtherWorkspaceUntouched`.

### D2 – Win-Kürzel

- `HandleWinKey`: merkt Win gedrückt und ob währenddessen eine andere Taste kam. Loslassen ohne andere Taste → `ToggleMenu()`. Mit Win: E → `OpenFiles()`, D → `Windows.ToggleShowDesktop()`, I → `OpenSettings()`, Pfeil links/rechts → `Windows.SnapWindow(aktiv, Left/Right)`, Pfeil hoch → `ToggleMaximize` (falls nicht maximiert), Pfeil runter → angedockt oder maximiert: wiederherstellen, sonst `Minimize`.
- Verbraucht werden nur: die Win-Taste selbst, die Kürzeltaste samt ihrem `KeyUp` (auch wenn Win schon losgelassen ist) und die darauf folgenden `Text`-Ereignisse bis zum nächsten `KeyDown`. Alt, Strg, Umschalt und ihre `KeyUp` zählen nur als „andere Taste“ und laufen weiter in den Tastenblock (DE3).
- Im Vollbild und bei gesperrtem Desktop liefert die Methode `false` (DE2). `ResetOverlays` setzt den Win-Zustand zurück.
- Tests `DesktopWinKeyTests`: `WinAlone_TogglesMenu`; `WinThenE_OpensFiles_MenuStaysClosed`; `WinD_Twice_RestoresWindows`; `WinLeft_SnapsActiveWindow`; `WinDown_OnSnapped_Restores`; `WinDown_OnNormal_Minimizes`; `WinI_OpensSettings`; `Win_InFullscreen_GoesToWindow`; `WinE_DoesNotTypeEIntoFocusedTextBox`; `WinE_ReleaseEAfterWin_KeyUpNotDelivered`; `WinAltTab_AltStateIntact` (danach wechselt Alt+Tab ohne Win weiter); `Reset_ClearsWinState` (Win gedrückt, Reset, Loslassen öffnet kein Menü); `AltF1_StillTogglesMenu`.

### D3 – Tooltips

- `DesktopTooltip` wie im Vertrag; Karte über `UiPainter.RoundFrame` (Radius 6), Text einzeilig, auf 60 Zeichen gekürzt.
- `Update` meldet nur beim Erscheinen und Verschwinden `true`; reine Zeigerbewegungen zeichnen weiter nur den Zeiger nach.
- Tests `DesktopTooltipTests`: `Appears_After600msOnSameLabel`; `MovingToOtherLabel_RestartsDelay`; `LeavingBar_Hides`; `Hide_OnKeyOrClick`; `Update_ReturnsTrueOnlyOnChange`; `Draw_StaysInsideScreen` (Zeiger am rechten Rand); `LongTitle_TruncatedTo60`; `Desktop_PointerMoveOverBar_DoesNotDirtySceneBeforeDelay`.

### D4 – Rechtsklickmenüs

- `HandleContext` öffnet `UiPopupMenu` (G2) bei `PointerDown` mit rechter Taste, wenn weder Startmenü noch Vollbild offen ist:

| Ziel | Bedingung | Einträge |
| --- | --- | --- |
| freie Desktopfläche | über der Leiste, `Windows.HitTest` null, kein Symbol | „Hintergrund ändern“ → `OpenSettings("personalisierung")`; „Einstellungen“ → `OpenSettings()`; „Terminal öffnen“ → `OpenTerminal()` |
| Desktopsymbol | `Windows.HitTest` null und `desktopIcons.IndexAt` ≥ 0 | „Öffnen“; „Vom Desktop entfernen“ → `ToggleShortcut(name)` |
| Fenstersymbol in der Leiste | `TaskBounds` | „Minimieren“ (`Windows.Minimize`) oder, wenn minimiert, „Wiederherstellen“ (`Windows.ToggleTask`); „Schließen“ (`Windows.RequestClose`) |
| Starter in der Leiste | `PinnedBounds` | „Öffnen“ |

- Ein Rechtsklick auf die freie Fläche wird verbraucht (er nimmt dem aktiven Fenster nicht mehr den Fokus); ein Rechtsklick in ein Fenster geht weiter an das Fenster.
- Solange das Menü offen ist, bekommt es alle Eingaben. Esc schließt es über `CloseOverlays` in `HandleEscape`; Alt+Tab, Alt+F1 und Strg+Alt-Arbeitsflächen schließen es über `CloseContext` (DE11).
- Tests `DesktopContextMenuTests`: `RightClick_Desktop_OpensThreeEntries`; `RightClick_Desktop_KeepsActiveWindowActive`; `RightClick_Window_GoesToWindow_NoMenu`; `RightClick_IconUnderWindow_GoesToWindow`; `RightClick_TaskButton_Close_AsksEditorWithDraft`; `RightClick_TaskButton_Minimize_InactiveWindow_MinimizesIt`; `RightClick_MinimizedTask_OffersRestore`; `RightClick_Icon_Remove_UpdatesShortcuts`; `HandleEscape_ClosesContextMenu_StaysOnDesktop`; `AltTab_ClosesContextMenu`; `ClickOutside_ClosesWithoutAction`; `MenuAtScreenEdge_StaysVisible`; `BackgroundEntry_OpensPersonalizationPage`.

### D5 – Netzwerk-Ausklapper mit Verweis

- Der Ausklapper wächst auf 320 × 156 px und bekommt einen `UiButton` „Netzwerkeinstellungen“. Klick darauf: Ausklapper zu, `OpenSettings("netzwerk")`. Ein Klick in den Ausklapper außerhalb des Knopfs lässt ihn offen; ein Klick daneben schließt ihn wie bisher.
- Der Knopf erscheint nur für Administratoren (die Seite ist sonst unsichtbar). Solange S3 fehlt, öffnet er die Einstellungen auf der Startseite.
- Tests `DesktopTrayTests`: `TrayClick_TogglesFlyout`; `FlyoutButton_OpensNetworkPage`; `FlyoutButton_HiddenForNormalUser`; `ClickInsideFlyout_KeepsItOpen`; `ClickOutside_Closes`; `HandleEscape_ClosesFlyoutFirst`.

### D7 – Meldungen und Verlauf

- `DesktopNotices` wie im Vertrag. `Notify` reiht ein; `Update` zeigt die nächste Meldung, wenn die vorige 5 s stand.
- Quellen (alle Aufrufe stehen seit D0 im Desktop): Fensterlimit und zu kleine Fläche; abgewiesenes natives Fenster; Fehler einer Energieaktion; abgelehnter Start einer Paket-App; `NetworkChanged`: Verbindung verloren („Netzwerk: Keine Verbindung“), Verbindung hergestellt („Netzwerk: Verbunden, IPv4 …“), nicht beim ersten Lesen nach dem Start.
- Klick auf die Uhr (`ClockBounds`, in `HandleTray`) klappt den Verlauf auf (Zeit `HH:mm` und Text, neueste oben); ein Klick daneben oder Esc (`CloseOverlays`) schließt ihn.
- `ClearOverlays` (Sitzungswechsel) leert Warteschlange und Verlauf.
- Tests `DesktopNoticesTests`: `Add_ShowsImmediately_HidesAfter5s`; `Add_Two_SecondFollowsFirst`; `Add_SameTextTwice_OnlyOnce`; `Add_NinthQueued_DropsOldestQueued`; `History_KeepsLastTen_NewestFirst`; `Text_LongerThan120_Truncated`; `NetworkLost_Notifies`; `NetworkFirstSample_DoesNotNotify`; `ClockClick_TogglesHistory`; `HandleEscape_ClosesHistory`; `Logout_ClearsHistory`; `Update_ReturnsTrueOnlyOnChange`.

### D8 – Bildschirmfoto

- `HandleScreenshotKey` (Scancode 25, ohne Wiederholung, nicht gesperrt): merkt das Foto vor und setzt `sceneDirty`. Läuft schon ein Foto, wird der Tastendruck verworfen.
- `RenderOverlays` zeichnet bei vorgemerktem Foto keine Meldung, keinen Verlauf und keinen Tooltip. `FinishScreenshot` (nach `CopyTo(scene)`) kodiert `scene` auf der Schleife mit `BmpWriter.Encode` (ein Puffer von `Breite × Höhe × 3 + 54` Byte, bei 1920 × 1080 rund 6,2 MB; keine Kopie von `scene`) und setzt `sceneDirty`, damit das nächste Bild die Überlagerungen wieder zeigt.
- Geschrieben wird über einen eigenen `FileService` aus `createFiles()` und einen eigenen `FileJob(files, fileTasks)` mit `WriteBytes` nach `<Benutzerverzeichnis>/Bildschirmfoto-JJJJMMTT-HHMMSS-<n>.bmp`; `n` zählt die Fotos seit dem Start, damit `WriteBytes` (das Vorhandenes ersetzt) kein früheres Foto trifft. Danach `Notify("Bildschirmfoto gespeichert: <Name>")` oder die Fehlermeldung. Ohne `fileTasks` läuft das Schreiben synchron.
- Tests `BmpWriterTests`: `Encode_2x2_HeaderAndPadding` (Größe 70 Byte, `BM`, 24 Bit); `Encode_ThenWallpaperDecode_RoundTripsPixels` (3 × 2, Alpha wird deckend); `Encode_ZeroSize_Throws`.
- Tests `DesktopScreenshotTests`: `CtrlAltP_WritesBmpIntoHome_AndNotifies`; `CtrlAltP_ReachesHandler_DespiteAltGuard`; `CtrlAltP_WhileBusy_Ignored`; `Write_Denied_NotifiesError_NoFile`; `Screenshot_ExcludesPointerTooltipAndNotice`; `Screenshot_IncludesOpenStartMenu`; `TwoScreenshotsInSameSecond_TwoFiles`; `CtrlAltP_WhenLocked_DoesNothing`.

### D9 – Einführung

- `IntroApp`: ein Fenster (640 × 480) mit festem Text in einem schreibgeschützten mehrzeiligen `UiTextBox` (Startmenü, Win- und Alt-Kürzel, Arbeitsflächen, F4/Esc zur Textshell, Verweis auf „Tastenkürzel“ in den Einstellungen), `UiCheckBox` „Beim nächsten Anmelden wieder zeigen“ (anfangs aus) und „Schließen“.
- `ShowIntroIfNeeded`: nur mit `introduce`, einmal je Anmeldung, wenn `!Preferences.Settings.IntroShown`. Beim Schließen `Preferences.Apply(Settings with { IntroShown = !wiederZeigen })`. `DisplayService` setzt `introduce` nur außerhalb der Recovery (`#if !ZEHOS_RECOVERY`).
- Eintrag „Einführung“ in `applications` (`Desktop.cs:128-136`); die Golden-Bilder `menue-800x600`, `menue-1024x768`, `menue-1920x1080` werden bewusst neu erzeugt und angesehen; Tests mit Kachelzahl oder Tab-Folge im Startmenü mitziehen.
- Schlägt das Speichern fehl (kein `/data`), erscheint die Einführung beim nächsten Anmelden erneut; das ist hinnehmbar.
- Tests `IntroTests`: `FirstLogin_WithIntroduce_OpensIntro`; `WithoutIntroduce_NeverOpens` (Standard der Hosttests); `Close_SavesIntroShown`; `CheckboxKeepShowing_DoesNotSaveFlag`; `SecondLogin_AfterShown_DoesNotOpen`; `MenuEntry_OpensIntroAnyTime`; `Intro_WindowLimitReached_DoesNotThrow_NotifiesOnce`.

### DE – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`, Abschnitt „Desktop und Fenster“: Andocken mit der Grenze aus DE9, Win-Kürzel mit dem Hinweis DE1, Rechtsklickmenüs, Meldungen, Strg+Alt+P, Einführung.
- Gast, QEMU zuerst, dann VMware: jedes Kürzel; Andocken per Maus und Tastatur bei 1024 × 768 (nur Terminal) und 1920 × 1080; Rechtsklick auf Fläche, Symbol, Leiste; Netzwerk im Gast trennen und verbinden (Meldung); neuntes Fenster; Bildschirmfoto auf einer **Kopie** des Datenimages, Datei danach im Dateimanager; Einführung beim ersten Anmelden eines neuen Kontos; Esc und F4 zur Textshell und zurück mit offenem Menü, Kontextmenü, Tooltip und Verlauf (Esc schließt erst die Überlagerung, F4 wechselt sofort).
- Recovery-Build bauen und starten (Anzeigeänderung; keine Einführung). Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Die Win-Taste erreicht den Gast nur, wenn der Host sie durchlässt (DE1); die Codes 91 und 92 sind für Cosmos 3.0.97 und `zehos.6-smp.17` im Code belegt, für `smp.22` und im Gast nicht.
- Andocken braucht die halbe Bildschirmbreite als Mindestbreite des Fensters (DE9); kein Andocken in Vierteln oder über Arbeitsflächen hinweg.
- Bildschirmfotos sind BMP (unkomprimiert); PNG bräuchte einen Kompressor im Kernel. Ein offenes Startmenü oder Kontextmenü ist auf dem Foto zu sehen.
- Meldungen aus Programmen (Paket-Apps, Shell) gibt es nicht; nur der Desktop meldet.
