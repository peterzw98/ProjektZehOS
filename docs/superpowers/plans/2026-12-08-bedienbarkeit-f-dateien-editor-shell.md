# Bedienbarkeit, Gruppe F: Dateien, Editor, Shell (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md). Stand 8. Dezember 2026. Zeilenangaben beziehen sich auf
`origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031). Entwurf, nichts gebaut oder im Gast geprüft.

## Ziel

Der Dateimanager kann kopieren, einfügen, in den Papierkorb legen, Dateien anlegen, sortieren und volle Ordner löschen. Der Editor bekommt
Strg+S/O, Rückgängig, Suchen und einen Dateidialog. Die Shell bekommt `rm -r`, `cp -r`, `help <Befehl>` und dauerhafte Aliase.
Bilder (BMP) und das Handbuch lassen sich im System ansehen.

Nicht im Umfang: Mehrfachauswahl, „Öffnen mit“, Ordner verschieben, Ordner im Papierkorb, Ersetzen im Editor, Zeilennummern,
Texte über 65.536 Zeichen, PNG, Skripte und Variablen in der Shell, Rechte-Dialog (`grant` bleibt Shell).

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Kopieren, Verschieben | nur reguläre Dateien; vorhandenes Ziel wird abgelehnt; Verschieben nimmt die Rechte mit (`PrepareMove`) | `Storage/FileService.cs:814-870` |
| Löschen | `DeleteFile`, `DeleteDirectory` (nie rekursiv, `Directory.Delete(…, false)`); schützt das Arbeitsverzeichnis; prüft Schreibrecht auf Eintrag und Elternordner | `FileService.cs:960-986` |
| Abbruch | jede Operation prüft `operationToken`, den `FileJob` über `BeginOperation` setzt; je `FileService` ein `FileJob` | `FileService.cs:51-71`, `Storage/FileJob.cs` |
| Weitere Dienste | `Touch`, `GetFileSize`, `GetDirectorySize`, `FindEntries` (höchstens 1024), `ListDirectory`, `CreateDirectory`, `ReadBytes`, intern `WriteBytes` | `FileService.cs:133,304,562,752,988,1016,1053,1107` |
| Grenzen | `MaximumTextLength = 65536`, `MaximumExt2DirectoryEntries = 65535` | `FileService.cs:18,21` |
| Dateimanager | Pfadfeld (editierbar), Orte, Liste, Vorschau (Text), Knöpfe Zurück/Vor/Hoch/Öffnen/Bearbeiten/Ordner neu/Umbenennen/Löschen; F2, F5, Entf, Rücktaste; Umbenennen nur für Dateien; Löschen zweistufig über die Statuszeile; genau ein vorgemerkter Auftrag | `Apps/FileManager/FileManagerApp.cs:22,85-95,118-132,412-503` |
| Editor | Pfadfeld, Dokument (`UiTextBox` mehrzeilig, 65.536 Zeichen), F2 speichert, F3 öffnet, Rückfrage beim Schließen | `Apps/TextEditor/TextEditorApp.cs:45-58,82-83,177` |
| Textpuffer | Einfügen, Löschen, Cursor; kein Rückgängig | `Input/TextBuffer.cs` |
| Shell | `cp`, `mv`, `rm` („niemals rekursiv“), `rmdir`; `help` listet alles und übergeht Argumente; `alias` und Verlauf sind sitzungslokal und werden bei Kontowechsel geleert; kein `unalias` | `Shell/FileShellCommands.cs:27-34`, `Shell/ShellService.cs:211-216`, `Shell/ShellFeatures.cs:17-41,253-270` |
| Bilder | `WallpaperImage.Decode` (BMP 24/32 Bit, höchstens 4 Megapixel), `Fit` | `Graphics/WallpaperImage.cs:9,56-64` |
| Handbuch | `docs/handbuch/BEDIENUNG.md`, rund 46 KB; eingebettete Ressourcen funktionieren im Kernel (`TlsRoots`); virtuelle Dateien liefert `VirtualTree` (`/proc`, `/sys`, `/dev`) | `Network/TlsRoots.cs:62`, `Storage/Virtual/VirtualTree.cs` |
| Native Programme schließen | `NativeWindowApp.RequestClose` liefert immer `true` und meldet dem Programm das Schließen; ob der Prozess endet, ist nicht belegt. `LinuxWait.KillProcess(pid, signal)` gibt es | `Apps/Native/NativeWindowApp.cs:343-366`, `Processes/LinuxWait.cs:145` |
| Tastenbelegung | Die Kürzel hängen am Scancode, nicht am Zeichen. Auf der deutschen Tastatur liegt **Z auf Scancode 21 und Y auf 44** | `Input/GermanKeyboard.cs`, `UI/UiPanel.cs:57` (Strg+A = 30) |
| Tests | `FileServiceTests`, `SecuredFileServiceTests`, `FileManagerTests`, `FileManagerJobTests`, `TextEditorJobTests`, `ShellServiceTests`, Golden `editor-notiz` | `ProjektZeh.Tests/` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| FE1 | Rekursives Kopieren und Löschen entsteht einmal im `FileService` aus den vorhandenen Einzeloperationen; Shell und Dateimanager nutzen es | Claude | Jede Datei und jeder Ordner durchläuft dieselbe Rechteprüfung wie heute. |
| FE2 | Ein rekursiver Auftrag ist nicht atomar: Bei Fehler oder Abbruch bleibt der bis dahin erreichte Stand; die Meldung nennt die Zahl der erledigten Einträge | Claude | Kein Zurückrollen; das wäre bei vollem Laufwerk selbst fehleranfällig. |
| FE3 | Neue Funktionen des Dateimanagers liegen im Rechtsklickmenü der Liste und auf Tasten; die Knopfleiste bleibt wie sie ist | Claude | Bei 800 px ist kein Platz für weitere Knöpfe. |
| FE4 | Der Papierkorb nimmt nur Dateien auf und liegt je Benutzer unter `<Benutzerverzeichnis>/.Papierkorb` | Claude | Ordner lassen sich nicht verschieben; sie werden nach Rückfrage endgültig gelöscht (F6). |
| FE5 | Dauerhaft werden nur Aliase, kein Verlauf und keine Startdatei | Claude | Der Verlauf kann Geheimnisse in Argumenten enthalten; eine Startdatei führte bei jeder Anmeldung Befehle aus. |
| FE6 | BMP-Anzeige in der Vorschau des Dateimanagers statt eines eigenen Programms; das Handbuch als virtuelle Datei im vorhandenen Editor | Claude, offen für Peter | Keine neuen Kernel-Apps („Neue Apps sind Pakete“). |
| FE7 | Rückgängig: Strg+Z (Scancode 21), Wiederholen: Strg+Y (Scancode 44) | Claude | Entspricht der Beschriftung der deutschen Tastatur. |

## Vertrag

Paket F0 legt die Hüllen und Einhängepunkte an; danach arbeiten die Pakete laut Tabelle nebeneinander.

```csharp
// Storage/FileService.cs (F1)
internal const int MaximumTreeEntries = 10000, MaximumTreeDepth = 32;
/// <summary>Zählt Dateien und Ordner unterhalb von path (ohne path selbst). Fehler bei mehr als MaximumTreeEntries oder tiefer als MaximumTreeDepth.</summary>
public ResultObject<int> CountTree(string? path);
/// <summary>Kopiert einen Ordner samt Inhalt. Abgelehnt ohne Änderung: Quelle ist kein Ordner, Ziel existiert, Ziel liegt in der Quelle,
/// Baum über den Grenzen. Danach je Eintrag CreateDirectory bzw. CopyFile. Liefert die Zahl der angelegten Einträge;
/// bei Fehler oder Abbruch steht sie in der Meldung („… nach N Einträgen“).</summary>
public ResultObject<int> CopyTree(string? source, string? target);
/// <summary>Löscht einen Ordner samt Inhalt, tiefste Einträge zuerst, über DeleteFile und DeleteDirectory. Abgelehnt ohne Änderung:
/// kein Ordner, Arbeitsverzeichnis oder dessen Elternordner, Wurzel eines Laufwerks, ein Benutzerverzeichnis, Baum über den Grenzen.</summary>
public ResultObject<int> DeleteTree(string? path);

