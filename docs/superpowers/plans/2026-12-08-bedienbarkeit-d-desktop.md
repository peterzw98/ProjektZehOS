# Bedienbarkeit, Gruppe D: Desktop und Fenster (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md). Stand 8. Dezember 2026. Zeilenangaben beziehen sich auf
`origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031). Entwurf, nichts gebaut oder im Gast geprüft.

## Ziel

Der Desktop verhält sich bei den häufigsten Handgriffen wie Windows oder KDE: Fenster andocken, Win-Taste, Tooltips,
Rechtsklickmenüs, Meldungen statt stillem Scheitern, Bildschirmfoto, eine kurze Einführung.

Nicht im Umfang: Alt+F4 (F4 bleibt der Wechsel zur Textshell), Viertel-Andocken, Sperren (Win+L), Kalender, Autostart,
Verlauf der Zwischenablage, Dateisuche im Startmenü.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Tastenweg | F4 und Esc wertet `InteractiveSession` vor dem Desktop aus; der Desktop behandelt Alt, Strg, Umschalt, Alt+F1, Alt+Tab, Strg+Alt+Pfeil/1–4 | `Runtime/InteractiveSession.cs:71`, `Graphics/Desktop.cs:467-496`, `:567` |
| Win-Taste | `PhysicalKey` kennt sie nicht; `InputService.ReportKey` nimmt jeden Code unter der Puffergröße an. Laut Gegenprüfung liefern die Cosmos-Treiber 3.0.97 LWin = 91 und RWin = 92; im ZehOS-Fork und im Gast nicht belegt | `Input/InputEvent.cs`, `Input/InputService.cs:43` |
| Vollbild | Im Vollbild geht jede Eingabe an das Fenster | `Desktop.cs:497` |
| Maximieren | `WindowManager.Maximize` merkt `RestoreBounds` und setzt `(0, 0, width, height)`; maximierte Fenster lassen sich nicht ziehen | `Graphics/WindowManager.cs:324-336`, `:268-272` |
| Ziehen | `Move` klemmt das Fenster in den Bereich; Ende bei `PointerUp` | `WindowManager.cs:231-236`, `:291-300` |
| Taskleiste | nur Symbole: Start, angeheftete Starter, Fenster der Arbeitsfläche, vier Punkte, Netzwerk, Uhr; Grenzen über `MenuButtonBounds`, `PinnedBounds`, `TaskBounds`, `PagerBounds`, `TrayBounds` | `Desktop.cs:667-691`, `:872-934` |
| Klicks auf der Leiste | Linksklick auf Start, Starter, Punkte, Fenster; alles andere auf der Leiste wird verworfen | `Desktop.cs:517-525`, `:545-553` |
| Rechtsklick | nur im offenen Startmenü auf einer Kachel | `Desktop.cs:531-536` |
| Netzwerk-Ausklapper | 320 × 112 px mit Zustand und Adresse; jeder Klick schließt ihn | `Desktop.cs:505-514`, `:985-992` |
| Stilles Scheitern | `OpenTerminal`, `OpenFiles`, `OpenEditor`, `OpenSettings` … liefern bei acht Fenstern `false`; eine Meldung gibt es nur im Startmenü (`SetMenuStatus`) | `Desktop.cs:22`, `:182-234`, `:250-254`, `:632` |
| Netzwerkzustand | wird alle 500 ms gelesen; ein Wechsel setzt nur `sceneDirty` | `Desktop.cs:714-724` |
| Bild | `scene` (`int[]`) hält das zuletzt gezeichnete Bild ohne Zeiger; `WallpaperImage.Decode` liest BMP 24/32 Bit, einen Schreiber gibt es nur im Testprojekt (PNG) | `Desktop.cs:59-61`, `Graphics/WallpaperImage.cs:9`, `ProjektZeh.Tests/ScreenshotSupport.cs` |
| Druck-Taste | kommt nicht als eigene Taste an (PS/2 als Umschalt + Ziffernblock-Stern, USB gar nicht) | Gegenprüfung, Cosmos-Treiber |
| Tests | `DesktopTests`, `DesktopWorkspaceTests`, `WindowManagerTests`, `DesktopE2ETests` mit `DesktopScenario` (`Key`, `Chord`, `Click`, `Drag`, `Frame`) | `ProjektZeh.Tests/` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| DE1 | Alt+F1 bleibt neben der Win-Taste | Claude | Ein Windows-Host fängt die Win-Taste teilweise selbst ab; ohne gefangene Tastatur kommt sie im Gast nicht an. |
| DE2 | Im Vollbild wirken Win-Kürzel nicht | Claude | Die bestehende Regel „im Vollbild geht alles an das Fenster“ bleibt. |
| DE3 | Verbraucht der Desktop ein Win-Kürzel, bekommt kein Fenster die Win-Taste | Claude | Native Programme sehen sonst ein einzelnes Win-Ereignis. |
| DE4 | Bildschirmfoto mit **Strg+Alt+P** | Claude | Druck kommt nicht an, Win+Umschalt+S gehört dem Windows-Host. |
| DE5 | Eine Meldung zur Zeit, unten rechts über der Leiste, 5 s; Verlauf der letzten 10 hinter der Uhr | Claude | Kein Stapel, kein Ton, keine Aktionen in der Meldung. |
| DE6 | Meldungen entstehen nur aus Ereignissen des Desktops, nicht aus dem Systemprotokoll | Claude | Kein Technikertext, kein zweiter Empfänger im Protokollweg. |
| DE7 | `Desktop` wird `partial`; jedes Paket bekommt eine eigene Teildatei | Claude | Nach D0 berührt kein Paket mehr `Desktop.cs` selbst. |
| DE8 | Die Einführung zeigt der Kernel, nicht die Hosttests: `Desktop` bekommt den Schalter `introduce` (Standard `false`), den nur `DisplayService` setzt | Claude | Bestehende Szenarien und Golden-Bilder bleiben unverändert. |

## Bild

```
Ziehen an den linken Rand:        Rechtsklick auf freie Fläche:     Meldung:
┌───────────┬───────────┐         ┌──────────────────────┐          ┌─────────────────────────────┐
│ Fenster   │           │         │ Hintergrund ändern   │          │ Netzwerk: Keine Verbindung  │
│ (halb)    │           │         │ Einstellungen        │          └─────────────────────────────┘
│           │           │         │ Symbole neu anordnen │                       [::] [Netz] 14:32
└───────────┴───────────┘         └──────────────────────┘

