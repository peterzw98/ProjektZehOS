# Gastprüfung Dateien und Editor (FE)

Stand: `feature/bedienbarkeit-fe`, Basis `origin/feature/bedienbarkeit` 2be793aed (F0, F1, F3 bis F12 drin; F2 und F13 noch nicht). QEMU mit KVM auf MSI,
`-cpu qemu64,+rdrand,+rdseed`, q35, 512 MiB, e1000e, je Lauf eine frische Wegwerfplatte (`tools.create_disk`, nie `.tools/qemu/data-fat32.img`).
Bedient per QMP von Hand mit einem Treiber außerhalb des Repos (Befehl, Bildschirmfoto, Sichtprüfung je Schritt); kein wiederholbares Skript.
ISO: strenger Bau `--no-incremental -warnaserror` (0 Warnungen, 0 Fehler), Recovery mit `-p:ZehOSRecovery=true`. Jeder Lauf ohne `Error`-Zeilen
im seriellen Protokoll (`unexpected_errors` aus `scripts/test-desktop-guest.py`).

Läufe: **Q-1080** Standard, 1920×1080 (`-vga std`), Ersteinrichtung `tester` (Admin), danach im selben Gast `user add bob user`, Abmelden in der
Textshell und Anmeldung als `bob` (Normalbenutzer); **Q-1024** `-vga vmware`, 1024×768, Admin; **R** Recovery-ISO, Anmeldung in der Textshell, F4;
**N** Nachläufe Q-1080 Admin mit dem Fix aus Befund 1 und der neuen Kürzelliste (eigene ISOs, ebenfalls strenger Bau; Kürzelseite bis zum Ende gerollt, vollständig lesbar).

Tastatur im Gast: QEMU sendet Scancodes der US-Belegung. Der qcode `y` ist Scancode 21 (auf der deutschen Tastatur **Z**), `z` ist Scancode 44 (**Y**).
Strg+Z und Strg+Y wurden deshalb mit den qcodes `y` und `z` gedrückt; das entspricht den beschrifteten deutschen Tasten (Plan F, FE7).

| Nr. | Paket | Prüfung | Lauf | Ergebnis |
| --- | --- | --- | --- | --- |
| FE-1 | F0 | Rechtsklick auf freie Fläche: Menü (Ordner neu, Neue Datei, Aktualisieren, Sortieren ×3), am unteren Rand ins Fenster geschoben | Q-1080, Q-1024 | bestanden |
| FE-2 | F5 | Ordner neu „Ordner1“, Neue Datei „notiz.txt“ (0 B, ausgewählt, „Datei angelegt“) | Q-1080, bob | bestanden |
| FE-3 | F7 | Editor über **Bearbeiten**: tippen, Strg+S, Statuszeile „Gespeicherter Stand“, Zeile 2, Spalte 18 | Q-1080 | bestanden |
| FE-4 | F8 | Strg+Z (deutsche Taste) nimmt das letzte Wort zurück („Ungespeichert“), Strg+Y stellt es her, danach wieder „Gespeicherter Stand“ | Q-1080 | bestanden |
| FE-5 | F9 | Strg+F, „welt“, Enter: „Treffer 1 von 1“ (Groß/Klein egal), Enter erneut und Umschalt+Enter bleiben auf dem Treffer, Esc schließt, Markierung bleibt im Text | Q-1080; Q-1024 nur Zeile sichtbar | bestanden, Befund 4 |
| FE-6 | F10 | Strg+O mit ungespeicherten Änderungen: Meldung statt Dialog; nach Strg+S Dialog „Datei oeffnen“ (Ordner zuerst, Auswahl auf der Datei), Esc schließt nur den Dialog | Q-1080, Q-1024 | bestanden, Befund 3 |
| FE-7 | F11 | Strg+Alt+P (Bildschirmfoto, 5,9 MB BMP), Auswahl im maximierten Explorer: Vorschau seitentreu, „1920 x 1080“ | Q-1080 | bestanden |
| FE-8 | F3 | Strg+C, Strg+V auf `notiz.txt`: `notiz (Kopie).txt`; Strg+X, in `Ordner1` Strg+V: verschoben; Ordner1 Strg+C/V: `Ordner1 (Kopie)` mit Inhalt | Q-1080 | bestanden, Befund 5 |
| FE-9 | F6 | Entf auf `Ordner1 (Kopie)`: Rückfrage mit Zahl, Fokus auf Abbrechen, Esc lässt den Ordner stehen; erneut, **Loeschen**: „Geloescht: … mit 1 Eintraegen“ | Q-1080 | bestanden, Befund 5 |
| FE-10 | F4 | Entf auf Datei im Benutzerverzeichnis: ohne Rückfrage in den Papierkorb, `.Papierkorb` sichtbar; Ort *Papierkorb*: Name, alter Ordner, Zeit; **Wiederherstellen**; erneut löschen, **Papierkorb leeren** mit Rückfrage | Q-1080, bob (nur Entf), N | bestanden, Befund 1 behoben |
| FE-11 | F12 | Startmenü **Hilfe**: Editor mit `/sys/doc/bedienung.md`, Umlaute lesbar, Bild ab blättert; als bob ebenso | Q-1080, bob, R | bestanden |
| FE-12 | F12 | Speichern in `/sys/doc` scheitert, Text bleibt | R, N | bestanden, Befund 2 behoben |
| FE-13 | Rechte | bob sieht unter `/data/home` nur den eigenen Ordner | bob | bestanden |
| FE-14 | – | Recovery: Textshell, Anmeldung, F4, Dateien und Hilfe öffnen | R | bestanden |