// Apps/FileManager/FileManagerApp.cs (F0): partial; Einhängepunkte
//   Handle: Rechtsklick in die Liste wählt den Eintrag und öffnet contextMenu (UiPopupMenu, G2) mit ContextItems();
//           vor der Tastenbehandlung: if (HandleShortcut(value)) return;
//   ShowPreview: vor dem Textweg: if (TryShowImage(entry)) return;
//   NameMode erhält NewFile.
private List<(string Label, Action Run)> ContextItems();      // F0: Öffnen, Bearbeiten, Umbenennen, Löschen; Pakete hängen an
private partial bool HandleShortcut(InputEvent value);          // FileManagerApp.Shortcuts.cs; F0 leer
private partial bool TryShowImage(FileEntry entry);             // FileManagerApp.Image.cs; F0 false

// Apps/FileManager/FileClipboard.cs (F3)
/// <summary>Ein gemerkter Eintrag für Kopieren/Ausschneiden zwischen Dateimanager-Fenstern; gilt nur für die Anmeldung, in der er gesetzt wurde.</summary>
internal static class FileClipboard
{
    public static void Set(string path, bool isDirectory, bool cut, int generation);
    public static (string Path, bool IsDirectory, bool Cut)? Get(int generation);   // null bei anderer Anmeldung
    public static void Clear();
}
/// <summary>Freier Name im Zielordner: „name.txt“, „name (Kopie).txt“, „name (Kopie 2).txt“ … bis 99, danach Fehler.</summary>
internal static string FileManagerApp.FreeName(string directory, string name, Func<string, bool> exists);