Rechtsklick auf ein Fenstersymbol: [ Minimieren | Schließen ]      Tooltip: [ Texteditor – notiz.txt ]
```

## Vertrag

Paket D0 legt alles hier Genannte an; Methoden der Teildateien als leere Hüllen. Danach arbeiten D1 bis D9 nebeneinander.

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
/// <summary>Minimiert alle sichtbaren Fenster der aktuellen Arbeitsfläche und merkt sie; ein zweiter Aufruf stellt genau diese wieder her,
/// solange seither kein Fenster geöffnet, aktiviert oder geschlossen wurde.</summary>
public void ToggleShowDesktop();

// Graphics/Desktop.cs (D0): public sealed partial class Desktop; neuer Konstruktorparameter bool introduce = false.
// Einhängepunkte in HandleInput, in dieser Reihenfolge:
//   nach SyncSession/IsLocked:                         if (HandleWinKey(value)) return;          // Desktop.Keys.cs (D2)
//   nach dem Tastenblock, vor dem Vollbildzweig:        if (HandleScreenshotKey(value)) return;   // Desktop.Screenshot.cs (D8)
//   nach dem Vollbild- und Zeigerfang-Zweig:            if (HandleContext(value)) return;         // Desktop.Context.cs (D4)
//                                                       if (HandleTray(value)) return;            // Desktop.Tray.cs (D5, D7): ersetzt Zeilen 505-514
// In Update: notices.Update(milliseconds); tooltip.Update(milliseconds, pointerX, pointerY, LabelAt);
//            bei geändertem Netzwerkzustand: NetworkChanged(alt, neu);  einmal nach der Anmeldung: ShowIntroIfNeeded();
// In Render (nach Fenstern und Leiste): notices.Draw(surface); tooltip.Draw(surface); contextMenu.Draw(surface);
// Beim Scheitern von OpenApplication wegen MaximumWindows: Notify("Es sind schon acht Fenster offen. Bitte zuerst eines schliessen.", error: true);

/// <summary>Text unter dem Zeiger für den Tooltip: „Start“, Name eines Starters, Fenstertitel, „Arbeitsfläche n“,
/// Netzwerkzustand, langes Datum über der Uhr; null außerhalb der Leiste.</summary>
internal string? LabelAt(int x, int y);                                         // D0 vollständig
public void Notify(string text, bool error = false);                            // D0 als Durchreicher an notices
internal UiRect ClockBounds { get; }                                            // D0: Fläche der Uhr rechts neben TrayBounds

// Graphics/DesktopTooltip.cs (D3)
internal sealed class DesktopTooltip(UiPainter painter)
{
    public const int DelayMilliseconds = 600;
    /// <summary>true, wenn sich die Anzeige geändert hat (dann neu zeichnen). Zeigt nach 600 ms Ruhe über demselben Text; verschwindet bei Bewegung auf anderen Text, bei null und bei jeder Taste oder jedem Klick (Hide).</summary>
    public bool Update(long milliseconds, int x, int y, Func<int, int, string?> labelAt);
    public bool Hide();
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

Story-Branch `feature/bedienbarkeit-d` von `feature/bedienbarkeit-g` (nach G1 und G2; D5 und D9 brauchen zusätzlich S0); jedes Paket auf
`feature/bedienbarkeit-d-<nr>` und per Merge zurück. Hosttests je Paket:
`dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| D0 | Vertrag, Einhängepunkte, `LabelAt`, `Notify` | `Input/InputEvent.cs`, `Graphics/Desktop.cs`, `Graphics/DisplayService.cs` (`introduce: true`), Hüllen `Graphics/Desktop.{Keys,Context,Tray,Screenshot,Intro}.cs`, `Graphics/DesktopTooltip.cs`, `Graphics/DesktopNotices.cs`, `Graphics/BmpWriter.cs`, `Apps/Intro/IntroApp.cs`, `Graphics/Window.cs`, `Graphics/WindowManager.cs` (Signaturen); `ProjektZeh.Tests/ProjektZeh.Tests.csproj` (neue Dateien unter `Graphics/`); neu `Tests/DesktopLabelTests.cs` | G1, G2 | – |
| D1 | Andocken und „Desktop zeigen“ in der Fensterverwaltung | `Graphics/WindowManager.cs`, `Graphics/Window.cs`, `Tests/WindowManagerTests.cs` | D0 | alle D |
| D2 | Win-Kürzel | `Graphics/Desktop.Keys.cs`, neu `Tests/DesktopWinKeyTests.cs` | D0, D1 | alle D |
| D3 | Tooltips | `Graphics/DesktopTooltip.cs`, neu `Tests/DesktopTooltipTests.cs` | D0 | alle D |
| D4 | Rechtsklickmenüs | `Graphics/Desktop.Context.cs`, neu `Tests/DesktopContextMenuTests.cs` | D0 | alle D |
| D5 | Netzwerk-Ausklapper mit Verweis auf die Einstellungen | `Graphics/Desktop.Tray.cs` (Netzwerkteil), neu `Tests/DesktopTrayTests.cs` | D0, S0 (S3 für die Zielseite) | alle D außer D7 |
| D7 | Meldungen und Verlauf (enthält D6: Meldung bei vollem Fensterlimit) | `Graphics/DesktopNotices.cs`, `Graphics/Desktop.Tray.cs` (Uhrteil, `NetworkChanged`), neu `Tests/DesktopNoticesTests.cs` | D5 (gleiche Teildatei) | alle D |
| D8 | Bildschirmfoto | `Graphics/BmpWriter.cs`, `Graphics/Desktop.Screenshot.cs`, ggf. `Storage/FileService.cs`, neu `Tests/BmpWriterTests.cs`, `Tests/DesktopScreenshotTests.cs` | D0 | alle D |
| D9 | Einführung | `Apps/Intro/IntroApp.cs`, `Graphics/Desktop.Intro.cs`, neu `Tests/IntroTests.cs` | D0, S0 (`IntroShown`) | alle D |
| DE | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md`, `Apps/Settings/ShortcutList.cs` (falls S11 gemergt) | Doku je Paket, Gast nach allen | – |
| DR | unabhängiges Review, dann PR | – | DE | – |

Nach D0 laufen D1, D3, D4, D8 gleichzeitig; D2 folgt auf D1, D7 auf D5. D6 aus der Übersicht ist in D0 (Aufruf) und D7 (Anzeige) aufgegangen.

### D0 – Vertrag und Einhängepunkte (zuerst, allein)

- `Desktop` wird `partial`. Die Einhängepunkte stehen wie im Vertrag; alle `Handle…`-Hüllen liefern `false`. Die bisherigen Zeilen 505-514 (Klick auf das Netzwerksymbol, Schließen des Ausklappers) ziehen unverändert nach `Desktop.Tray.cs`.
- `LabelAt` vollständig: Start → „Start“; Starter → `pinned[i].Name`; Fenster → `Window.Title`; Punkte → „Arbeitsfläche n“; Netzwerksymbol → `networkStatus.Text`; Uhr → Wochentag und Datum deutsch (Texte wie `DateWidget`).
- `Notify` reicht an `notices.Add` (leere Hülle bis D7). `OpenApplication` meldet das Fensterlimit über `Notify` statt still `false`.
- Schritt 1, im Gast (QEMU mit gefangener Tastatur und VMware): belegen, welche Tastencodes die linke und rechte Win-Taste liefern (serielles Protokoll einer Testausgabe in `CosmosInputService`, danach wieder entfernen). Weichen sie von 91/92 ab, die Werte im Vertrag anpassen; kommen sie gar nicht an, entfällt D2 bis auf Strg+Alt-Ersatzkürzel und die Entscheidung geht an Peter.
- Tests `DesktopLabelTests`: `LabelAt_MenuButton_IsStart`; `LabelAt_PinnedFiles_IsDateien`; `LabelAt_TaskWindow_IsWindowTitle`; `LabelAt_Pager2_IsArbeitsflaeche2`; `LabelAt_Clock_IsGermanLongDate` (feste Zeit `2026-01-02` → `Freitag, 2. Januar 2026`); `LabelAt_Desktop_IsNull`; `OpenNinthWindow_NotifiesOnce`.
- Abnahme: alle Golden-Bilder bitgleich; Hosttests grün; nativer Build und Recovery-Build.

### D1 – Andocken und „Desktop zeigen“

- `SnapWindow`: links `(0, 0, width / 2, height)`, rechts `(width - width / 2, 0, width / 2, height)`; danach `Application.Resize`. `IsMaximized` wird dabei `false`.
- Ziehen: endet ein Verschieben (nicht Größenändern, `edges == 0`) mit dem Zeiger bei `x <= 0` → links, `x >= width - 1` → rechts, `y <= 0` → `Maximize`. Ein angedocktes Fenster lässt sich an der Titelleiste greifen: Es bekommt sofort Breite und Höhe aus `RestoreBounds`, bleibt unter dem Zeiger (gleicher relativer Abstand in der Titelleiste) und `Snap = None`.
- `Maximize` eines angedockten Fensters behält die ursprünglichen `RestoreBounds`.
- `ToggleShowDesktop` wie im Vertrag; gemerkte Fenster verfallen bei `Add`, `Activate`, `CloseWindow`, `SwitchWorkspace`.
- `Resize` der Fensterverwaltung (Auflösungswechsel) legt angedockte Fenster auf die neue Hälfte.
- Tests `WindowManagerTests`: `Snap_Left_UsesLeftHalf_KeepsRestoreBounds`; `Snap_None_RestoresBounds`; `Snap_TooNarrowForMinimum_ReturnsFalse_Unchanged` (Breite 1024, Mindestbreite 640); `Snap_Fullscreen_Rejected`; `Drag_ReleaseAtLeftEdge_Snaps`; `Drag_ReleaseAtTop_Maximizes`; `Drag_SnappedWindowByTitle_RestoresSizeUnderPointer`; `Maximize_AfterSnap_ThenRestore_ReturnsToOriginalBounds`; `ScreenResize_KeepsSnapZone`; `ShowDesktop_MinimizesAll_ThenRestoresSameSet`; `ShowDesktop_AfterOpeningWindow_DoesNotRestore`; `ShowDesktop_OtherWorkspaceUntouched`.

### D2 – Win-Kürzel

- `HandleWinKey`: merkt Win gedrückt und ob währenddessen eine andere Taste kam. Loslassen ohne andere Taste → `ToggleMenu()`. Mit Win: E → `OpenFiles()`, D → `Windows.ToggleShowDesktop()`, I → `OpenSettings()`, Pfeil links/rechts → `Windows.SnapWindow(aktiv, Left/Right)`, Pfeil hoch → maximieren (falls nicht maximiert), Pfeil runter → angedockt oder maximiert: wiederherstellen, sonst minimieren.
- Scancodes: E = 18, D = 32, I = 23; Pfeile aus `PhysicalKey`.
- Alle Tastenereignisse der Win-Taste und der mit ihr gedrückten Kürzeltaste (auch das folgende `Text`-Ereignis) werden verbraucht (DE3). Im Vollbild und bei gesperrtem Desktop liefert die Methode `false` (DE2).
- `Reset` setzt den Win-Zustand zurück.
- Tests `DesktopWinKeyTests`: `WinAlone_TogglesMenu`; `WinThenE_OpensFiles_MenuStaysClosed`; `WinD_Twice_RestoresWindows`; `WinLeft_SnapsActiveWindow`; `WinDown_OnSnapped_Restores`; `WinDown_OnNormal_Minimizes`; `WinI_OpensSettings`; `Win_InFullscreen_GoesToWindow`; `WinE_DoesNotTypeEIntoFocusedTextBox`; `Reset_ClearsWinState` (Win gedrückt, Reset, Loslassen öffnet kein Menü); `AltF1_StillTogglesMenu`.

### D3 – Tooltips

- `DesktopTooltip` wie im Vertrag; Karte über `UiPainter.RoundFrame` (Radius 6), Text einzeilig, auf 60 Zeichen gekürzt.
- `Update` meldet nur beim Erscheinen und Verschwinden `true` (kein Neuzeichnen je Zeigerbewegung).
- Tests `DesktopTooltipTests`: `Appears_After600msOnSameLabel`; `MovingToOtherLabel_RestartsDelay`; `LeavingBar_Hides`; `Hide_OnKeyOrClick`; `Update_ReturnsTrueOnlyOnChange`; `Draw_StaysInsideScreen` (Zeiger am rechten Rand); `LongTitle_TruncatedTo60`.

### D4 – Rechtsklickmenüs

- `HandleContext` öffnet `UiPopupMenu` (G2) bei `PointerDown` mit rechter Taste, wenn weder Startmenü noch Vollbild offen ist:

| Ziel | Einträge |
| --- | --- |
| freie Desktopfläche (kein Fenster, kein Symbol) | „Hintergrund ändern“ → `OpenSettings("personalisierung")`; „Einstellungen“ → `OpenSettings()`; „Terminal öffnen“ → `OpenTerminal()` |
| Desktopsymbol | „Öffnen“; „Vom Desktop entfernen“ (vorhandene Logik aus `TogglePinned`) |
| Fenstersymbol in der Leiste | „Minimieren“ oder „Wiederherstellen“ (`Windows.ToggleTask`); „Schließen“ (`Windows.RequestClose`) |
| Starter in der Leiste | „Öffnen“ |

- Solange das Menü offen ist, bekommt es alle Eingaben (wie im Startmenü); Esc schließt es vor allem anderen (`Desktop.cs:488` um das neue Menü ergänzen). Ein Rechtsklick in ein Fenster geht weiter an das Fenster.
- Bis S0 gemergt ist, ruft „Hintergrund ändern“ `OpenSettings()` ohne Seite.
- Tests `DesktopContextMenuTests`: `RightClick_Desktop_OpensThreeEntries`; `RightClick_Window_GoesToWindow_NoMenu`; `RightClick_TaskButton_Close_AsksEditorWithDraft` (Editor mit Entwurf zeigt seine Rückfrage); `RightClick_TaskButton_Minimize_ThenLabelIsRestore`; `RightClick_Icon_Remove_UpdatesShortcuts`; `Escape_ClosesContextMenu_StaysOnDesktop`; `ClickOutside_ClosesWithoutAction`; `MenuAtScreenEdge_StaysVisible`.

### D5 – Netzwerk-Ausklapper mit Verweis

- Der Ausklapper wächst auf 320 × 156 px und bekommt einen `UiButton` „Netzwerkeinstellungen“. Klick darauf: Ausklapper zu, `OpenSettings("netzwerk")`. Ein Klick in den Ausklapper außerhalb des Knopfs lässt ihn offen; ein Klick daneben schließt ihn wie bisher.
- Der Knopf erscheint nur, wenn `OpenSettings` die Seite zeigen kann (Administrator und S3 vorhanden); sonst bleibt der Ausklapper wie heute.
- Tests `DesktopTrayTests`: `TrayClick_TogglesFlyout`; `FlyoutButton_OpensNetworkPage`; `FlyoutButton_HiddenForNormalUser`; `ClickInsideFlyout_KeepsItOpen`; `ClickOutside_Closes`.

### D7 – Meldungen und Verlauf

- `DesktopNotices` wie im Vertrag. `Notify` reiht ein; `Update` zeigt die nächste Meldung, wenn die vorige 5 s stand.
- Quellen (alle im Desktop): Fensterlimit (aus D0); `NetworkChanged`: Verbindung verloren („Netzwerk: Keine Verbindung“), Verbindung hergestellt („Netzwerk: Verbunden, IPv4 …“), nicht beim ersten Lesen nach dem Start; Fehler einer Energieaktion (`RunPower`, zusätzlich zu `SetMenuStatus`); abgelehnter Start einer Paket-App (`Desktop.cs:227`).
- Klick auf die Uhr (`ClockBounds`) klappt den Verlauf auf (Zeit `HH:mm` und Text, neueste oben); ein Klick daneben oder Esc schließt ihn.
- Sitzungswechsel (`SyncSession`) leert Warteschlange und Verlauf.
- Tests `DesktopNoticesTests`: `Add_ShowsImmediately_HidesAfter5s`; `Add_Two_SecondFollowsFirst`; `Add_SameTextTwice_OnlyOnce`; `Add_NinthQueued_DropsOldestQueued`; `History_KeepsLastTen_NewestFirst`; `Text_LongerThan120_Truncated`; `NetworkLost_Notifies`; `NetworkFirstSample_DoesNotNotify`; `ClockClick_TogglesHistory`; `Logout_ClearsHistory`; `Update_ReturnsTrueOnlyOnChange`.

### D8 – Bildschirmfoto

- `HandleScreenshotKey`: Strg+Alt+P (Scancode 25, ohne Wiederholung). Kopiert `scene` (ohne Zeiger), kodiert mit `BmpWriter.Encode` und schreibt über einen `FileJob` nach `<Benutzerverzeichnis>/Bildschirmfoto-JJJJMMTT-HHMMSS.bmp`; danach `Notify("Bildschirmfoto gespeichert: <Name>")` oder die Fehlermeldung. Läuft schon ein Foto, wird der Tastendruck verworfen.
- Geschrieben wird mit dem vorhandenen `FileService.WriteBytes(path, data)` (intern, `Storage/FileService.cs:562`). Schritt 1: belegen, dass es Rechte prüft wie `WriteText`; der Dateiname enthält die Sekunde, ein vorhandenes Ziel wird vorher abgelehnt statt ersetzt.
- Speicher: ein Puffer von `Breite × Höhe × 3 + 54` Byte je Foto (1920 × 1080: rund 6,2 MB), keine dauerhafte Zuteilung.
- Tests `BmpWriterTests`: `Encode_2x2_HeaderAndPadding` (Größe 70 Byte, `BM`, 24 Bit); `Encode_ThenWallpaperDecode_RoundTripsPixels` (3 × 2, Alpha wird deckend); `Encode_ZeroSize_Throws`.
- Tests `DesktopScreenshotTests`: `CtrlAltP_WritesBmpIntoHome_AndNotifies`; `CtrlAltP_WhileBusy_Ignored`; `Write_Denied_NotifiesError_NoFile`; `Screenshot_ExcludesPointer`; `CtrlAltP_WhenLocked_DoesNothing`.

### D9 – Einführung

- `IntroApp`: ein Fenster (640 × 480) mit festem Text in einem `UiScrollView` (Startmenü, Win- und Alt-Kürzel, Arbeitsflächen, F4/Esc zur Textshell, Verweis auf „Tastenkürzel“ in den Einstellungen), `UiCheckBox` „Beim nächsten Anmelden wieder zeigen“ (anfangs aus) und „Schließen“.
- `ShowIntroIfNeeded`: nur mit `introduce`, einmal je Anmeldung, wenn `!Preferences.Settings.IntroShown`. Beim Schließen `Preferences.Apply(Settings with { IntroShown = !wiederZeigen })`.
- Zusätzlicher Eintrag „Einführung“ in der Programmliste des Startmenüs.
- Schlägt das Speichern fehl (kein `/data`), erscheint die Einführung beim nächsten Anmelden erneut; das ist hinnehmbar.
- Tests `IntroTests`: `FirstLogin_WithIntroduce_OpensIntro`; `WithoutIntroduce_NeverOpens` (Standard der Hosttests); `Close_SavesIntroShown`; `CheckboxKeepShowing_DoesNotSaveFlag`; `SecondLogin_AfterShown_DoesNotOpen`; `MenuEntry_OpensIntroAnyTime`.

### DE – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`, Abschnitt „Desktop und Fenster“: Andocken, Win-Kürzel mit dem Hinweis DE1, Rechtsklickmenüs, Meldungen, Strg+Alt+P, Einführung.
- Gast, QEMU zuerst, dann VMware: jedes Kürzel; Andocken per Maus und Tastatur bei 1024 × 768 und 1920 × 1080; Rechtsklick auf Fläche, Symbol, Leiste; Netzwerk im Gast trennen und verbinden (Meldung); neuntes Fenster; Bildschirmfoto auf einer **Kopie** des Datenimages, Datei danach im Dateimanager; Einführung beim ersten Anmelden eines neuen Kontos; Esc/F4 zur Textshell und zurück mit offenem Menü, Tooltip und Verlauf.
- Recovery-Build bauen und starten (Anzeigeänderung). Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Die Win-Taste erreicht den Gast nur, wenn der Host sie durchlässt (DE1).
- Kein Andocken in Vierteln, kein Andocken über Arbeitsflächen hinweg.
- Bildschirmfotos sind BMP (unkomprimiert); PNG bräuchte einen Kompressor im Kernel.
- Meldungen aus Programmen (Paket-Apps, Shell) gibt es nicht; nur der Desktop meldet.
- Offen bis zur Gastprüfung in D0: die tatsächlichen Codes der Win-Tasten.