Nachtrag aus dem Plan (FE, `Apps/Settings/ShortcutList.cs`, S11 ist gemergt): Die Seite *Tastenkuerzel* nennt jetzt für Dateien Entf/Umschalt+Entf,
Strg+C/X/V und Rechtsklick, für den Editor Strg+O, Strg+S, Strg+F und Strg+Z/Y.

Befunde:

1. **Behoben (P3):** Im Papierkorb boten Rechtsklickmenü und Strg+X/V **Neue Datei**, **Ausschneiden** und **Einfuegen** an. Das ging am Index vorbei:
   eingefügte oder neue Dateien lagen unsichtbar im Ordner `.Papierkorb`, ausgeschnittene verloren ihre Wiederherstellen-Zeile. Jetzt fehlen die
   Einträge dort, und Strg+X/V tun nichts (`FileManagerApp.Trash.cs`, `FileManagerApp.Shortcuts.cs`, Test `TrashPlace_NoCutPasteOrNewFile`, ohne Fix rot).
   Im Nachlauf N bestätigt: Das Menü im Papierkorb zeigt nur Oeffnen, Aktualisieren, Kopieren, Eigenschaften, Wiederherstellen, Endgueltig loeschen,
   Papierkorb leeren; Strg+V legt nichts hinein, Strg+X nimmt nichts heraus (danach fügt Strg+V im Benutzerverzeichnis die vorher kopierte Datei ein).
2. **Behoben (fix/hilfe-speichern):** Speichern in `/sys/doc` zeigte die Rohform des Fehlers („cause='ForeignMount' …“), und die Statuszeile der Hilfe bot
   „Strg+S: speichern“ an. Jetzt: nach dem Öffnen „Nur lesbar. Strg+O: andere Datei“, beim Speichern „Nur lesbar: unter anderem Pfad speichern.“
   (`TextEditorApp`); `FileService` lehnt Schreiben unter `/proc`, `/sys` und `/dev` mit `cause='VirtualReadOnly'` ab (Tests in `HandbookTests`).
3. **Offen (P3):** Die Editor-Meldung „Ungespeichert: zuerst speichern oder Fenster schliessen“ ist bei 800 px Fensterbreite abgeschnitten.
4. **Offen (P3):** Bei 1024×768 ist der Hinweis rechts der Suchzeile abgeschnitten („Enter: weiter | Umschalt+Ent“).
5. **Offen (P3):** Die Statuszeile nach dem Einfügen nennt den Quellnamen („Eingefuegt: notiz.txt“) statt der Kopie; die Auswahl bleibt auf der Quelle.
   Zahlwort: „mit 1 Eintraegen“, „1 Dateien werden endgueltig geloescht“.
6. **Hinweis:** Die Vorschau erscheint erst ab 1400 px Fensterbreite (Handbuch); im Standardfenster bei 1920×1080 also nur maximiert.
7. **Hinweis:** `logout` im Terminalfenster meldet nur die Shell dieses Terminals ab (Reiter zeigt danach das neue Konto); Fenster und Desktop bleiben beim
   bisherigen Konto. Für den Normalbenutzer wurde deshalb in der Textshell ab- und angemeldet. Verhalten außerhalb von F, nicht geändert.

Nicht geprüft (offen):

- **F2, F13** sind noch nicht in der Story: `rm -r`, `cp -r`, Alias nach Neustart, `help <Befehl>`; ebenso die aus F1 verschobene Gastabnahme
  (200 Dateien kopieren und löschen mit Dauer, Strg+C, zweites Terminal, Grenze gegen 60 s; F2 hat sie inzwischen auf 300 Einträge gesenkt, gilt auch für Explorer-Löschen/-Kopieren). Im Explorer wurde nur ein Ordner mit einer Datei kopiert und gelöscht.
- Abbruch eines laufenden Kopier- oder Löschauftrags mit Esc, Eigenschaften eines Ordners, Sortieren nach Größe und Typ, Umschalt+Entf, Papierkorb-Grenze 400.
- Natives Programm mit Endlosschleife schließen (`LINUXRUN WINDOW SIGTERM/SIGKILL`); braucht einen `ZehOSLinuxRun`-Bau.
- Dateidialog im Speichermodus und **Durchsuchen** in der Personalisierung (in F10 beim Autor im Gast belegt, hier nicht wiederholt).
- Prüfung des Images mit Prüfwerkzeugen nach dem Lauf (Wegwerfplatte wurde verworfen), VMware, TCG.
