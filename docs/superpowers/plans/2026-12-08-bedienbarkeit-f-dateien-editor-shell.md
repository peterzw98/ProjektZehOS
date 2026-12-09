# Bedienbarkeit, Gruppe F: Dateien, Editor, Shell (Plan)

Teil von [Bedienbarkeit: Übersicht](2026-12-08-bedienbarkeit-plan.md). Stand 8. Dezember 2026. Zeilenangaben beziehen sich auf
`origin/feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031). Entwurf, nichts gebaut oder im Gast geprüft; ein unabhängiger Agent hat
den Plan gegen den Code gelesen, seine Befunde sind eingearbeitet.

## Ziel

Der Dateimanager kann kopieren, einfügen, in den Papierkorb legen, Dateien anlegen, sortieren und volle Ordner löschen. Der Editor bekommt
Strg+S/O, Rückgängig, Suchen und einen Dateidialog. Die Shell bekommt `rm -r`, `cp -r`, `help <Befehl>` und dauerhafte Aliase.
Bilder (BMP) und das Handbuch lassen sich im System ansehen.

Nicht im Umfang: Mehrfachauswahl, „Öffnen mit“, Ordner verschieben, Ordner im Papierkorb, Ersetzen im Editor, Zeilennummern,
Texte über 65.536 Zeichen, PNG, Skripte und Variablen in der Shell, Rechte-Dialog (`grant` bleibt Shell), ein Knopf „Beenden erzwingen“
(siehe Befund: Schließen beendet hängende Programme schon).

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Kopieren, Verschieben | nur reguläre Dateien (Sonderdateien lehnt `isRegularFile` ab); vorhandenes Ziel wird abgelehnt; Verschieben nimmt die Rechte mit (`PrepareMove`) | `Storage/FileService.cs:814-870` |
| Löschen | `DeleteFile`, `DeleteDirectory` (nie rekursiv); schützt das Arbeitsverzeichnis des Dienstes; prüft Schreibrecht auf Eintrag und Elternordner; entfernt den Rechteeintrag | `FileService.cs:960-986` |
| Rechte je Eintrag | Jeder neue Eintrag ruft `RegisterCreated` und schreibt dabei die **ganze Rechtedatei** neu; scheitert das Speichern, sperrt `Lock()` den Dateizugriff aller Konten bis zum Neuladen. Die Datei fasst je nach Pfadlänge einige tausend bis rund 10.000 Einträge für alle Benutzer zusammen (1 Mi Zeichen). Ein gebündeltes Muster gibt es für Übernahmen (`RegisterAdopted`) | `FileService.cs:982,1203-1213`, `Security/FileAccessControl.cs:86,221-231`, `Security/AccountService.cs:20-22` |
| Auflisten | `FileEntry` hat nur `Path` und `IsDirectory`; `ListDirectory` folgt Verknüpfungen (eine Verknüpfung auf einen Ordner erscheint als Ordner). Nur `FindEntries` erkennt und überspringt Verknüpfungen (`ReparsePoint`). Unter der Verwaltungswurzel lehnt der Pfadwächter Verknüpfungen ab | `Storage/FileEntry.cs:3`, `FileService.cs:151-175,1075,1096`, `Security/PathGuard.cs:17-33` |
| Geschützte Orte | Benutzerverzeichnis: `FileAccessControl.IsAccountHome(path, ownerId)`; Verwaltungswurzel: `access.RootDirectory`; ohne Rechteverwaltung gibt es im Hostcode keine Mountliste | `Security/AccountService.cs:114,419`, `Storage/SystemPaths.cs:51,60` |
| Abbruch | jede Operation prüft `operationToken`, den `FileJob` über `BeginOperation` setzt; je `FileService` ein `FileJob`; `CurrentDirectory` gehört dem laufenden Auftrag | `FileService.cs:51-71`, `Storage/FileJob.cs`, `Apps/FileManager/FileManagerApp.cs:52` |
| Weitere Dienste | `Touch`, `GetFileSize`, `GetDirectorySize`, `FindEntries` (höchstens 1024), `ListDirectory`, `CreateDirectory`, `ReadBytes`, intern `WriteBytes` (ersetzt) | `FileService.cs:133,304,562,752,988,1016,1053,1107` |
| Grenzen | `MaximumTextLength = 65536` (auch für `WriteText`), `MaximumExt2DirectoryEntries = 65535` | `FileService.cs:18,21` |
| Namen | Namen mit führendem Punkt sind erlaubt; das Präfix `.zehos-` und das Zeichen `|` sind für Benutzerpfade gesperrt. Der Dateimanager und `ls` zeigen Punktdateien | `Security/PathComponent.cs:15-18`, `Security/FileAccessControl.cs:94,125-135` |
| Dateimanager | Pfadfeld (editierbar), Orte, Liste, Vorschau (`UiTextBox`, in `Draw` der Hauptdatei gezeichnet), Knöpfe Zurück/Vor/Hoch/Öffnen/Bearbeiten/Ordner neu/Umbenennen/Löschen; F2, F5, Entf, Rücktaste; Umbenennen nur für Dateien; Löschen zweistufig über die Statuszeile; genau ein vorgemerkter Auftrag; `RefreshActions` sperrt Aktionen an virtuellen Orten | `Apps/FileManager/FileManagerApp.cs:22,33,85-95,118-132,260,279,412-503` |
| Rechtsklick in Listen | `UiPanel` leitet nur linke `PointerDown` per Trefferprüfung weiter, ein rechter Klick geht an das fokussierte Steuerelement; `UiList` reagiert nur auf links und hat kein `IndexAt`; `UiPanel.control` ist privat | `UI/UiPanel.cs:44,72-91`, `UI/UiList.cs:56` |
| Editor | Pfadfeld, Dokument (`UiTextBox` mehrzeilig, 65.536 Zeichen), F2 speichert, F3 öffnet, Rückfrage beim Schließen; `IsDirty` vergleicht den Text mit dem gespeicherten Stand; lädt auch virtuelle Pfade (`ReadTextOrVirtual`) | `Apps/TextEditor/TextEditorApp.cs:40,45-58,82-83,102,177` |
| Textpuffer | Einfügen, Löschen, Cursor; kein Rückgängig. Auch `LineEditor` (Textshell, Terminals) und die Terminalsuche nutzen ihn | `Input/TextBuffer.cs`, `Input/LineEditor.cs:10`, `Apps/Terminal/TerminalWorkspaceApp.cs:42` |
| Shell | `cp`, `mv`, `rm` („niemals rekursiv“), `rmdir`; `help` listet alles und übergeht Argumente. Aliase und Verlauf sind sitzungslokal und werden beim Kontowechsel in `SyncIdentity` geleert (das auch ein Worker über `History` auslöst); Alias-Zeilen stehen nicht im Verlauf, weil ein Alias auf einen sensiblen Befehl zeigen kann (`login`, `logout`, `passwd`, `user`, `security`); kein `unalias` | `Shell/FileShellCommands.cs:27-34`, `Shell/ShellService.cs:211-216`, `Shell/ShellFeatures.cs:17-41,99,186-211,253-270` |
| Bilder | `WallpaperImage.Decode` (BMP 24/32 Bit, höchstens 4 Megapixel); `WallpaperImage.Fit` füllt beschnitten; `ImageFit.Fit` rechnet die seitentreue Zielgröße | `Graphics/WallpaperImage.cs:9,56-75`, `Graphics/ImageFit.cs:12-19` |
| Handbuch | `BEDIENUNG.md` 46.360 Byte, `APPS.md` 20.812 Byte (beide unter 65.536 Zeichen). Virtuelle Dateien: Knoten in `VirtualTree`, Inhalte aus `CosmosSystemFiles.Produce` (nicht im Hostbuild), dem `FileService` als `virtualSource` gegeben; `/proc/log` ist nur für Administratoren. Eingebettete Ressourcen funktionieren im Kernel und im Testprojekt (`cacert.pem`) | `Storage/Virtual/VirtualTree.cs:27-42`, `Runtime/CosmosSystemFiles.cs:22`, `Kernel.cs:191`, `Network/TlsRoots.cs:62`, `ProjektZeh.Tests/ProjektZeh.Tests.csproj:171` |
| Native Programme schließen | Schließen des Fensters meldet es dem Programm; reagiert es nicht, bekommt der ganze Lauf nach 5 s SIGTERM und nach weiteren 2 s SIGKILL (serielle Zeilen `LINUXRUN WINDOW SIGTERM/SIGKILL`) | `Apps/Native/NativeWindowApp.cs:343-366`, `Runtime/CosmosLinuxRun.cs:788-791,931,975-996` |
| Tastenbelegung | Kürzel hängen am Scancode: S = 31, O = 24, F = 33, C = 46, X = 45, V = 47; auf der deutschen Tastatur liegt **Z auf 21 und Y auf 44**. Mit Strg entsteht kein Textzeichen | Cosmos `DEStandardLayout`; siehe Plan G |
| Tests | `FileServiceTests`, `SecuredFileServiceTests`, `FileManagerTests`, `FileManagerJobTests`, `TextEditorJobTests`, `ShellFeatureTests`, `FileShellCommandsTests`, `UiTests` (Textpuffer und Textfeld), Golden `editor-notiz`, `menue-*` | `ProjektZeh.Tests/` |

## Entscheidungen

| Nr. | Entscheidung | Wer | Folge |
| --- | --- | --- | --- |
| FE1 | Rekursives Kopieren und Löschen entsteht einmal im `FileService` aus den vorhandenen Einzeloperationen; Shell und Dateimanager nutzen es | Claude | Jede Datei und jeder Ordner durchläuft dieselbe Rechteprüfung wie heute. |
| FE2 | Ein rekursiver Auftrag ist nicht atomar: Bei Fehler oder Abbruch bleibt der bis dahin erreichte Stand; die Meldung nennt die Zahl der erledigten Einträge. Jeder Eintrag speichert die Rechtedatei neu | Claude | Kein Zurückrollen. Die Grenze liegt deshalb bei 300 Einträgen (anfangs 500, in F2 nach Gastmessung gesenkt), und vorab wird der Platz in der Rechtedatei geprüft. |
| FE3 | Neue Funktionen des Dateimanagers liegen im Rechtsklickmenü der Liste und auf Tasten; die Knopfleiste bleibt wie sie ist | Claude | Bei 800 px ist kein Platz für weitere Knöpfe. |
| FE4 | Der Papierkorb nimmt nur Dateien auf, höchstens 400, und liegt je Benutzer sichtbar unter `<Benutzerverzeichnis>/.Papierkorb` | Claude | Ordner lassen sich nicht verschieben; sie werden nach Rückfrage endgültig gelöscht (F6). Der Index ist eine Textdatei mit der Grenze von 65.536 Zeichen. |
| FE5 | Dauerhaft werden nur Aliase, kein Verlauf und keine Startdatei; Aliase auf sensible Befehle bleiben sitzungslokal | Claude | Der Verlauf kann Geheimnisse in Argumenten enthalten; eine Startdatei führte bei jeder Anmeldung Befehle aus. |
| FE6 | BMP-Anzeige in der Vorschau des Dateimanagers statt eines eigenen Programms; das Handbuch als virtuelle Datei im vorhandenen Editor | Claude, von Peter bestätigt (8. Dezember) | Keine neuen Kernel-Apps („Neue Apps sind Pakete“). |
| FE7 | Rückgängig: Strg+Z (Scancode 21), Wiederholen: Strg+Y (Scancode 44) | Claude | Entspricht der Beschriftung der deutschen Tastatur. |
| FE8 | Das Rechtsklickmenü des Dateimanagers zeichnet die App selbst und bleibt innerhalb des Fensters (anders als die Menüs des Desktops, Plan G GE3) | Claude | Kein neuer Weg von Apps zum Desktop; am Fensterrand wird das Menü hineingeschoben. |
| FE9 | Rückgängig gibt es nur in Textfeldern der Oberfläche, nicht in Eingabezeilen der Shell | Claude, nach der Gegenprüfung | `LineEditor` führt kein Protokoll und belegt dafür keinen Speicher. |

## Vertrag

Paket F0 legt die Hüllen und Einhängepunkte des Dateimanagers an; F1 allein die Signaturen im `FileService`.

```csharp
// Storage/FileService.cs (F1)
internal const int MaximumTreeEntries = 300, MaximumTreeDepth = 32;
/// <summary>Zählt Dateien und Ordner unterhalb von path (ohne path selbst). Fehler bei mehr als MaximumTreeEntries, tiefer als
/// MaximumTreeDepth oder wenn der Baum eine Verknüpfung oder Sonderdatei enthält.</summary>
public ResultObject<int> CountTree(string? path);
/// <summary>Kopiert einen Ordner samt Inhalt. Abgelehnt ohne Änderung: Quelle ist kein Ordner, Ziel existiert, Ziel liegt in der Quelle,
/// Baum über den Grenzen oder mit Verknüpfung/Sonderdatei, zu wenig Platz in der Rechtedatei. Danach je Eintrag CreateDirectory bzw.
/// CopyFile mit absoluten Pfaden. Liefert die Zahl der angelegten Einträge; bei Fehler oder Abbruch steht sie in der Meldung („… nach N Einträgen“).</summary>
public ResultObject<int> CopyTree(string? source, string? target);
/// <summary>Löscht einen Ordner samt Inhalt, tiefste Einträge zuerst, über DeleteFile und DeleteDirectory. Abgelehnt ohne Änderung:
/// kein Ordner; Arbeitsverzeichnis des Dienstes oder dessen Elternordner; "/"; access.RootDirectory; ein Benutzerverzeichnis
/// (access.IsAccountHome); Baum über den Grenzen oder mit Verknüpfung/Sonderdatei.</summary>
public ResultObject<int> DeleteTree(string? path);