// Apps/FileManager/Trash.cs (F4)
internal sealed class Trash(FileService files, string home)
{
    public const string FolderName = ".Papierkorb", IndexName = ".index";
    public string Directory { get; }                                             // <home>/.Papierkorb
    public bool Covers(string path);                                             // Datei unterhalb von home, nicht im Papierkorb selbst
    public ResultErr Put(string path);                                           // legt den Ordner bei Bedarf an, MoveFile auf freien Namen, Zeile im Index
    public ResultObject<TrashEntry[]> List();                                    // Index ohne Einträge, deren Datei fehlt
    public ResultErr Restore(string name);                                       // MoveFile zurück; abgelehnt, wenn der alte Ort belegt ist oder sein Ordner fehlt
    public ResultErr Delete(string name);                                        // endgültig
    public ResultObject<int> Empty();                                            // endgültig, liefert die Zahl
}
internal readonly record struct TrashEntry(string Name, string OriginalPath, DateTime DeletedUtc);
// Index: je Zeile name|ursprünglicher Pfad|UTC-Zeit (ISO 8601); '|' und Zeilenumbrüche in Namen werden abgelehnt.

// Input/TextBuffer.cs (F8)
public const int MaximumUndoSteps = 256, MaximumUndoCharacters = 262144;
public bool CanUndo { get; }
public bool CanRedo { get; }
public bool Undo();                                                              // stellt Text, Cursor und Markierung vor dem Schritt her
public bool Redo();
// Aufeinanderfolgendes Tippen ohne Cursorsprung zählt als ein Schritt, bis ein Leerraumzeichen folgt. SetText leert beide Stapel.

// UI/UiTextBox.cs
public void Undo();  public void Redo();                                         // F8; nichts bei readOnly
public void Select(int start, int length);                                       // F9; bringt die Stelle ins Bild
public (int Line, int Column) CursorPosition { get; }                            // F7; beide ab 1, gezählt in Textzeilen, nicht in umbrochenen Zeilen

// Apps/FileManager/FilePicker.cs (F10)
/// <summary>Dateiauswahl als Karte über dem Fensterinhalt; solange IsOpen gilt, bekommt nur sie Eingaben. Nutzt den FileJob des Besitzers.</summary>
internal sealed class FilePicker(FileService files, FileJob job, UiPainter painter)
{
    public bool IsOpen { get; }
    /// <param name="save">true: Namensfeld und „Speichern“; vorhandene Dateien werden nicht stillschweigend gewählt (Rückfrage im Besitzer).</param>
    /// <param name="extension">z. B. ".bmp"; null zeigt alle Dateien. Ordner erscheinen immer.</param>
    public void Open(string directory, bool save, string suggestedName, string? extension, Action<string> chosen);
    public void Cancel();
    public bool Handle(InputEvent value);
    public void Update();                                                        // holt Ergebnisse des FileJob ab
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active);   // Karte min(640, width - 32) x min(440, height - 32)
}

