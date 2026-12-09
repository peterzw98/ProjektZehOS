# Gastprüfliste Desktop-Gruppe (DE, Entwurf)

Entwurf für Paket DE (#1074) aus `docs/superpowers/plans/2026-12-08-bedienbarkeit-d-desktop.md`, Abschnitt „DE – Handbuch und Gastprüfung“.
Stand: `feature/bedienbarkeit` @`b4a50428b` (D0–D9, D9b, S6 gemergt). **Nichts davon ist ausgeführt.** Grundlage sind die
`[FERTIG]`-Meldungen der Pakete D0–D9 vom 9. Dezember (IRC `#first`); was dort „geprüft“ heißt, steht in Spalte „schon belegt“.

## Umgebung

| Kürzel | Aufbau | Wer |
| --- | --- | --- |
| Q-1080 | QEMU/KVM auf MSI, 1920 × 1080, Schrift 16 × 32, USB-Tablet, Tastatur gefangen (`-display` mit Grab) | Engineer mit KVM oder Clerk |
| Q-1024 | wie Q-1080, Anzeige in den Einstellungen auf 1024 × 768 umgestellt (Schrift 8 × 16) | dito |
| Q-REC | Recovery-ISO (`-p:ZehOSRecovery=true`), `scripts/test-desktop-guest.py --recovery` | dito |
| V-1080 / V-1024 | VMware Workstation auf Windows-Host, gleiche Auflösungen | Mensch oder Agent mit VMware |

- Schreibende Schritte (Bildschirmfoto, Einführungsflag, Konten) nur auf einer **Kopie** des Datenimages, nie auf `.tools/qemu/data-fat32.img`.
- Konten: `admin` (Administrator) und ein Normalbenutzer `nutzer` (in der Kopie anlegen, z. B. über Einstellungen > Konten).
- Vorhandene Skripte: `scripts/test-desktop-guest.py` (Grundablauf, schließt die Einführung, `--recovery`), `scripts/test-screenshot-guest.py` (D8).
  Für Rechtsklick, Andocken per Maus, Meldungen und Win-Tasten gibt es **kein Skript**; Eingaben über QMP (`scripts/guest_keys.py`) und Bildschirmfotos.

## Liste je Paket

Spalten: Q = QEMU-Gast, V = VMware. Jede Zeile gilt für Admin; „NA“ = zusätzlich als Normalbenutzer.

| Nr. | Paket | Prüfschritt | Erwartung | Umgebung | schon belegt |
| --- | --- | --- | --- | --- | --- |
| 1 | D0/D2 | LWin und RWin einzeln drücken (Tastatur gefangen) | Code 91/92 kommt an, Startmenü klappt auf/zu | Q-1080, V-1080 | nein (Grenze im Plan: nur im Code belegt) |
| 2 | D0 | neuntes Fenster öffnen (Terminal, Dateien, Editor, Einstellungen, Taskmanager, Pong …) | Meldung „Es sind schon acht Fenster offen …“, einmal | Q-1080, Q-1024 | nur Host |
| 3 | D0 | bei 1024 × 768 ein Fenster mit Mindestbreite > Fläche öffnen | Meldung „Der Bildschirm ist fuer weitere Fenster zu klein.“ oder Fenster öffnet (Terminal 640 px) | Q-1024 | nein |
| 4 | D1 | Fenster per Maus an linken/rechten Rand ziehen, an oberen Rand ziehen | links/rechts halbe Breite, oben maximiert | Q-1080, Q-1024 (nur Terminal, DE9), V-1080 | nein |
| 5 | D1 | angedocktes Fenster an der Titelleiste greifen | alte Größe, bleibt unter dem Zeiger | Q-1080 | nein |
| 6 | D1 | bei 1024 × 768 Editor/Dateien andocken | wird abgelehnt (DE9), Fenster unverändert | Q-1024 | nein |
| 7 | D1 | Auflösung 1920 → 1024 mit angedocktem Terminal und angedocktem Editor | Terminal bleibt in der Hälfte, Editor wird wiederhergestellt | Q-1080 → Q-1024 | nein |
| 8 | D2 | Win+E, Win+D zweimal, Win+I, Win+←/→/↑/↓ | Dateien, Desktop zeigen/zurück, Einstellungen, Andocken/Maximieren/Wiederherstellen/Minimieren | Q-1080, Q-1024, V-1080 | nein (nur Host, 15+3 Tests) |
| 9 | D2 | Win+E mit Fokus im Editor; Win+A | kein „e“/„a“ im Text (DE3) | Q-1080 | nein |
| 10 | D2 | Win im Vollbild (F11) | geht ans Fenster, kein Menü (DE2) | Q-1080 | nein |
| 11 | D2 | Alt+F1 (Ersatz, DE1) | Startmenü | Q-1080, V-1080 (Windows-Host fängt Win teils ab) | nein |
| 12 | D3 | Zeiger 0,6 s auf Start, Starter, Fenstersymbol, Punkt, Netz, Uhr; dann Taste/Klick | Tooltip mit passendem Text, verschwindet | Q-1024 (8 × 16, Rand rechts), V-1080 | Q-1080 (engineer, Leiste, Klick/Taste) |
| 13 | D4 | Rechtsklick auf freie Fläche, Desktopsymbol, Fenstersymbol in der Leiste, Starter | Menüs wie Plan-Tabelle D4, Einträge wirken | Q-1080, Q-1024, V-1080 | nein (Skript hat keinen Rechtsklick) |
| 14 | D4 | Rechtsklick in ein Fenster; Menü offen + Alt+Tab, Esc, Klick daneben | geht ans Fenster; Menü schließt ohne Aktion | Q-1080 | nein |
| 15 | D4 | Menü am rechten/unteren Rand öffnen | bleibt sichtbar | Q-1024 | nein |
| 16 | D5 | Netzsymbol klicken, „Netzwerkeinstellungen“ | Seite Netzwerk öffnet; Klick innen hält offen | Q-1024, V-1080 | Q-1080 als Admin (senior) |
| 17 | D5 | dasselbe als **NA** | kein Knopf „Netzwerkeinstellungen“ | Q-1080 | nur Host (`FlyoutButton_HiddenForNormalUser`) |
| 18 | D7 | Netzwerk im Gast trennen und verbinden (QMP `set_link`) | „Netzwerk: Keine Verbindung“, dann „Netzwerk: Verbunden, IPv4 …“; nicht beim Start | Q-1080, V-1080 | nein |
| 19 | D7 | Klick auf die Uhr; Esc; Abmelden und als NA anmelden | Verlauf neueste oben; Esc schließt; Verlauf nach Kontowechsel leer | Q-1080 | nein |
| 20 | D7 | Meldung bei 1024 × 768 (lange Zeile) | unten rechts über der Leiste, nicht abgeschnitten über den Rand | Q-1024 | nein |
| 21 | D8 | Strg+Alt+P zweimal, Datei im Dateimanager öffnen | zwei BMP im Home, Meldung, Bild ohne Zeiger/Tooltip/Meldung | Q-1024, V-1080 | Q-1080 Admin + zweites Konto (`test-screenshot-guest.py`), Bildinhalt nicht |
| 22 | D8 | Strg+Alt+P als **NA** | Datei im eigenen Home, nicht im Admin-Home | Q-1080 | Q-1080 (zweites Konto; Rolle im Skript prüfen) |
| 23 | D9 | erstes Anmelden eines **neuen** Kontos (NA) | Einführung erscheint, Text passt, kein Wortbruch | Q-1080, Q-1024 (8 × 16) | Q-1080 Admin (engineer, D9b) |
| 24 | D9 | Einführung schließen, ab-/anmelden; Haken „wieder zeigen“ | erscheint nicht mehr / erscheint wieder | Q-1080 | nur Host |
| 25 | D9 | Startmenü > „Einführung“ zweimal | ein Fenster (ActivateExisting) | Q-1080 | nur Host |
| 26 | alle | Esc und F4 mit offenem Startmenü, Kontextmenü, Tooltip, Netz-Ausklapper, Verlauf | Esc schließt erst die Überlagerung, F4 wechselt sofort zur Textshell; zurück ohne Reste | Q-1080 | nein |
| 27 | DE8 | Recovery-ISO bauen und starten (`test-desktop-guest.py --recovery`) | bootet, keine Einführung, Anzeigeänderungen ohne Fehler | Q-REC | nur Bau (D0: Recovery-Bau 0/0); Start nein |
| 28 | alle | serielles Protokoll nach jedem Lauf | keine `Error`-Zeile, kein Kennwort | alle | je Lauf |

## Reihenfolge und Aufwand (Schätzung)

1. Q-1080 Admin: 1, 2, 4, 5, 8–14, 16, 18, 19, 21, 25, 26 (ein Lauf, rund 20 min, ISO frisch von `feature/bedienbarkeit`).
2. Q-1080 NA mit Image-Kopie: 17, 19, 22, 23, 24 (rund 10 min).
3. Q-1024: 3, 6, 7, 12, 13, 15, 16, 20, 21, 23 (rund 15 min).
4. Q-REC: 27 (rund 5 min).
5. VMware: 1, 4, 8, 11, 12, 13, 16, 18, 21 (Mensch; QEMU belegt nichts für VMware).

Ein Gast zur Zeit auf MSI (Slot vom Lead). Was nicht läuft, bleibt im DR-PR als „offen“.

## Offene Fragen an den Lead

- Kommen die Win-Tasten in Q nicht an (Nr. 1), bleibt D2 ohne Wirkung; Entscheidung über Ersatzkürzel liegt laut Plan bei Peter.
- Soll für Rechtsklick/Andocken/Meldungen ein Gastskript entstehen (wiederholbar), oder reicht ein Handlauf mit Bildschirmfotos?