// UI/UiList.cs (F0)
public int IndexAt(int x, int y);                               // -1 außerhalb der Einträge

// Apps/FileManager/FileManagerApp.cs (F0): partial; Einhängepunkte, alle in F0 gesetzt
//   Handle, vor panel.Handle:  Strg- und Umschaltzustand führen (KeyDown/KeyUp, Reset);
//                              offenes contextMenu bekommt alles; rechter PointerDown in der Liste: list.Select(list.IndexAt(...)),
//                              contextMenu.Open(ContextItems(), …, Fensterinhalt);
//                              if (HandleShortcut(value, control, shift)) return;
//   CapturesEscape: zusätzlich contextMenu.IsOpen
//   Orteliste:        places um ExtraPlaces() ergänzt; Auswahl eines solchen Ortes ruft LoadExtraPlace(id)
//   Nach dem Laden:   OrderEntries(ref entries, ref sizes) vor list.SetItems
//   Namenseingabe:    NameMode.NewFile; CommitName ruft für NewFile CommitNewFile(target)
//   Löschen:          DeleteSelected und Entf rufen zuerst if (TryDeleteToTrash(entry, shift) || TryDeleteTree(entry)) return;
//   Vorschau:         ShowPreview ruft zuerst if (TryShowImage(entry)) return;  Draw ruft nach der Textvorschau DrawPreviewImage(surface, bounds)
//   Menü:             ContextItems() beginnt mit Öffnen, Bearbeiten, Umbenennen, Löschen (mit denselben Sperren wie RefreshActions) und
//                     hängt MoreContextItems(list) an
// Hüllen in Teildateien (alle ohne Wirkung): HandleShortcut (Shortcuts.cs), ExtraPlaces/LoadExtraPlace/TryDeleteToTrash (Trash.cs),
// OrderEntries/CommitNewFile (Create.cs), TryDeleteTree (Delete.cs), TryShowImage/DrawPreviewImage (Image.cs), MoreContextItems (je Paket ein Abschnitt).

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
    public const string FolderName = ".Papierkorb", IndexName = "index.txt";
    public const int MaximumEntries = 400;
    public string Directory { get; }                                             // <home>/.Papierkorb
    public bool Covers(string path);                                             // Datei unterhalb von home, nicht im Papierkorb selbst
    /// <summary>Legt den Ordner bei Bedarf an; schreibt zuerst die Indexzeile, verschiebt dann mit MoveFile auf einen freien Namen;
    /// scheitert das Verschieben, wird die Zeile wieder entfernt. Bei MaximumEntries: Fehler „Papierkorb voll, bitte leeren.“</summary>
    public ResultErr Put(string path);
    public ResultObject<TrashEntry[]> List();                                    // Index ohne Einträge, deren Datei fehlt
    public ResultErr Restore(string name);                                       // MoveFile zurück; abgelehnt, wenn der alte Ort belegt ist oder sein Ordner fehlt
    public ResultErr Delete(string name);                                        // endgültig
    public ResultObject<int> Empty();                                            // endgültig, liefert die Zahl
    internal static TrashEntry? ParseLine(string line);                          // name|ursprünglicher Pfad|UTC-Zeit (ISO 8601); defekte Zeilen null
}
internal readonly record struct TrashEntry(string Name, string OriginalPath, DateTime DeletedUtc);