// Shell/ShellService.cs, Shell/ShellFeatures.cs (F13)
// help [Befehl]: mit Argument nur Verwendung und Beschreibung dieses Befehls; unbekannt → NotFound „Unbekannter Befehl: <Name>“.
// unalias <Name>: entfernt einen Alias. alias/unalias schreiben <Benutzerverzeichnis>/.zehos-aliases (je Zeile Name=Befehl Argumente);
// nach An- oder Ummeldung der Shell wird die Datei einmal gelesen (höchstens 32 gültige Zeilen, ungültige übersprungen).
```

## Arbeitspakete

Story-Branch `feature/bedienbarkeit-f` von `feature/bedienbarkeit-g`; jedes Paket auf `feature/bedienbarkeit-f-<nr>` und per Merge zurück.
Hosttests je Paket: `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| F0 | Vertrag und Einhängepunkte im Dateimanager | `Apps/FileManager/FileManagerApp.cs`, Hüllen `FileManagerApp.{Shortcuts,Image,Clipboard,Trash,Create,Delete}.cs`, `FileClipboard.cs`, `Trash.cs`, `FilePicker.cs`; Signaturen in `Storage/FileService.cs`; `Tests/FileManagerTests.cs` | G2 | F1, F2, F13 |
| F1 | Rekursives Zählen, Kopieren, Löschen | `Storage/FileService.cs`, `Tests/FileServiceTests.cs`, `Tests/SecuredFileServiceTests.cs` | – (Signaturen selbst anlegen, falls F0 fehlt) | alle |
| F2 | Shell `rm -r`, `cp -r` | `Shell/FileShellCommands.cs`, `Tests/ShellServiceTests.cs`, `docs/handbuch/BEDIENUNG.md` | F1 | alle |
| F3 | Dateimanager: Kopieren, Ausschneiden, Einfügen | `FileManagerApp.Clipboard.cs`, `FileClipboard.cs`, neu `Tests/FileManagerClipboardTests.cs` | F0, F1 | F4, F5, F7–F14 |
| F4 | Dateimanager: Papierkorb | `FileManagerApp.Trash.cs`, `Trash.cs`, neu `Tests/TrashTests.cs`, `Tests/FileManagerTrashTests.cs` | F0, G5 | F3, F5, F7–F14 |
| F5 | Dateimanager: neue Datei, Sortieren, Eigenschaften | `FileManagerApp.Create.cs`, neu `Tests/FileManagerCreateTests.cs` | F0 | F3, F4, F7–F14 |
| F6 | Dateimanager: volle Ordner löschen | `FileManagerApp.Delete.cs`, neu `Tests/FileManagerDeleteTreeTests.cs` | F0, F1, F4, G5 | F3, F5, F7–F14 |
| F7 | Editor: Strg+S/O, Zeile und Spalte | `Apps/TextEditor/TextEditorApp.cs`, `UI/UiTextBox.cs` (`CursorPosition`), `Tests/TextEditorJobTests.cs` | G7 | F1–F6, F11–F14 |
| F8 | Rückgängig, Wiederholen | `Input/TextBuffer.cs`, `UI/UiTextBox.cs`, `UI/UiPanel.cs`, `Tests/TextBufferTests.cs` | F7 (gleiche Datei `UiTextBox.cs`) | F1–F6, F11–F14 |
| F9 | Editor: Suchen | `Apps/TextEditor/TextEditorApp.cs`, `UI/UiTextBox.cs` (`Select`), neu `Tests/TextEditorSearchTests.cs` | F8 | F1–F6, F11–F14 |
| F10 | Dateidialog | `Apps/FileManager/FilePicker.cs`, `Apps/TextEditor/TextEditorApp.cs`, neu `Tests/FilePickerTests.cs`; nach S0 zusätzlich `Apps/Settings/Pages/PersonalizationPage.cs` | F0, F9 | F1–F6, F11–F14 |
| F11 | BMP in der Vorschau | `FileManagerApp.Image.cs`, neu `Tests/FileManagerImageTests.cs` | F0 | alle |
| F12 | Handbuch im System | `ProjektZeh/ProjektZeh.csproj` (Ressource), `Storage/Virtual/VirtualTree.cs`, Quelle der virtuellen Dateien (`CosmosSystemFiles` bzw. deren plattformunabhängiger Teil), `Graphics/Desktop.cs` (Eintrag „Hilfe“), neu `Tests/HandbookTests.cs` | D0 (wegen `Desktop.cs`) | alle |
| F13 | Shell: `help <Befehl>`, `unalias`, dauerhafte Aliase | `Shell/ShellService.cs`, `Shell/ShellFeatures.cs`, `Tests/ShellServiceTests.cs`, `docs/handbuch/BEDIENUNG.md` | F2 (gleiche Testdatei und Handbuchtabelle) | alle |
| F14 | Taskmanager: Beenden erzwingen | `Apps/TaskManager/TaskManagerApp.cs`, ggf. `Apps/Native/NativeWindowApp.cs`, Tests des Taskmanagers | – | alle |
| FE | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md`, `Apps/Settings/ShortcutList.cs` (falls S11 gemergt) | Doku je Paket, Gast nach allen | – |
| FR | unabhängiges Review, dann PR | – | FE | – |

Sofort starten können F1 und F14; nach G2 auch F0. Nach F0 und F1 laufen F3, F4, F5, F11 gleichzeitig, daneben die Editor-Kette F7 → F8 → F9 → F10 und die Shell-Kette F2 → F13.

### F0 – Vertrag (klein, zuerst)

- `FileManagerApp` wird `partial`; `ContextItems()` liefert die vier vorhandenen Aktionen; das Menü zeichnet die App zuletzt in ihrer `Draw` (Bereich = Fensterinhalt). Solange es offen ist, bekommt es alle Eingaben; Esc schließt es (`CapturesEscape` ist dann `true`).
- `NameMode.NewFile` anlegen (ohne Wirkung).
- Tests `FileManagerTests`: `RightClick_OnEntry_SelectsItAndOpensMenu`; `RightClick_OnEmptyArea_OpensMenuWithoutSelectionActions`; `Menu_Escape_ClosesMenu_NotWindow`; `Menu_Delete_UsesExistingTwoStepPrompt`.
- Abnahme: bestehende Dateimanager-Tests unverändert grün.

### F1 – Rekursives Zählen, Kopieren, Löschen

- Alle drei laufen **nicht** als Ganzes unter `StorageLock`; sie rufen die vorhandenen öffentlichen Einzeloperationen (`ListDirectory`, `CreateDirectory`, `CopyFile`, `DeleteFile`, `DeleteDirectory`), die je für sich sperren, Rechte prüfen und `operationToken` beachten.
- Vorab `CountTree`; über den Grenzen wird nichts angefasst.
- Verknüpfungen (Symlinks) werden nicht verfolgt: Ein Eintrag, der weder reguläre Datei noch Ordner ist, bricht `CopyTree` mit Fehler ab und wird von `DeleteTree` als Datei gelöscht.
- „Wurzel eines Laufwerks“ und „Benutzerverzeichnis“: Schritt 1 des Pakets bestimmt die vorhandene Quelle dafür (`SystemPaths`, `AccountService.Home`, Mountprüfung des Pfadwächters) und nutzt sie; es entsteht keine zweite Liste von Pfaden.
- Eintragsgrenze des Ziels (`EnsureDirectoryEntryAvailable…`) greift über `CopyFile`/`CreateDirectory` von selbst.
- Tests `FileServiceTests`: `CountTree_NestedFolders_CountsFilesAndFolders` (2 Ordner, 3 Dateien → 5); `CountTree_OverLimit_Fails`; `CopyTree_CopiesStructureAndContent`; `CopyTree_TargetExists_Rejected_NothingCreated`; `CopyTree_TargetInsideSource_Rejected`; `CopyTree_SourceIsFile_Rejected`; `CopyTree_Cancelled_ReportsCount_LeavesPartialTarget`; `DeleteTree_RemovesEverything_ReturnsCount`; `DeleteTree_ContainsWorkingDirectory_Rejected_NothingDeleted`; `DeleteTree_DepthOverLimit_Rejected`; `DeleteTree_Cancelled_LeavesRest`.
- Tests `SecuredFileServiceTests`: `CopyTree_UnreadableFileInside_FailsAtThatFile`; `DeleteTree_ForeignFileInside_Fails_ForeignFileStays`; `DeleteTree_HomeDirectory_Rejected`; `CopyTree_Result_OwnedByActor`.
- Abnahme zusätzlich im Gast auf einer **Kopie** des Datenimages: Ordner mit 200 Dateien kopieren und löschen, während ein zweites Terminal bedienbar bleibt; Abbruch mit Strg+C.

### F2 – Shell `rm -r`, `cp -r`

- `rm -r <Verzeichnis>` → `files.DeleteTree`; `cp -r <Quelle> <Ziel>` → `files.CopyTree`. Ohne `-r` bleibt alles wie heute, auch die Ablehnung anderer Schalter. Ausgabe: `N Eintraege geloescht.` bzw. `N Eintraege kopiert.`.
- Beschreibungstexte der Befehle und die Tabelle im Handbuch anpassen („niemals rekursiv“ entfällt).
- Tests `ShellServiceTests`: `RmR_DeletesTree_PrintsCount`; `Rm_WithoutR_OnDirectory_StillFails`; `RmR_OnFile_Fails`; `RmRf_UnknownSwitch_Rejected`; `CpR_CopiesTree`; `CpR_TargetExists_Fails`; `RmR_RunsAsFileWork_ShellStaysResponsive` (wie die bestehenden `UsesFiles`-Tests).

### F3 – Dateimanager: Kopieren, Ausschneiden, Einfügen

- Menü und Tasten: Strg+C (46), Strg+X (45), Strg+V (47), nur wenn die Liste den Fokus hat. Ausschneiden nur für Dateien.
- Einfügen in den angezeigten Ordner auf `FreeName`: Datei kopiert → `CopyFile`; Datei ausgeschnitten → `MoveFile`, danach `FileClipboard.Clear()`; Ordner kopiert → `CopyTree`. Alles über den vorhandenen Weg `Write(...)` (ein `FileJob`, Neuladen danach).
- In `/proc`, `/sys`, `/dev` ist Einfügen gesperrt (`ReadOnlyMessage`).
- Tests: `Copy_ThenPaste_SameFolder_CreatesKopie`; `Paste_Twice_CreatesKopie2`; `Cut_ThenPaste_MovesFile_ClearsClipboard`; `Cut_OnFolder_Rejected`; `Copy_Folder_PasteUsesCopyTree`; `Paste_AfterRelogin_NothingToPaste`; `Paste_InVirtualLocation_Rejected`; `Paste_SourceGone_ShowsServiceError`; `CtrlC_WithFocusInPathBox_CopiesTextNotFile` (G7 greift, nicht F3).

### F4 – Dateimanager: Papierkorb

- `Trash` wie im Vertrag; alle Schritte über `FileService` (Rechte bleiben über `MoveFile` erhalten).
- Entf auf einer Datei, die `Covers` erfüllt: sofort in den Papierkorb, Status „In den Papierkorb gelegt: <Name>“. Umschalt+Entf und alle anderen Fälle: der bisherige zweistufige Weg (endgültig).
- Ort „Papierkorb“ in der Orteliste (nur mit Benutzerverzeichnis). In dieser Ansicht zeigt die Liste Name, ursprünglichen Ort, Datum; das Menü bietet „Wiederherstellen“, „Endgültig löschen“, „Papierkorb leeren“ (die beiden letzten über `UiConfirm`).
- Schlägt `Put` fehl (Laufwerk voll, Eintragsgrenze), erscheint der Fehler; es wird **nicht** ersatzweise endgültig gelöscht.
- Tests `TrashTests`: `Put_MovesFile_WritesIndexLine`; `Put_SameNameTwice_SecondGetsFreeName`; `Put_OutsideHome_NotCovered`; `Put_FileInsideTrash_NotCovered`; `Restore_MovesBack_RemovesIndexLine`; `Restore_OriginalPlaceTaken_Rejected_FileStaysInTrash`; `Restore_OriginalFolderGone_Rejected`; `List_SkipsEntriesWithMissingFile`; `Empty_DeletesAll_ReturnsCount`; `Put_NameWithPipe_Rejected`; `Put_KeepsOwnerRights` (gesicherter Dienst).
- Tests `FileManagerTrashTests`: `Delete_FileInHome_GoesToTrash_NoPrompt`; `ShiftDelete_AsksTwice_DeletesPermanently`; `Delete_FileOutsideHome_UsesTwoStepPrompt`; `TrashPlace_ListsEntries`; `Empty_Cancelled_KeepsFiles`; `Put_Fails_ShowsError_FileStays`.

### F5 – Dateimanager: neue Datei, Sortieren, Eigenschaften

- „Neue Datei“ (Menü): Namenseingabe wie „Ordner neu“, dann `files.Touch(target)`; vorhandener Name wird abgelehnt (vorher `ListDirectory`-Stand der Ansicht prüfen, der Dienst bleibt maßgeblich).
- „Sortieren nach“: Name (Standard), Größe, Typ; Ordner immer zuerst; die Wahl gilt für das Fenster. Sortiert wird die geladene Ansicht, ohne Plattenzugriff.
- „Eigenschaften“: Statuszeile mit Pfad, Art, Größe; für Ordner zusätzlich Zahl der Einträge und Summe über `GetDirectorySize` als `FileJob` („Berechne ...“, abbrechbar mit Esc).
- Tests: `NewFile_CreatesEmptyFile_SelectsIt`; `NewFile_ExistingName_Rejected`; `NewFile_InvalidName_Rejected`; `Sort_BySize_FoldersFirst_ThenAscending`; `Sort_ByType_GroupsByExtension`; `Sort_KeepsSelectionOnSameEntry`; `Properties_File_ShowsSize`; `Properties_Folder_ShowsCountAndSum`.

### F6 – Dateimanager: volle Ordner löschen

- Löschen eines Ordners: zuerst `CountTree` als `FileJob`. 0 Einträge → bisheriger Weg (`DeleteDirectory`). Sonst `UiConfirm` (als `danger`): „Ordner <Name> mit N Einträgen endgültig löschen? Das lässt sich nicht rückgängig machen.“, dann `DeleteTree`. Ergebnis mit Zahl in der Statuszeile; ein Teilerfolg nennt die Zahl und den Fehler.
- Tests: `Delete_EmptyFolder_AsBefore`; `Delete_FullFolder_AsksWithCount`; `Delete_FullFolder_Confirmed_RemovesTree`; `Delete_FullFolder_Cancelled_KeepsTree`; `Delete_FullFolder_PartialFailure_ShowsCountAndError`; `Delete_FolderOverLimit_ShowsLimitMessage_NoPrompt`.

### F7 – Editor: Strg+S/O, Zeile und Spalte

- Der Editor merkt sich Strg aus `KeyDown`/`KeyUp` (zurückgesetzt bei `Reset`); Strg+S (31) → `Save()`, Strg+O (24) → `Load()`; F2 und F3 bleiben.
- Statuszeile rechts: `Zeile 12, Spalte 5` aus `document.CursorPosition`.
- Tests: `CtrlS_Saves`; `CtrlO_Loads`; `CtrlS_DoesNotInsertS`; `CtrlS_Repeat_SavesOnce`; `CursorPosition_AfterTwoLines_IsLine3Column1`; `CursorPosition_CountsTextLines_NotWrappedRows`; Golden `editor-notiz` neu erzeugen und ansehen.

### F8 – Rückgängig, Wiederholen

- `TextBuffer` führt zwei Stapel von Schritten (Position, entfernter Text, eingefügter Text, Cursor und Anker davor). Grenzen `MaximumUndoSteps` und `MaximumUndoCharacters`: Beim Überschreiten fällt der älteste Schritt weg.
- `UiPanel`: Strg+Z (21) → `box.Undo()`, Strg+Y (44) → `box.Redo()` für das fokussierte Textfeld.
- Der Editor zählt als geändert, sobald sich der Text vom gespeicherten Stand unterscheidet; Rückgängig bis zum gespeicherten Stand macht ihn wieder „unverändert“ nur, wenn die bestehende Prüfung das schon so vergleicht (sonst unverändert lassen).
- Tests `TextBufferTests`: `Undo_RestoresTextAndCursor`; `Redo_ReappliesStep`; `Typing_Word_IsOneStep`; `Typing_AfterSpace_StartsNewStep`; `Undo_OfSelectionReplace_RestoresSelection`; `NewEdit_ClearsRedo`; `SetText_ClearsBothStacks`; `StepLimit_DropsOldest` (257 Schritte → 256 rückgängig); `CharacterLimit_DropsOldest`; `Undo_OnEmptyStack_ReturnsFalse`.
- Abnahme im Gast: Strg+Z und Strg+Y auf der deutschen Tastatur (FE7).

### F9 – Editor: Suchen

- Strg+F (33) blendet unter dem Pfadfeld eine Suchzeile ein (`UiTextBox`, 128 Zeichen); Enter sucht vorwärts, Umschalt+Enter rückwärts, Esc schließt und gibt den Fokus an das Dokument. Vergleich mit `StringComparison.OrdinalIgnoreCase`, am Ende wird von vorn weitergesucht.
- Treffer: `document.Select(start, length)`; Status „Treffer i von n“ oder „Nicht gefunden“. Solange die Suchzeile offen ist, gilt `CapturesEscape`.
- Tests: `CtrlF_OpensSearchRow`; `Enter_SelectsFirstMatchAfterCursor`; `Enter_Again_NextMatch_ThenWraps`; `ShiftEnter_SearchesBackwards`; `Search_IgnoresCase`; `Search_NotFound_ShowsMessage_KeepsCursor`; `Escape_ClosesSearch_NotDesktop`; `Search_EmptyText_DoesNothing`.

### F10 – Dateidialog

- `FilePicker` wie im Vertrag: Pfadzeile, „Hoch“, Liste (Ordner zuerst), im Speichermodus Namensfeld, „Abbrechen“ und „Öffnen“/„Speichern“. Doppelklick oder Enter auf einen Ordner wechselt hinein, auf eine Datei wählt sie.
- Editor: „Öffnen“ (Knopf, F3, Strg+O) zeigt den Dialog im Ordner der aktuellen Datei; das Pfadfeld bleibt zum Tippen (Enter im Pfadfeld lädt wie bisher). „Speichern“ bei neuer Datei ohne geänderten Pfad zeigt den Dialog im Speichermodus; wählt der Benutzer eine vorhandene Datei, fragt der Editor nach (`UiConfirm`).
- Der Dialog nutzt den `FileJob` des Editors; während eines laufenden Auftrags öffnet er nicht („… läuft noch“).
- Nach S0: Knopf „Durchsuchen“ neben dem Bildpfad der Seite Personalisierung, Filter `.bmp`.
- Tests `FilePickerTests`: `Open_ListsFoldersFirst`; `Enter_OnFolder_Navigates`; `Up_AtRoot_Stays`; `Filter_Bmp_HidesOtherFiles_KeepsFolders`; `Choose_File_CallsBackWithFullPath_Closes`; `Save_EmptyName_Disabled`; `Cancel_CallsNothing`; `WhileOpen_ConsumesInput`; `UnreadableFolder_ShowsError_StaysInPlace`.
- Tests Editor: `Open_ViaDialog_LoadsChosenFile`; `SaveNew_ExistingTarget_AsksBeforeOverwrite`.

### F11 – BMP in der Vorschau

- `TryShowImage`: Endet der Name auf `.bmp` (ohne Beachtung der Großschreibung) und ist die Datei höchstens `DesktopPreferences.MaximumImageBytes` (16 MiB) groß, liest ein `FileJob` sie über `ReadBytes`, `WallpaperImage.Decode` wandelt, und die Vorschaufläche zeigt das Bild eingepasst (`ImageFit`), darunter `Breite × Höhe`. Fehler von `Decode` erscheinen als Text in der Vorschau.
- Der Puffer der eingepassten Vorschau wird nur bei neuer Auswahl oder Größenänderung neu berechnet, nicht je Bild.
- Tests: `Bmp_Selected_ShowsImageAndSize`; `Bmp_Invalid_ShowsDecodeError`; `Bmp_TooLarge_ShowsLimitMessage_NoRead`; `Txt_Selected_StillShowsText`; `Bmp_SelectionChangesWhileLoading_ShowsOnlyLatest`.

### F12 – Handbuch im System

- `docs/handbuch/BEDIENUNG.md` und `APPS.md` als `EmbeddedResource`; virtuelle Dateien `/sys/doc/bedienung.md` und `/sys/doc/apps.md`, für alle lesbar. Beim Lesen werden Zeichen ersetzt, die die Schrift nicht hat (`„`, `“` → `"`; `–` → `-`; `…` → `...`; `×` → `x`).
- Startmenü-Eintrag „Hilfe“ öffnet den Editor mit `/sys/doc/bedienung.md`. Speichern scheitert dort mit der vorhandenen Meldung für nur lesbare Orte.
- Schritt 1: belegen, dass der Editor virtuelle Pfade lädt (`ReadTextOrVirtual`) und wie groß die Datei ist. Über 65.536 Zeichen wird je Abschnitt (`##`) eine eigene virtuelle Datei erzeugt und „Hilfe“ öffnet den Dateimanager in `/sys/doc`.
- Tests `HandbookTests`: `VirtualDoc_Listed_UnderSysDoc`; `VirtualDoc_ReadableByNormalUser`; `VirtualDoc_ContainsNoCharacterAbove255`; `VirtualDoc_WithinTextLimit`; `HelpEntry_OpensEditorWithHandbook`; `Save_IntoSysDoc_Fails`.
- Abnahme: nativer Build (Ressource im ISO), Größe des ISO vorher und nachher nennen.

