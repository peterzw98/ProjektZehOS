# Gastprüfliste Desktop-Gruppe (DE)

Entwurf für Paket DE (#1074) aus `docs/superpowers/plans/2026-12-08-bedienbarkeit-d-desktop.md`, Abschnitt „DE – Handbuch und Gastprüfung“.
Stand: `feature/bedienbarkeit` @`b4a50428b` (D0–D9, D9b, S6 gemergt). Spalte „schon belegt“ fasst die `[FERTIG]`-Meldungen der Pakete
D0–D9 vom 9. Dezember (IRC `#first`) zusammen; was die DE-Läufe am 9. Dezember ergeben haben, steht unter [Ergebnisse](#ergebnisse-9-dezember).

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
  Antwort Lead: Skript. Umgesetzt als `scripts/test-desktop-usability-guest.py` (siehe unten).

## Ergebnisse (9. Dezember)

Umgebung: MSI, QEMU/KVM (`-cpu qemu64,+rdrand,+rdseed`, 512 MiB, 1 CPU, `-vga std` = 1920 × 1080 bzw. `-vga vmware` = 1024 × 768), Wegwerfplatte
je Lauf (`create_disk`, nie `.tools/qemu/data-fat32.img`), ISO frisch gebaut (`dotnet build … --no-incremental -warnaserror`, 0 Warnungen/0 Fehler).
Bedient per QMP (Tasten, Tablet-Klicks, Rechtsklick, Ziehen in zehn Schritten), geprüft per Bildschirmfoto und seriellem Protokoll. Werkzeug: ein
Handlauf-Treiber außerhalb des Repos (kein wiederholbares Skript). VMware ist nicht geprüft.

### Wiederholbares Gastskript

`python3 scripts/test-desktop-usability-guest.py --iso <ISO> --accel kvm` (Q-1080, Admin, Wegwerfplatte, rund 95 s) deckt per Bildvergleich ab:
Nr. 1 (LWin/RWin), 4 (Andocken links/rechts/oben per Maus, Bild gleich Win+Links/Rechts/Hoch), 5 (angedocktes Fenster greifen löst es),
8 (Win+D zweimal, Win+E, Win+I, Win+Runter), 13/14 teilweise (Menü auf freier Fläche, Esc ohne Aktion, „Terminal oeffnen“),
18/19 (Meldung bei `set_link` aus/an, Verlauf über die Uhr, Esc). Texte prüft es nicht (nur Bilder); 1024 × 768, Normalbenutzer, Leisten-Menüs,
Vollbild und VMware bleiben Handlauf. Drei Läufe bestanden (ISO mit dem Code von `7630a2321`) (93–94 s).

### Lauf 1: Q-1080, Admin (ISO von `b4a50428b`)

| Nr. | Ergebnis |
| --- | --- |
| 1 | ok: LWin und RWin einzeln öffnen und schließen das Startmenü (QEMU leitet `meta_l`/`meta_r` weiter). |
| 2 | ok: Bei acht Fenstern bringt das neunte die Meldung, einmal. **Befund F1** (Umbruch mitten im Wort, „Fe/nster“). |
| 4 | ok: Ziehen an den linken/rechten Rand dockt in die Hälfte, an den oberen Rand maximiert. Ein maximiertes Fenster lässt sich an der Titelleiste nicht ziehen (so gebaut, `WindowManager.cs`, `edges`/`ContentY`); Win+↓ stellt es wieder her. |
| 5 | ok: Angedocktes Fenster greifen stellt die alte Größe her, waagerecht bleibt es unter dem Zeiger; senkrecht klemmt ein hohes Fenster (Taskmanager) in die Fläche. |
| 8 | ok: Win+E, Win+D zweimal (zeigen/zurück), Win+I, Win+←/→/↑/↓. Win+E öffnet bei offenem Dateimanager ein zweites Fenster. |
| 9 | ok: Win+A und Win+E mit Fokus im Editor-Pfadfeld schreiben kein „a“/„e“. |
| 10 | offen: F11-Vollbild gibt es nur für native Linux-Apps (`NativeWindowApp`); ohne installiertes Paket im Gast nicht prüfbar. |
| 11 | ok: Alt+F1 öffnet das Startmenü (auch Grundlage aller Skripte). |
| 12 | ok (1080): Tooltips an Starter, Netz („Verbunden“), Uhr (Datum); verschwinden mit Taste. |
| 13 | ok: Menüs auf freier Fläche, Desktopsymbol, Starter („Oeffnen“), Fenstersymbol („Minimieren“/„Wiederherstellen“, „Schliessen“) wie Plantabelle D4; „Schliessen“ und „Terminal oeffnen“ wirken. |
| 14 | ok: Rechtsklick ins Terminal zeigt dessen eigenes Menü; Menü offen + Alt+Tab wechselt ohne Aktion. |
| 16 | ok (1080): Ausklapper zeigt „Verbunden“, IPv4, Knopf „Netzwerkeinstellungen“; Esc schließt. |
| 18 | ok: `set_link net0 off` → Fehlermeldung „Netzwerk: Keine Verbindung“ (roter Rand), `on` → „Netzwerk: Verbunden …“ (im Verlauf); beim Start keine Meldung. |
| 19 | ok (Admin): Verlauf neueste oben, Esc schließt. **Befund F2** (Einträge nach 15 Zeichen abgeschnitten). |
| 21 | ok (1080): Strg+Alt+P zweimal, Meldung, zwei BMP (6 220 854 Byte) in `home/tester` (Platte nach dem Lauf gelesen). **Befund F3** (Name in UTC). Datei im Dateimanager öffnen: nicht geprüft. |
| 23 | ok (Admin, erste Anmeldung): Einführung erscheint, Text ohne Wortbruch. **Befund F4** (Knopf „Schliesse“ gekappt). |
| 25 | ok: Startmenü > „Einfuehrung“ zweimal ergibt ein Fenster. |
| 26 | ok: Startmenü offen + Esc schließt nur das Menü (kein Wechsel), Kontextmenü offen + F4 wechselt sofort, F4 zurück ohne Reste; Esc ohne Überlagerung wechselt zur Textshell. |
| 28 | ok: keine `Error`-Zeile im seriellen Protokoll. |

### Lauf 2: Q-1080, Normalbenutzer `nutzer` (ISO von `d812293fb`, mit F1–F4)

Konto in der Textshell angelegt (`user add nutzer user`), `logout`, Anmeldung als `nutzer`, F4.

| Nr. | Ergebnis |
| --- | --- |
| 17 | ok: Netz-Ausklapper zeigt Status und IPv4, **kein** Knopf „Netzwerkeinstellungen“. |
| 19 | ok: Verlauf nach Kontowechsel „Keine Meldungen“ (Admin hatte vorher die Bildschirmfoto-Meldung). |
| 22 | ok: Strg+Alt+P als `nutzer` legt `home/nutzer/Bildschirmfoto-20261209-065810-2.bmp` an; `home/tester` behält nur das Admin-Foto. Name in Ortszeit (F3 bestätigt). |
| 23 | ok: Einführung beim ersten Anmelden des neuen Kontos; Knopf „Schliessen“ vollständig (F4 bestätigt). |
| 24 | ok: Schließen, ab-/anmelden: keine Einführung. Startmenü > „Einfuehrung“, Haken setzen, schließen, ab-/anmelden: erscheint wieder. |
| 28 | ok: keine `Error`-Zeile. |

### Lauf 3: Q-1024 (`-vga vmware`, startet mit 1024 × 768; ISO `d812293fb`)

| Nr. | Ergebnis |
| --- | --- |
| 3 | ok: Editor, Terminal, Dateien, Einstellungen öffnen (Dateien/Einstellungen füllen die Fläche); keine „zu klein“-Meldung nötig. |
| 6 | ok: Win+← auf den Editor dockt nicht (DE9), Fenster unverändert; das Terminal dockt. |
| 7 | ok (zweiter Handlauf, ISO `11e4247d1`): bei 1920 Editor links, Terminal rechts angedockt, in den Einstellungen auf 1024 × 768: Terminal bleibt in der rechten Hälfte, Editor wird wiederhergestellt (DE9). Der erste Versuch war durch einen Bedienfehler (zweites Win+↓) nicht verwertbar. |
| 12 | ok: Uhr-Tooltip am rechten Rand vollständig („Mittwoch, 9. Dezember 2026“). |
| 13, 15 | ok: Menü auf freier Fläche unten rechts klappt nach links/oben und bleibt sichtbar. |
| 16 | ok: Ausklapper vollständig sichtbar. |
| 20 | ok: „Netzwerk: Keine Verbindung“ unten rechts, an Leerzeichen umbrochen (F1 bestätigt). Ein Tooltip des Netzsymbols überdeckt kurz die zweite Zeile (kosmetisch, nicht behoben). |
| 23 | ok (Admin): Einführung mit 16 × 32-Schrift; der letzte Absatz liegt unter dem Rand und ist nur per Rollen sichtbar. |
| 28 | ok: keine `Error`-Zeile. |

Abweichung vom Plan: Bei 1024 × 768 bleibt die Schrift 16 × 32 (Plan nahm 8 × 16 an). Nebenbefund außerhalb D: Einstellungen > Benutzer kappt bei 1024 × 768
den Knopf „Rolle aendern“ („Rolle aende“, S2; dem Lead gemeldet, hier nicht geändert).

### Lauf 4: Q-REC (`scripts/test-desktop-guest.py --recovery`)

- ISO von `b4a50428b`: bootet bis „Textshell ist bereit.“, `shutdown` ok, aber **Fehlschlag** durch eine unerwartete Error-Zeile
  `Error Network: Netzwerkeinstellungen: cause='RootNotMountPoint'` (**Befund F5**, aus S0: `Kernel.cs` lädt die Netzwerkeinstellungen auch ohne Datenplatte).
- ISO von `11e4247d1` (mit F5): `--recovery` bestanden (Boot, Textshell, `shutdown`); dazu normal und `--nodisk` mit dem normalen ISO bestanden.

### Befunde und Fixes (Branch `feature/bedienbarkeit-de`)

| Befund | Paket | Fehler | Fix, Test |
| --- | --- | --- | --- |
| F1 | D7 | Meldungen brechen nach fester Zeichenzahl um, auch mitten im Wort („Fe/nster“, „gespei/chert“). | `DesktopNotices.Lines` bricht an Leerzeichen um; `DesktopNoticesTests.Lines_BreakAtSpaces_LongWordCut`. |
| F2 | D7 | Verlauf hinter der Uhr: jeder Eintrag einzeilig, bei 16-px-Glyphen nur 15 Zeichen („Netzwerk: Verbu“). | Einträge umbrechen, Uhrzeit nur in der ersten Zeile; `History_LongEntry_WrapsIntoSecondRow` (ohne Fix 62 statt 126 px). |
| F3 | D8 | Bildschirmfoto-Name in UTC (`…-055153-…` bei Uhr 06:51). | `LocalTime.FromUtc` wie die Uhr; `DesktopScreenshotTests` erwarten 04:04:05 MEZ (ohne Fix zwei Fehlschläge). |
| F4 | D9 | Knopf „Schliessen“ der Einführung fest 160 px, bei 16-px-Glyphen „Schliesse“. | Breite nach Beschriftung wie `UiConfirm`; `IntroTests.CloseButton_FitsLabel_With16pxGlyphs`. |
| F5 | S0 | Ohne Datenplatte (Recovery, `--nodisk`) schreibt der Boot `Error Network: Netzwerkeinstellungen: … RootNotMountPoint`; `test-desktop-guest.py --recovery` scheitert daran. | `Kernel.cs` lädt beim Boot nur bei eingebundener Platte (danach lädt `OnStorageChanged`). Kernel ist nicht im Hostbuild; Test ist der Recovery-Gastlauf. |

### Nicht geprüft

VMware (Lauf 5, alle V-Zeilen); Nr. 10 (kein natives Vollbild ohne Paket); Nr. 21 „Datei im Dateimanager öffnen“; Rechtsklick-Menüs als Normalbenutzer;
Recovery mit Anzeigeänderung.