// Input/TextBuffer.cs (F8)
// Konstruktor: TextBuffer(int maximumLength, bool multiline = false, bool undo = false); UiTextBox setzt undo, LineEditor nicht.
public const int MaximumUndoSteps = 256, MaximumUndoCharacters = 262144;
public bool CanUndo { get; }
public bool CanRedo { get; }
public bool Undo();                                                              // stellt Text, Cursor und Markierung vor dem Schritt her
public bool Redo();
// Aufeinanderfolgendes Tippen ohne Cursorsprung zählt als ein Schritt, bis ein Leerraumzeichen folgt. SetText leert beide Stapel.

// UI/UiTextBox.cs
public (int Line, int Column) CursorPosition { get; }                            // F7; beide ab 1, gezählt in Textzeilen, nicht in umbrochenen Zeilen
public void Undo();  public void Redo();                                         // F8; nichts bei readOnly
public void Select(int start, int length);                                       // F9; bringt die Stelle ins Bild

// Apps/FileManager/FilePicker.cs (F10)
/// <summary>Dateiauswahl als Karte über dem Fensterinhalt; solange IsOpen gilt, bekommt nur sie Eingaben (der Besitzer meldet CapturesEscape).
/// Nutzt den FileService und den FileJob des Besitzers.</summary>
internal sealed class FilePicker(FileService files, FileJob job, UiPainter painter)
{
    public bool IsOpen { get; }
    /// <param name="save">true: Namensfeld und „Speichern“; ob eine vorhandene Datei ersetzt wird, fragt der Besitzer.</param>
    /// <param name="extension">z. B. ".bmp"; null zeigt alle Dateien. Ordner erscheinen immer.</param>
    public void Open(string directory, bool save, string suggestedName, string? extension, Action<string> chosen);
    public void Cancel();
    public bool Handle(InputEvent value);
    public void Update();                                                        // holt Ergebnisse des FileJob ab
    public void Draw(PixelSurface surface, int x, int y, int width, int height, bool active);   // Karte min(640, width - 32) x min(440, height - 32)
}

// Storage/Virtual/HandbookFiles.cs (F12; plattformunabhängig)
internal static class HandbookFiles
{
    public const string Directory = "/sys/doc";
    public static readonly string[] Names;                                       // "bedienung.md", "apps.md"
    /// <summary>Text der eingebetteten Ressource; Zeichen außerhalb der Schrift ersetzt („ “ → ", – → -, … → ..., × → x). null bei unbekanntem Pfad.</summary>
    public static string? Read(string path);
}

