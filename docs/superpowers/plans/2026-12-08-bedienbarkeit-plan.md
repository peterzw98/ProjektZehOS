# Bedienbarkeit: Übersicht und festgelegter Umfang

Stand 8. Dezember 2026, gelesen auf `feature/anmeldebildschirm` @`b83ed2b6e` (PR #1031, am 8.12. um 19:02 UTC als `865f58c1e` nach `master` gemergt) und
`origin/feature/konto-seite` @`61d9fc02b` (#1032, offen). Zeilenangaben in den Plänen gelten für `b83ed2b6e`; Stellen nach Namen suchen.
Auftrag Peter (Terminal, 8.12.): ZehOS näher an Windows/KDE bringen, Einstellungen erweitern. Nichts gebaut, nichts im Gast geprüft.
Die Vorschlagsliste wurde blockweise von einem unabhängigen Opus-Agenten gegen den Code geprüft; diese Datei hält das Ergebnis fest.

Pläne je Gruppe mit Vertrag (Signaturen), benannten Tests, Dateien und Parallelitätstabelle:
[G Grundlagen](2026-12-08-bedienbarkeit-g-grundlagen.md), [S Einstellungen](2026-12-08-bedienbarkeit-s-einstellungen.md),
[D Desktop und Fenster](2026-12-08-bedienbarkeit-d-desktop.md), [F Dateien, Editor, Shell](2026-12-08-bedienbarkeit-f-dateien-editor-shell.md).
Status: Entwurf, von Peter nicht bestätigt; die Umsetzung ist nicht beauftragt.

## Reihenfolge und Abhängigkeiten zwischen den Gruppen

| Schritt | Pakete | Voraussetzung |
| --- | --- | --- |
| 1 | G0, dann G1, G3, G4, G5, G7 nebeneinander; G2 nach G1, G6 nach G7; sofort daneben F1 | #1031 gemergt |
| 2 | S0 (allein), dann SK und D0 (jeweils allein an ihren Dateien); F0 | S0: G3, G4, G6 und #1032 gemergt; D0: G1, G2, S0; F0: G2 |
| 3 | S1–S11, D1–D9, F2–F13 laut Tabellen der Gruppen | je Gruppe ihr Paket 0 |
| 4 | G8 (Umlaute) allein | kein anderes Paket mit Oberflächentexten offen |
| 5 | Handbuch und Gastprüfung je Gruppe (SE, DE, FE), unabhängiges Review, PR je Gruppe | – |

**Branches:** Ein gemeinsamer Story-Branch `feature/bedienbarkeit` von `master` für alle Gruppen, weil vier Pakete Arbeit einer anderen Gruppe
brauchen (S10 braucht D0, F12 braucht D9, F13 folgt auf SK, der Dialog der Seite Personalisierung aus F10 braucht S0). Jedes Paket arbeitet auf
`feature/bedienbarkeit-<paket>` und mergt in den Story-Branch. Nach `master` geht der Story-Branch in Scheiben per PR, jeweils nach Handbuch,
Gastprüfung und unabhängigem Review: zuerst G0–G7, dann S, D und F, sobald eine Gruppe fertig ist, zuletzt G8.

**Rollen:** Vertragspakete (G0, S0, SK, D0, F0) und G1, G7, S2, S3, S5, S7, F1, F4, F8 für einen Engineer senior; die übrigen Pakete für
Engineers; Gastprüfungen für Engineers mit KVM; das unabhängige Review je Scheibe übernimmt ein Agent, der an ihr nicht mitgeschrieben hat.

Dateien, die mehrere Gruppen berühren, und ihre feste Reihenfolge:

| Datei | Reihenfolge |
| --- | --- |
| `Graphics/Desktop.cs` | G1 → G2 → S0 → D0 → S10; die Einträge in `applications` (D9, S6, F12) nacheinander; nach D0 arbeiten die übrigen D-Pakete in eigenen Teildateien. Konstruktorparameter: `(…, fileTasks, settings, introduce)` |
| `Kernel.cs` | S0 → SK; die Seitenpakete ändern den Kernel nicht |
| `Shell/ShellService.cs` | SK → F13 |
| `Graphics/DesktopSettings.cs` | S0 (alle neuen Felder) → S9 |
| `Input/TextBuffer.cs`, `UI/UiTextBox.cs` | G7 → F7 → F8 → F9 |
| `UI/UiPanel.cs` | G7 → G6 → F8 |
| `Graphics/WindowManager.cs` | G1 → D0 → D1 |
| `Shell/PackageShellCommands.cs` | S6 → S7 |
| `docs/handbuch/BEDIENUNG.md` | je Paket nur sein Abschnitt; Konflikte löst, wer zuletzt mergt |
| `Apps/Settings/ShortcutList.cs` | S11, danach die Pakete, die Kürzel einführen |
| Golden-Bilder | G8 erneuert fast alle; `einstellungen-*` ändern S1, S2, S9, S10, S11; `menue-*` ändern D9 und F12 (S6 nur mit Paketdienst, also nicht im Golden-Szenario) |

## Befunde der Gegenprüfung, die den Umfang ändern

| Befund | Beleg |
| --- | --- |
| Abmelden und Ein/Aus verwerfen ungespeicherte Entwürfe ohne Rückfrage (Fehler, kein Komfortwunsch) | `Desktop.SyncSession` → `WindowManager.CloseAll` ruft `Close()` ohne `RequestClose()`; `Desktop.RunPower` fragt Fenster nicht |
| Umlaute scheitern nicht an der Schrift; ASCII ist Gewohnheit. Zeichen über 255 werden zu `?` | `GermanFont.cs:19-28`, `DateWidget.cs:13` |
| Checkbox und Kontextmenü gibt es, aber am falschen Ort | `Installer/SetupWizard.cs:703` (`SetupCheckBox`), `Desktop.cs:382-430` (privates Popup) |
| Textfelder können weder markieren noch kopieren/einfügen | `UiTextBox.cs` (nur `SelectAll`) |
| Netzwerk hat keine typisierte API und speichert keine feste Adresse | `INetworkService.Execute(string, string[])`, `NetworkAutoConfiguration` |
| `ListUsers` liefert Text, „Rolle ändern“ fehlt | `AccountService.ListUsers` |
| Win-Taste kommt als Code 91/92 an; Druck-Taste nicht; Alt+F4 kollidiert mit F4-Recovery | Cosmos-Treiber 3.0.97, `InteractiveSession.cs:71` |
| Dateien: nur einzelne Dateien kopier-/verschiebbar, Löschen nie rekursiv | `FileService.TransferFile`, `DeleteDirectory` |
| Hintergrundarbeit: `BackgroundTaskService` (8 Plätze) und `FileJob` reichen als Vorbild | `Scheduling/BackgroundTaskService.cs`, `Storage/FileJob.cs` |
| Seiten können nicht scrollen; bei 1024×768 wird es eng | `UiPanel.cs`, `SettingsApp.LayoutLogin` |

Die Prüfung der vier Pläne gegen den Code hat darüber hinaus Folgendes ergeben (Belege in den Plänen):

| Befund | Folge im Plan |
| --- | --- |
| `RequestClose()` hat Nebenwirkungen (beendet native Programme) | G1 fragt über eine neue Eigenschaft `HasUnsavedWork` |
| Esc erreicht den Desktop im Betrieb über `HandleEscape`, nicht über `Handle` | Menüs, Verlauf und Rückfragen schließen dort (G5, D0) |
| Kennwortberechnungen laufen über einen gemeinsamen Worker mit Grenze und sperren Energieaktionen | eigener Baustein `PasswordJobs` (SK) statt Hintergrundauftrag der Seite |
| Aus- und Einhängen der Datenplatte meldet alle Benutzer ab und schließt alle Fenster | S5 fragt vorher die Fenster und sagt es in der Rückfrage |
| Die Administratorprüfung für `net`, `pkg`, `disk`, `update` steht im Shellbefehl, nicht im Dienst | jede Seitenaktion prüft Befehlsrecht und Administrator (SE1) |
| Jeder neue Dateieintrag schreibt die ganze Rechtedatei neu | rekursive Aufträge auf 500 Einträge begrenzt, Platz wird vorab geprüft (F1) |
| Namen mit `.zehos-` kann die Shell nicht schreiben | Aliasdatei heißt `.aliases` (F13) |
| Schließen beendet ein hängendes natives Programm schon (SIGTERM nach 5 s, SIGKILL nach weiteren 2 s) | F14 entfällt |
| Mindestbreite 640 px bei Dateien, Editor, Einstellungen | Andocken geht bei 1024 px nur für Terminal und native Fenster (DE9) |

## Umfang: bleibt

### Gruppe G – Grundlagen (zuerst)

| Paket | Inhalt | Größe |
| --- | --- | --- |
| G0 | Vertrag: leere Hüllen der neuen Bausteine | S |
| G1 | Rückfrage vor Abmelden, Neustart, Herunterfahren: Fenster mit ungespeicherter Arbeit (`HasUnsavedWork`) nach vorn holen und abbrechen | M |
| G2 | `UiPopupMenu` aus `Desktop` herauslösen (`UI/`), Desktop nutzt es selbst; Golden `menue-*` bleiben bitgleich | S |
| G3 | `UiJob`: lange Aktionen einer Seite im Hintergrund nach dem Muster von `FileJob.Poll` | S–M |
| G4 | `SetupCheckBox` nach `UI/UiCheckBox` heben | S |
| G5 | Bestätigungsdialog als Overlay im Fenster (`UiConfirm`) | S–M |
| G6 | Scrollbarer Seiteninhalt | M |
| G7 | Markieren (Umschalt, Maus), Strg+C/X/V in `TextBuffer`/`UiTextBox` über `DesktopClipboard` | M |
| G8 | Umlaute in allen Beschriftungen, eigener PR mit neuen Golden-Bildern | S–M |

### Gruppe S – Einstellungen (baut auf #1031/#1032 und G auf)

| Paket | Inhalt | Größe |
| --- | --- | --- |
| S0 | Gerüst: Seiten als eigene Klassen, bestehende Seiten umziehen, gesamte Verdrahtung der Dienste vom Kernel bis zur Seite | M–L |
| SK | Kennwortbaustein `PasswordJobs` aus der Shell herauslösen (für die Seiten Benutzer und Konto) | M |
| S1 | Seite „System“: Version, Laufzeit, CPU, Arbeitsspeicher | S |
| S2 | Seite „Benutzer“ (Admin): anlegen, löschen, Rolle; dazu typisierte Kontenliste und `SetRole` im `AccountService` | M |
| S3 | Seite „Netzwerk“: Status, DHCP oder feste Adresse, DNS; dazu gespeicherte Konfiguration und typisierter Abruf | M |
| S4 | Seite „Datum & Zeit“: Uhr, Zeitserver, „Jetzt abgleichen“ | S |
| S5 | Seite „Speicher“: Laufwerke, belegt/frei, einbinden/aushängen. Kein Formatieren, kein Laufwerkswechsel | M |
| S6 | Eigenes Programm „Apps“ im Startmenü: installierte Pakete, entfernen | M |
| S7 | Programm „Apps“: Katalog, installieren, aktualisieren mit Fortschritt | L |
| S8 | Seite „Updates“: prüfen, installieren mit Rückfrage und Neustarthinweis | S–M |
| S9 | Seite „Bedienhilfen“: hoher Kontrast | S |
| S10 | Seite „Desktop & Taskleiste“: angeheftete Apps | S–M |
| S11 | Seite „Tastenkürzel“: Liste zum Nachlesen | S |

Konto (#1032) und Ton (AUD-6) laufen in eigenen Plänen und werden nach S0 nur eingehängt.

### Gruppe D – Desktop und Fenster

| Paket | Inhalt | Größe |
| --- | --- | --- |
| D0 | Vertrag: Einhängepunkte im Desktop, Text unter dem Zeiger, Meldungsweg | S–M |
| D1 | Andocken links/rechts/oben per Ziehen an den Rand; „Desktop zeigen“ | S–M |
| D2 | Win öffnet Start, Win+E Dateien, Win+D Desktop zeigen, Win+I Einstellungen, Win+Pfeil dockt an; Alt+F1 bleibt | S |
| D3 | Tooltips in der Taskleiste | S |
| D4 | Rechtsklickmenü auf Desktop (Hintergrund, Einstellungen, Terminal), Desktopsymbol und Taskleiste (Minimieren, Schließen) | S–M |
| D5 | Netzwerk-Flyout verlinkt die Netzwerkseite | S |
| D6 | Meldung statt stillem Scheitern bei vollem Fensterlimit (in D0 und D7 aufgegangen) | S |
| D7 | Benachrichtigungen: Einblendung für Netzwerkwechsel, Fensterlimit, fehlgeschlagene Energieaktion und Paketstarts; Verlauf hinter der Uhr | M |
| D8 | Bildschirmfoto als BMP ins Benutzerverzeichnis (Strg+Alt+P) | S |
| D9 | Einführung beim ersten Anmelden (einmalig, abschaltbar) | S |

### Gruppe F – Dateien, Editor, Shell

| Paket | Inhalt | Größe |
| --- | --- | --- |
| F0 | Vertrag: Rechtsklickmenü und Einhängepunkte im Dateimanager | S |
| F1 | Rekursives, abbrechbares Kopieren und Löschen im `FileService` (ein Baustein für GUI und Shell, höchstens 500 Einträge) | M |
| F2 | Shell: `rm -r`, `cp -r` | S |
| F3 | Dateimanager: Kopieren/Ausschneiden/Einfügen | S–M |
| F4 | Dateimanager: Papierkorb für Dateien | M |
| F5 | Dateimanager: neue Datei, Sortieren, Eigenschaften mit Ordnergröße | S |
| F6 | Dateimanager: nicht leere Ordner löschen mit Rückfrage und Anzahl | S–M |
| F7 | Editor: Strg+S/O, Zeile/Spalte | S |
| F8 | Editor: Rückgängig/Wiederholen | M |
| F9 | Editor: Suchen | S–M |
| F10 | Dateidialog (`FilePicker`) für Editor und Hintergrundbild | M |
| F11 | BMP in der Vorschau des Dateimanagers (kein eigenes Programm) | S |
| F12 | Hilfe: Handbuch als eingebettete Ressource unter `/sys/doc`, lesbar im Editor | S–M |
| F13 | Shell: `help <Befehl>`, `unalias`, dauerhafte Aliase je Benutzer | S–M |

Zusammen 45 Pakete: G0–G8 (9), S0, SK, S1–S11 (13), D0–D5 und D7–D9 (9), F0–F13 (14), dazu je Gruppe Handbuch, Gastprüfung und unabhängiges Review.

## Umfang: gestrichen

„Beenden erzwingen“ im Taskmanager (das Schließen beendet hängende native Programme schon);
Standard-Apps und „Öffnen mit“ (nur ein Öffner, Paket-Apps lesen keine fremden Dateien); Seite „Maus“ (wirkungslos mit USB-Tablet);
Zwischenablage-Verlauf; Kalender und Timer im Kernel; eigene Skriptsprache; Alt+F4 (bricht die F4-Recovery-Regel);
Suche in den Einstellungen; 12/24 Stunden; Zahl der Arbeitsflächen; Rechnername; Viertel-Andocken; Zeilennummern; großer Zeiger; Verlauf und Startdatei der Shell; Ersetzen im Editor.

## Umfang: zurückgestellt

| Punkt | Grund |
| --- | --- |
| Sperren ohne Abmelden (Win+L), automatisches Sperren | eigenes Sicherheitspaket: F4 führt sonst aus der Sperre in die Textshell |
| Zeitzonenwahl, US-Layout, Wiederholrate | Regeltabelle bzw. hardwarenah (Cosmos) |
| Skalierung der Oberfläche | nur zwei Schriftgrößen, Layouts in festen Pixeln |
| Editor über 65.536 Zeichen | hängt an `FileService.MaximumTextLength` und am Zeilenumbruch je Änderung |
| PNG, Mehrfachauswahl, Dateisuche im Startmenü, Autostart, Terminalprofil speichern | Aufwand oder fehlender Unterbau |

## Entscheidungen von Peter (Terminal, 8. Dezember 2026)

| Nr. | Frage | Entscheidung | Betrifft |
| --- | --- | --- | --- |
| 1 | Katalog und Installieren als Seite „Apps“ oder als eigenes Programm? | eigenes Programm (SE6) | S6, S7 |
| 2 | Reicht die Win-Taste zusätzlich zu Alt+F1, obwohl ein Windows-Host sie teilweise abfängt? | ja (DE1) | D2 |
| 3 | BMP-Vorschau und Handbuch im vorhandenen Dateimanager und Editor statt als neue Programme? | ja (FE6) | F11, F12 |
| 5 | Andocken bei 1024 px nur für Terminal und native Fenster hinnehmen? | ja (DE9) | D1 |
| 6 | Papierkorb als sichtbarer Ordner `.Papierkorb` im Benutzerverzeichnis, höchstens 400 Dateien, keine Ordner? | ja (FE4) | F4 |
| 7 | Reihenfolge nach G: F sofort daneben, D erst nach S0 (wegen `Desktop.cs`)? | ja | Besetzung |

## Offen (entscheidet Peter)

| Nr. | Frage | Angenommen | Blockiert |
| --- | --- | --- | --- |
| 4 | Das Startmenü fragt künftig vor Abmelden, Neustart und Herunterfahren nach, wenn ein Editor ungespeicherten Text hat. Wer dieselben Befehle in ein Terminal oder die Textshell tippt (`logout`, `reboot`, `shutdown`), bekommt keine Rückfrage; der Text ist dann weg. Soll das so bleiben (nur Hinweis im Handbuch), oder sollen auch die Shellbefehle abbrechen, solange ein Fenster ungespeicherte Arbeit hat? | bleibt so (GE2) | G1 |