### F13 – Shell: `help <Befehl>`, `unalias`, dauerhafte Aliase

- `help` ohne Argument wie bisher; mit einem Argument die eine Zeile `Verwendung - Beschreibung` des Befehls (Vergleich `OrdinalIgnoreCase`); mehr als ein Argument → Verwendungsfehler.
- `unalias <Name>`; `alias` ohne Argumente listet wie bisher. Der Text „sitzungslokal“ in der Beschreibung entfällt.
- Speichern nur mit Benutzerverzeichnis und über den `FileService` der Shell; ein Schreibfehler meldet sich als Warnung, der Alias gilt trotzdem für die Sitzung. Lesen einmal nach `SyncIdentity` mit neuer Anmeldung; Fehler beim Lesen lassen die Shell ohne Aliase starten.
- Aliase auf gesperrte Befehle bleiben wirkungslos, weil die Berechtigung beim Ausführen geprüft wird (bestehendes Verhalten; ein Test belegt es).
- Tests `ShellServiceTests`: `Help_WithCommand_PrintsOnlyThatCommand`; `Help_UnknownCommand_NotFound`; `Help_TwoArguments_UsageError`; `Unalias_RemovesAlias`; `Unalias_Unknown_Fails`; `Alias_PersistsAcrossShellRestart`; `Alias_File_InvalidLines_Skipped`; `Alias_File_MoreThan32_OnlyFirst32`; `Alias_WriteFails_WarnsButKeepsSessionAlias`; `Alias_OtherUser_DoesNotSeeIt`; `Alias_ToDeniedCommand_StillDenied`.