// Shell/ShellService.cs, Shell/ShellFeatures.cs (F13)
// help [Befehl]: mit Argument nur Verwendung und Beschreibung dieses Befehls; unbekannt → NotFound „Unbekannter Befehl: <Name>“.
// unalias <Name>: entfernt einen Alias. alias/unalias schreiben <Benutzerverzeichnis>/.aliases (je Zeile Name=Befehl Argumente);
// gelesen wird auf der Hauptschleife beim ersten ExecuteLine nach einer An- oder Ummeldung (höchstens 32 gültige Zeilen, ungültige übersprungen).
// Aliase, deren Ziel IsSensitiveCommand erfüllt, werden nicht gespeichert.
```

## Arbeitspakete

Ein gemeinsamer Story-Branch `feature/bedienbarkeit` von `master` für alle vier Gruppen (siehe Übersicht); jedes Paket auf
`feature/bedienbarkeit-f<nr>` und per Merge zurück. Stellen im Code nach Namen suchen: Die Zeilenangaben gelten für `b83ed2b6e` und verschieben sich mit jedem Merge. Hosttests je Paket: `dotnet test ProjektZeh.Tests/ProjektZeh.Tests.csproj --configuration Release -warnaserror`.

| Paket | Inhalt | Dateien | Nach | Nebeneinander mit |
| --- | --- | --- | --- | --- |
| F0 | Vertrag und Einhängepunkte im Dateimanager | `Apps/FileManager/FileManagerApp.cs`, `UI/UiList.cs`, Hüllen `FileManagerApp.{Shortcuts,Image,Trash,Create,Delete}.cs`, `FileClipboard.cs`, `Trash.cs`, `FilePicker.cs`; `ProjektZeh.Tests/FileManagerTests.cs` | G2 | F1, F2, F13 |
| F1 | Rekursives Zählen, Kopieren, Löschen | `Storage/FileService.cs`, `ProjektZeh.Tests/FileServiceTests.cs`, `SecuredFileServiceTests.cs` | – | alle |
| F2 | Shell `rm -r`, `cp -r` | `Shell/FileShellCommands.cs`, `ProjektZeh.Tests/FileShellCommandsTests.cs`, `docs/handbuch/BEDIENUNG.md` | F1 | alle |
| F3 | Dateimanager: Kopieren, Ausschneiden, Einfügen | `FileManagerApp.Shortcuts.cs`, `FileClipboard.cs`, neu `ProjektZeh.Tests/FileManagerClipboardTests.cs` | F0, F1 | F4, F5, F7–F13 |
| F4 | Dateimanager: Papierkorb | `FileManagerApp.Trash.cs`, `Trash.cs`, neu `ProjektZeh.Tests/TrashTests.cs`, `FileManagerTrashTests.cs` | F0, G5 | F3, F5, F7–F13 |
| F5 | Dateimanager: neue Datei, Sortieren, Eigenschaften | `FileManagerApp.Create.cs`, neu `ProjektZeh.Tests/FileManagerCreateTests.cs` | F0 | F3, F4, F7–F13 |
| F6 | Dateimanager: volle Ordner löschen | `FileManagerApp.Delete.cs`, neu `ProjektZeh.Tests/FileManagerDeleteTreeTests.cs` | F0, F1, G5 | F3–F5, F7–F13 |
| F7 | Editor: Strg+S/O, Zeile und Spalte | `Apps/TextEditor/TextEditorApp.cs`, `UI/UiTextBox.cs` (`CursorPosition`), `ProjektZeh.Tests/TextEditorJobTests.cs`, Golden `editor-notiz` | G7 | F1–F6, F11–F13 |
| F8 | Rückgängig, Wiederholen | `Input/TextBuffer.cs`, `UI/UiTextBox.cs`, `UI/UiPanel.cs`, `ProjektZeh.Tests/UiTests.cs` | F7 (gleiche Datei `UiTextBox.cs`), G6 (gleiche Datei `UiPanel.cs`) | F1–F6, F11–F13 |
| F9 | Editor: Suchen | `Apps/TextEditor/TextEditorApp.cs`, `UI/UiTextBox.cs` (`Select`), neu `ProjektZeh.Tests/TextEditorSearchTests.cs` | F8 | F1–F6, F11–F13 |
| F10 | Dateidialog | `Apps/FileManager/FilePicker.cs`, `Apps/TextEditor/TextEditorApp.cs`, neu `ProjektZeh.Tests/FilePickerTests.cs`; nach S0 zusätzlich `Apps/Settings/Pages/PersonalizationPage.cs` | F0, F9, G5 | F1–F6, F11–F13 |
| F11 | BMP in der Vorschau | `FileManagerApp.Image.cs`, neu `ProjektZeh.Tests/FileManagerImageTests.cs` | F0 | alle |
| F12 | Handbuch im System | `ProjektZeh/ProjektZeh.csproj` und `ProjektZeh.Tests/ProjektZeh.Tests.csproj` (Ressourcen), neu `Storage/Virtual/HandbookFiles.cs`, `Storage/Virtual/VirtualTree.cs`, `Runtime/CosmosSystemFiles.cs`, `Graphics/Desktop.cs` (Eintrag „Hilfe“ in `applications`), Golden `menue-*`, neu `ProjektZeh.Tests/HandbookTests.cs` | D9 (gleiche Stelle in `Desktop.cs`) | alle |
| F13 | Shell: `help <Befehl>`, `unalias`, dauerhafte Aliase | `Shell/ShellService.cs`, `Shell/ShellFeatures.cs`, `ProjektZeh.Tests/ShellFeatureTests.cs`, `docs/handbuch/BEDIENUNG.md` | F2 (Handbuchtabelle); SK, falls es läuft (gleiche Datei `ShellService.cs`) | alle |
| FE | Handbuch und Gastprüfung | `docs/handbuch/BEDIENUNG.md`, `Apps/Settings/ShortcutList.cs` (falls S11 gemergt) | Doku je Paket, Gast nach allen | – |
| FR | unabhängiges Review, dann PR | – | FE | – |

Sofort starten kann F1; nach G2 auch F0. Nach F0 und F1 laufen F3, F4, F5, F6, F11 gleichzeitig, daneben die Editor-Kette F7 → F8 → F9 → F10 und die Shell-Kette F2 → F13.
F14 aus der Übersicht entfällt als Paket (siehe Befund); FE trägt den Satz ins Handbuch nach und bestätigt das Verhalten im Gast.

### F0 – Vertrag (klein, zuerst)

- `FileManagerApp` wird `partial`; alle Einhängepunkte aus dem Vertrag stehen in der Hauptdatei, die Hüllen tun nichts. `UiList.IndexAt` wie in `UiTileGrid`.
- Das Menü zeichnet die App zuletzt in ihrer `Draw` (Bereich = Fensterinhalt, FE8). Solange es offen ist, bekommt es alle Eingaben; Esc schließt es (`CapturesEscape`).
- An virtuellen Orten (`/proc`, `/sys`, `/dev`) gelten im Menü dieselben Sperren wie in `RefreshActions` (Zeile 260).
- Tests `FileManagerTests`: `RightClick_OnEntry_SelectsItAndOpensMenu`; `RightClick_OnEmptyArea_OpensMenuWithoutSelectionActions`; `RightClick_WithFocusInPathBox_StillHitsList`; `Menu_Escape_ClosesMenu_NotWindow`; `Menu_Delete_UsesExistingTwoStepPrompt`; `Menu_InVirtualLocation_HasNoWriteActions`; `UiList_IndexAt_RespectsScrollOffset`.
- Abnahme: bestehende Dateimanager-Tests unverändert grün.

### F1 – Rekursives Zählen, Kopieren, Löschen

- Die drei Methoden laufen **nicht** als Ganzes unter `StorageLock`; sie rufen die vorhandenen öffentlichen Einzeloperationen (`CreateDirectory`, `CopyFile`, `DeleteFile`, `DeleteDirectory`), die je für sich sperren, Rechte prüfen und `operationToken` beachten.
- Auflisten über eine interne Schleife wie in `FindEntries` (Attribute mit `ReparsePoint`, Pause zwischen Abschnitten), nicht über `ListDirectory`: Verknüpfungen und Sonderdateien brechen `CountTree` ab, damit auch `CopyTree` und `DeleteTree` vor jeder Änderung.
- Quelle und Ziel werden einmal zu Beginn aufgelöst (`ResolvePath`); danach arbeiten alle Schritte mit absoluten Pfaden.
- Vorab `CountTree`; über den Grenzen wird nichts angefasst. `CopyTree` prüft zusätzlich, dass die Rechtedatei Platz für `Einträge × (Länge des längsten Zielpfads + 64)` Zeichen hat; sonst Ablehnung mit „Rechtedatenbank hat nicht genug Platz“. Ohne Rechteverwaltung (`access == null`) entfällt die Prüfung.
- `DeleteTree` prüft die Grenzen selbst noch einmal (der Baum kann sich seit einem Zählen des Aufrufers geändert haben) und lehnt die geschützten Orte aus dem Vertrag ab; ohne Rechteverwaltung nur `/` und Pfade ohne Elternordner.
- Eintragsgrenze des Ziels (`EnsureDirectoryEntryAvailable…`) greift über `CopyFile`/`CreateDirectory` von selbst.
- Tests `FileServiceTests`: `CountTree_NestedFolders_CountsFilesAndFolders` (2 Ordner, 3 Dateien → 5); `CountTree_OverLimit_Fails` (501); `CountTree_WithSymlink_Fails`; `CopyTree_CopiesStructureAndContent`; `CopyTree_TargetExists_Rejected_NothingCreated`; `CopyTree_TargetInsideSource_Rejected`; `CopyTree_SourceIsFile_Rejected`; `CopyTree_Cancelled_ReportsCount_LeavesPartialTarget`; `CopyTree_RelativePaths_ResolvedOnce`; `DeleteTree_RemovesEverything_ReturnsCount`; `DeleteTree_ContainsWorkingDirectory_Rejected_NothingDeleted`; `DeleteTree_DepthOverLimit_Rejected`; `DeleteTree_WithSymlink_Rejected_NothingDeleted`; `DeleteTree_Cancelled_LeavesRest`; `DeleteTree_Root_Rejected`.
- Tests `SecuredFileServiceTests`: `CopyTree_UnreadableFileInside_FailsAtThatFile`; `CopyTree_RightsFileTooFull_RejectedBeforeAnyChange`; `CopyTree_Result_OwnedByActor`; `DeleteTree_ForeignFileInside_Fails_ForeignFileStays`; `DeleteTree_HomeDirectory_Rejected`; `DeleteTree_ManagementRoot_Rejected`; `DeleteTree_RemovesRightsEntries`.
- Abnahme zusätzlich im Gast auf einer **Kopie** des Datenimages: Ordner mit 200 Dateien kopieren und löschen, Dauer messen und im PR nennen, währenddessen ein zweites Terminal bedienen; Abbruch mit Strg+C; danach Rechtedatei und Image prüfen. Dauert das Kopieren länger als 60 s, die Grenze senken und den Wert im Plan nachtragen.
- **Stand nach F1 (#1076, 9. Dezember):** Die Gastabnahme ist verschoben, weil F1 noch keinen Aufrufer im Gast hat. Sie wird **Abnahmepflicht von F2**
  (über `cp -r`/`rm -r`) und ist spätestens in FE zu wiederholen: 200 Dateien kopieren und löschen mit Dauer, Strg+C, zweites Terminal, danach Rechtedatei
  und Image prüfen. Dabei die 500er-Grenze gegen die 60-s-Vorgabe prüfen (Dauer für 200 Dateien hochrechnen oder 500 messen) und `MaximumTreeEntries`
  bei Überschreitung in F2 senken und hier nachtragen.
- F1 berührt außerhalb seiner Dateiliste `Security/AccountService.cs` (Haken `FreeCharacters`, `ComposeMetadata()` aus `Save` herausgezogen) und
  `Security/FileAccessControl.cs` (`FreeCharacters`, `IsHome`). S2 ändert `AccountService.cs` ebenfalls (Kontenliste, `SetRole`); andere Stellen, beim
  Zusammenführen beachten.

### F2 – Shell `rm -r`, `cp -r`

- `rm -r <Verzeichnis>` → `files.DeleteTree`; `cp -r <Quelle> <Ziel>` → `files.CopyTree`. Ohne `-r` bleibt alles wie heute, auch die Ablehnung anderer Schalter. Ausgabe: `N Eintraege geloescht.` bzw. `N Eintraege kopiert.`.
- Beschreibungstexte der Befehle und die Tabelle im Handbuch anpassen („niemals rekursiv“ entfällt; Grenze 300 nennen).
- Tests `FileShellCommandsTests`: `RmR_DeletesTree_PrintsCount`; `Rm_WithoutR_OnDirectory_StillFails`; `RmR_OnFile_Fails`; `RmRf_UnknownSwitch_Rejected`; `CpR_CopiesTree`; `CpR_TargetExists_Fails`; `RmR_RunsAsFileWork_ShellStaysResponsive` (wie die bestehenden `UsesFiles`-Tests).
- Abnahme zusätzlich: die aus F1 verschobene Gastprüfung (siehe F1, „Stand nach F1“) mit `cp -r`/`rm -r`, samt Prüfung der 500er-Grenze gegen 60 s.
- **Stand nach F2 (2e29fc238, 9. Dezember):** Grenze von 500 auf **300** gesenkt (`MaximumTreeEntries`, Hilfe der Befehle, `BEDIENUNG.md`).
  Gastmessung (QEMU/KVM, FAT-Datenimage, Kopie): mit 500: `cp -r` 499 Einträge 41–66 s (über 60 s), `rm -r` 32 s. Mit 300: `cp -r` 300 Einträge 22,9 s,
  `rm -r` 15,7 s; 301 Einträge werden von `cp -r` und `rm -r` nach je 2,9 s abgelehnt, nichts geändert. Je ein Lauf, keine Fünferserie. Offen: TCG, ext2, VMware.
- P3 (offen): Bei Fehler oder Abbruch zeigt die Meldung den rohen Grund (`cause=…`) statt eines Textes für Benutzer; bestand schon vor F2. Spätestens in FE ersetzen.

### F3 – Dateimanager: Kopieren, Ausschneiden, Einfügen

- `HandleShortcut`: Strg+C (46), Strg+X (45), Strg+V (47), nur wenn die Liste den Fokus hat (in Textfeldern greift G7). Dieselben Aktionen im Menü. Ausschneiden nur für Dateien.
- Einfügen in den angezeigten Ordner auf `FreeName`: Datei kopiert → `CopyFile`; Datei ausgeschnitten → `MoveFile`, danach `FileClipboard.Clear()`; Ordner kopiert → `CopyTree`. Alles über den vorhandenen Weg `Write(...)` (ein `FileJob`, Neuladen danach).
- An virtuellen Orten ist Einfügen gesperrt (`ReadOnlyMessage`).
- Tests: `Copy_ThenPaste_SameFolder_CreatesKopie`; `Paste_Twice_CreatesKopie2`; `Cut_ThenPaste_MovesFile_ClearsClipboard`; `Cut_OnFolder_Rejected`; `Copy_Folder_PasteUsesCopyTree`; `Paste_AfterRelogin_NothingToPaste`; `Paste_InVirtualLocation_Rejected`; `Paste_SourceGone_ShowsServiceError`; `CtrlC_WithFocusInPathBox_CopiesTextNotFile`.

### F4 – Dateimanager: Papierkorb

- `Trash` wie im Vertrag; alle Schritte über `FileService` (Rechte bleiben über `MoveFile` erhalten). Reihenfolge in `Put`: Index schreiben, dann verschieben, bei Fehler die Zeile entfernen.
- `TryDeleteToTrash`: Entf auf einer Datei, die `Covers` erfüllt, legt sie sofort in den Papierkorb (Status „In den Papierkorb gelegt: <Name>“). Umschalt+Entf und alle anderen Fälle liefern `false`; dann gilt der bisherige zweistufige Weg (endgültig).
- `ExtraPlaces` fügt „Papierkorb“ hinzu (nur mit Benutzerverzeichnis); `LoadExtraPlace` zeigt Name, ursprünglichen Ort, Datum; das Menü bietet dort „Wiederherstellen“, „Endgültig löschen“, „Papierkorb leeren“ (die beiden letzten über `UiConfirm`).
- Schlägt `Put` fehl (Laufwerk voll, Eintragsgrenze, Papierkorb voll), erscheint der Fehler; es wird **nicht** ersatzweise endgültig gelöscht.
- Der Ordner `.Papierkorb` ist im Benutzerverzeichnis und in `ls` sichtbar; das Handbuch nennt ihn.
- Tests `TrashTests`: `Put_WritesIndexLine_ThenMovesFile`; `Put_MoveFails_RemovesIndexLine_FileStays`; `Put_SameNameTwice_SecondGetsFreeName`; `Put_OutsideHome_NotCovered`; `Put_FileInsideTrash_NotCovered`; `Put_At400Entries_FailsWithFullMessage`; `Restore_MovesBack_RemovesIndexLine`; `Restore_OriginalPlaceTaken_Rejected_FileStaysInTrash`; `Restore_OriginalFolderGone_Rejected`; `List_SkipsEntriesWithMissingFile`; `Empty_DeletesAll_ReturnsCount`; `ParseLine_Defective_ReturnsNull`; `Put_KeepsOwnerRights` (gesicherter Dienst).
- Tests `FileManagerTrashTests`: `Delete_FileInHome_GoesToTrash_NoPrompt`; `ShiftDelete_AsksTwice_DeletesPermanently`; `Delete_FileOutsideHome_UsesTwoStepPrompt`; `TrashPlace_ListsEntries`; `Empty_Cancelled_KeepsFiles`; `Put_Fails_ShowsError_FileStays`.

### F5 – Dateimanager: neue Datei, Sortieren, Eigenschaften

- „Neue Datei“ (Menü): Namenseingabe wie „Ordner neu“ (`NameMode.NewFile`), `CommitNewFile` ruft `files.Touch(target)`; ein vorhandener Name wird abgelehnt (`Touch` erhielte sonst still den Inhalt): geprüft gegen die geladene Ansicht, maßgeblich bleibt der Dienst.
- „Sortieren nach“ (Menü): Name (Standard), Größe, Typ; Ordner immer zuerst; die Wahl gilt für das Fenster. `OrderEntries` sortiert die geladene Ansicht ohne Plattenzugriff und hält die Auswahl auf demselben Eintrag.
- „Eigenschaften“ (Menü): Statuszeile mit Pfad, Art, Größe; für Ordner zusätzlich Zahl der Einträge und Summe über `GetDirectorySize` als `FileJob` („Berechne ...“, abbrechbar mit Esc).
- Tests: `NewFile_CreatesEmptyFile_SelectsIt`; `NewFile_ExistingName_Rejected_ContentKept`; `NewFile_InvalidName_Rejected`; `Sort_BySize_FoldersFirst_ThenAscending`; `Sort_ByType_GroupsByExtension`; `Sort_KeepsSelectionOnSameEntry`; `Properties_File_ShowsSize`; `Properties_Folder_ShowsCountAndSum`.

### F6 – Dateimanager: volle Ordner löschen

- `TryDeleteTree` für Ordner: zuerst `CountTree` als `FileJob`. 0 Einträge → `false` (bisheriger Weg, `DeleteDirectory`). Sonst `UiConfirm` (als `danger`): „Ordner <Name> mit N Einträgen endgültig löschen? Das lässt sich nicht rückgängig machen.“, dann `DeleteTree` als zweiter Auftrag; es prüft die Grenzen selbst erneut. Ergebnis mit Zahl in der Statuszeile; ein Teilerfolg nennt die Zahl und den Fehler.
- Tests: `Delete_EmptyFolder_AsBefore`; `Delete_FullFolder_AsksWithCount`; `Delete_FullFolder_Confirmed_RemovesTree`; `Delete_FullFolder_Cancelled_KeepsTree`; `Delete_FullFolder_PartialFailure_ShowsCountAndError`; `Delete_FolderOverLimit_ShowsLimitMessage_NoPrompt`; `Delete_FolderGrewAfterCount_DeleteTreeStillChecksLimit`.

### F7 – Editor: Strg+S/O, Zeile und Spalte

- Der Editor merkt sich Strg aus `KeyDown`/`KeyUp` (zurückgesetzt bei `Reset`); Strg+S (31) → `Save()`, Strg+O (24) → `Load()`; F2 und F3 bleiben.
- `Zeile 12, Spalte 5` aus `document.CursorPosition`, rechts in der Zeile „Gespeicherter Stand“. Umgesetzt abweichend von „Statuszeile rechts“: Dort kürzte die Position bei 800 px Breite die Statusmeldung. `CursorPosition` zählt nur neu, wenn sich Revision oder Cursor geändert haben (Review F7, P3).
- Tests: `CtrlS_Saves`; `CtrlO_Loads`; `CtrlS_KeyDownWithoutText_DoesNotInsertS`; `CtrlS_Repeat_SavesOnce`; `CursorPosition_AfterTwoLines_IsLine3Column1`; `CursorPosition_CountsTextLines_NotWrappedRows`; `CursorPosition_Cached_RecountsOnNewTextAtSameCursor`; Golden `editor-notiz` neu erzeugen und ansehen.

### F8 – Rückgängig, Wiederholen

- `TextBuffer` führt mit `undo: true` zwei Stapel von Schritten (Position, entfernter Text, eingefügter Text, Cursor und Anker davor). Grenzen `MaximumUndoSteps` und `MaximumUndoCharacters`: Beim Überschreiten fällt der älteste Schritt weg. Ohne `undo` (Standard) ändert sich nichts.
- `UiPanel`: Strg+Z (21) → `box.Undo()`, Strg+Y (44) → `box.Redo()` für das fokussierte Textfeld.
- Der Editor gilt nach Rückgängig bis zum gespeicherten Stand wieder als unverändert; das folgt aus dem vorhandenen Textvergleich (`IsDirty`).
- Tests in `UiTests.cs`: `Undo_RestoresTextAndCursor`; `Redo_ReappliesStep`; `Typing_Word_IsOneStep`; `Typing_AfterSpace_StartsNewStep`; `Undo_OfSelectionReplace_RestoresSelection`; `NewEdit_ClearsRedo`; `SetText_ClearsBothStacks`; `StepLimit_DropsOldest` (257 Schritte → 256 rückgängig); `CharacterLimit_DropsOldest`; `Undo_OnEmptyStack_ReturnsFalse`; `LineEditor_HasNoUndoStack`; `Editor_UndoToSavedText_IsNotDirty`.
- Abnahme im Gast: Strg+Z und Strg+Y auf der deutschen Tastatur (FE7).

### F9 – Editor: Suchen

- Strg+F (33) blendet unter dem Pfadfeld eine Suchzeile ein (`UiTextBox`, 128 Zeichen); Enter sucht vorwärts, Umschalt+Enter rückwärts, Esc schließt und gibt den Fokus an das Dokument. Vergleich mit `StringComparison.OrdinalIgnoreCase`, am Ende wird von vorn weitergesucht.
- Treffer: `document.Select(start, length)`; Status „Treffer i von n“ oder „Nicht gefunden“. Solange die Suchzeile offen ist, gilt `CapturesEscape`.
- Tests: `CtrlF_OpensSearchRow`; `Enter_SelectsFirstMatchAfterCursor`; `Enter_Again_NextMatch_ThenWraps`; `ShiftEnter_SearchesBackwards`; `Search_IgnoresCase`; `Search_NotFound_ShowsMessage_KeepsCursor`; `HandleEscape_ClosesSearch_NotDesktop`; `Search_EmptyText_DoesNothing`.

### F10 – Dateidialog

- `FilePicker` wie im Vertrag: Pfadzeile, „Hoch“, Liste (Ordner zuerst), im Speichermodus Namensfeld, „Abbrechen“ und „Öffnen“/„Speichern“. Doppelklick oder Enter auf einen Ordner wechselt hinein, auf eine Datei wählt sie.
- Editor: „Öffnen“ (Knopf, F3, Strg+O) zeigt den Dialog im Ordner der aktuellen Datei; das Pfadfeld bleibt zum Tippen (Enter im Pfadfeld lädt wie bisher). „Speichern“ bei neuer Datei ohne geänderten Pfad zeigt den Dialog im Speichermodus; wählt der Benutzer eine vorhandene Datei, fragt der Editor nach (`UiConfirm`).
- Der Dialog nutzt den `FileJob` des Editors; während eines laufenden Auftrags öffnet er nicht („… läuft noch“).
- Nach S0: Knopf „Durchsuchen“ neben dem Bildpfad der Seite Personalisierung, Filter `.bmp`; die Seite hält dafür einen eigenen `FileService` (`SettingsServices.CreateFiles`) und einen eigenen `FileJob` (`SettingsServices.FileTasks`).
- Tests `FilePickerTests`: `Open_ListsFoldersFirst`; `Enter_OnFolder_Navigates`; `Up_AtRoot_Stays`; `Filter_Bmp_HidesOtherFiles_KeepsFolders`; `Choose_File_CallsBackWithFullPath_Closes`; `Save_EmptyName_Disabled`; `Cancel_CallsNothing`; `WhileOpen_ConsumesInput`; `UnreadableFolder_ShowsError_StaysInPlace`.
- Tests Editor: `Open_ViaDialog_LoadsChosenFile`; `SaveNew_ExistingTarget_AsksBeforeOverwrite`; `Dialog_Open_CapturesEscape`.

### F11 – BMP in der Vorschau

- `TryShowImage`: Endet der Name auf `.bmp` (ohne Beachtung der Großschreibung) und ist die Datei höchstens `DesktopPreferences.MaximumImageBytes` (16 MiB) groß, liest ein `FileJob` sie über `ReadBytes`, `WallpaperImage.Decode` wandelt. Zielgröße seitentreu über `ImageFit.Fit(Vorschaubreite, Vorschauhöhe, Bildbreite, Bildhöhe)`, dann `bild.Fit(puffer, zielBreite, zielHöhe)` (bei gleichem Seitenverhältnis ohne Beschnitt). `DrawPreviewImage` zeichnet den Puffer zentriert, darunter `Breite × Höhe` als `B x H`.
- Der Puffer wird nur bei neuer Auswahl oder Größenänderung neu berechnet; das dekodierte Bild wird nach dem Einpassen freigegeben. Fehler von `Decode` erscheinen als Text in der Vorschau.
- Tests: `Bmp_Selected_ShowsImageAndSize`; `Bmp_KeepsAspectRatio` (200 × 100 in 100 × 100 → 100 × 50); `Bmp_Invalid_ShowsDecodeError`; `Bmp_TooLarge_ShowsLimitMessage_NoRead`; `Txt_Selected_StillShowsText`; `Bmp_SelectionChangesWhileLoading_ShowsOnlyLatest`.

### F12 – Handbuch im System

- `docs/handbuch/BEDIENUNG.md` und `APPS.md` als `EmbeddedResource` in Kernel- und Testprojekt; `HandbookFiles.Read` liefert den Text mit ersetzten Zeichen.
- `VirtualTree`: Knoten `/sys/doc` (Verzeichnis) und je Datei ein Knoten, für alle lesbar (nicht `AdministratorOnly`). `CosmosSystemFiles.Produce` reicht Pfade unter `/sys/doc` an `HandbookFiles.Read` weiter.
- Eintrag „Hilfe“ in `applications` öffnet den Editor mit `/sys/doc/bedienung.md`. Speichern scheitert dort mit der vorhandenen Meldung für nur lesbare Orte. Golden `menue-*` werden bewusst neu erzeugt und angesehen.
- Wächst eine Datei über 65.536 Zeichen, schlägt der Test `VirtualDoc_WithinTextLimit` fehl; dann wird das Handbuch geteilt.
- Tests `HandbookTests`: `VirtualDoc_Listed_UnderSysDoc`; `VirtualDoc_ReadableByNormalUser`; `VirtualDoc_ContainsNoCharacterAbove255`; `VirtualDoc_WithinTextLimit`; `HelpEntry_OpensEditorWithHandbook`; `Save_IntoSysDoc_Fails`.
- Abnahme: nativer Build (Ressource im ISO), Größe des ISO vorher und nachher nennen; im Gast „Hilfe“ öffnen und blättern.

### F13 – Shell: `help <Befehl>`, `unalias`, dauerhafte Aliase

- `help` ohne Argument wie bisher; mit einem Argument die eine Zeile `Verwendung - Beschreibung` des Befehls (Vergleich `OrdinalIgnoreCase`); mehr als ein Argument → Verwendungsfehler.
- `unalias <Name>`; `alias` ohne Argumente listet wie bisher. Der Text „sitzungslokal“ in der Beschreibung entfällt.
- Datei `<Benutzerverzeichnis>/.aliases` (nicht `.zehos-…`, dieses Präfix kann die Shell nicht schreiben). Speichern nur mit Benutzerverzeichnis und über den `FileService` der Shell; ein Schreibfehler meldet sich als Warnung, der Alias gilt trotzdem für die Sitzung. Aliase auf sensible Befehle werden nicht gespeichert (FE5).
- Lesen nur auf der Hauptschleife beim ersten `ExecuteLine` nach einer An- oder Ummeldung, nie in `SyncIdentity` selbst (das auch ein Worker auslöst). Fehler beim Lesen lassen die Shell ohne Aliase starten.
- Aliase auf gesperrte Befehle bleiben wirkungslos, weil die Berechtigung beim Ausführen geprüft wird (bestehendes Verhalten; ein Test belegt es).
- Tests `ShellFeatureTests`: `Help_WithCommand_PrintsOnlyThatCommand`; `Help_UnknownCommand_NotFound`; `Help_TwoArguments_UsageError`; `Unalias_RemovesAlias`; `Unalias_Unknown_Fails`; `Alias_PersistsAcrossShellRestart` (gesicherter Dienst); `Alias_File_InvalidLines_Skipped`; `Alias_File_MoreThan32_OnlyFirst32`; `Alias_WriteFails_WarnsButKeepsSessionAlias`; `Alias_OtherUser_DoesNotSeeIt`; `Alias_ToSensitiveCommand_NotPersisted`; `Alias_ToDeniedCommand_StillDenied`; `History_OnWorker_DoesNotReadAliasFile`.

### FE – Handbuch und Gastprüfung

- `docs/handbuch/BEDIENUNG.md`: Abschnitt „Dateibetrachter, Texteditor“ und die Befehlstabellen; Grenzen aus FE2 und FE4; der Satz „Schließen beendet ein hängendes natives Programm nach höchstens sieben Sekunden“.
- Gast auf einer **Kopie** des Datenimages, QEMU zuerst, dann VMware: Kopieren/Einfügen von Datei und Ordner; Papierkorb mit Wiederherstellen und Leeren; voller Ordner löschen und abbrechen; Editor mit allen Kürzeln; Dateidialog; BMP-Vorschau; Hilfe; `rm -r`, `cp -r`, Alias nach Neustart; ein natives Programm mit Endlosschleife schließen (serielle Zeilen `LINUXRUN WINDOW SIGTERM/SIGKILL`). Danach das Image mit den vorhandenen Prüfwerkzeugen auf Schäden prüfen.
- Was nicht geprüft wurde, als offen nennen.

## Grenzen

- Rekursive Aufträge sind nicht atomar (FE2) und auf 300 Einträge und 32 Ebenen begrenzt; Bäume mit Verknüpfungen oder Sonderdateien werden abgelehnt.
- Ordner lassen sich weder verschieben noch in den Papierkorb legen.
- Der Papierkorb fasst 400 Dateien, belegt weiter Platz und wird nicht automatisch geleert.
- Der Editor bleibt bei 65.536 Zeichen; Suchen ohne Ersetzen.
- Die BMP-Vorschau braucht je Auswahl kurzzeitig bis zu 16 MiB für die Datei und bis zu 16 MB für das dekodierte Bild.
- Offen bis zur Gastprüfung: Dauer rekursiver Aufträge mit Rechteverwaltung (F1) und das Beenden einer Endlosschleife im Benutzermodus (FE).