### F14 – Taskmanager: Beenden erzwingen

- Schritt 1, im Gast: ein natives Programm starten, das auf Schließen nicht reagiert (Testprogramm mit Endlosschleife ohne Ereignisabfrage), im Taskmanager „Schließen“ wählen und belegen, ob der Prozess endet (`lbprobe ps` im Testbau oder serielles Protokoll).
- Endet er: nur Handbuch ergänzen, keine Codeänderung. Endet er nicht: Knopf „Beenden erzwingen“ für Fenster nativer Programme, der nach `UiConfirm` den Prozess über den vorhandenen Weg (`LinuxWait.KillProcess`) beendet und das Fenster schließt.
- Tests (nur im zweiten Fall): `ForceQuit_OnlyForNativeWindows`; `ForceQuit_Confirmed_KillsOnce_ClosesWindow`; `ForceQuit_Cancelled_DoesNothing`.

### FE – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`: Abschnitt „Dateibetrachter, Texteditor“ und die Befehlstabellen; Grenzen aus FE2 und FE4.
- Gast auf einer **Kopie** des Datenimages, QEMU zuerst, dann VMware: Kopieren/Einfügen von Datei und Ordner; Papierkorb mit Wiederherstellen und Leeren; voller Ordner löschen und abbrechen; Editor mit allen Kürzeln; Dateidialog; BMP-Vorschau; Hilfe; `rm -r`, `cp -r`, Alias nach Neustart. Danach das Image mit den vorhandenen Prüfwerkzeugen auf Schäden prüfen.
- Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Rekursive Aufträge sind nicht atomar (FE2) und auf 10.000 Einträge und 32 Ebenen begrenzt.
- Ordner lassen sich weder verschieben noch in den Papierkorb legen.
- Der Papierkorb belegt weiter Platz, bis er geleert wird; er wird nicht automatisch geleert.
- Der Editor bleibt bei 65.536 Zeichen; Suchen ohne Ersetzen.
- Offen bis zu den „Schritt 1“-Prüfungen: Quelle für Laufwerkswurzeln und Benutzerverzeichnisse (F1), Größe des Handbuchs (F12), Prozessende nach dem Schließen (F14).
