# Ladybird N7: Bestandsaufnahme gegen master und Entwurf für den Ausbau der Oberfläche

Stand 6. Dezember 2026, `master` @`ebdbe32d7`, Ladybird-Pin `6fba5b78`, veröffentlichtes Paket `ladybird 0.0.0-r2` (#885).
Auftrag lead1 (#986): Bestandsaufnahme zu #830 (JIT) und #831 (Oberfläche); für #831 ein Entwurf (a) bestehende Leiste
polieren und (b) neu: Einstellungen, Verlauf, Zoom, Vollbild. Peters Entscheidungen vom 6. Dezember (über lead1) stehen in Abschnitt 6
und sind in die Abschnitte 1, 4 und 5 eingearbeitet.
Gelesen wurden nur `master`, die Patches unter `pkgs/ladybird/patches/` und der Ladybird-Quelltext am Pin. Gebaut und im Gast
ausgeführt wurde für dieses Dokument nichts.

## 1. #830 N7-A JIT: Stand

| Paket | Stand auf `master` | Beleg |
| --- | --- | --- |
| A0 Befund | erledigt | `docs/superpowers/specs/2026-12-03-ladybird-n7a-jit-befund.md` |
| A1 Gastprobe | erledigt, Probe auf `master` | `scripts/jit-probe.c`, `scripts/test-jit-probe-guest.py`, `docs/LINUX_ABI.md` (W^X) |
| A2 Kernellücken | entfallen: mprotect-Weg reicht, kein Kernelpatch | Plan N7-A, Folgerung aus B1–B12; Patch 0009 begrenzt `pkey_*` auf glibc |
| A3 Bau | erledigt, Paket `0.0.0-r2` ist der JIT-Bau, JIT ab Werk an (Peter, #885) | `pkgs/ladybird/ABNAHME.md` „N7-A3“, `pkgs/ladybird/README.md` |
| A4 Messung | erledigt, 69/69 Gastläufe (KVM smp1/smp4, TCG) | `docs/superpowers/specs/2026-12-04-ladybird-n7a4-messung.md` |
| A5 Sicherheit | Bericht nachgetragen (A4, „JIT an“, `memfd`) im PR zu diesem Dokument | `docs/superpowers/specs/2026-12-03-ladybird-n7a-sicherheit.md` |

**Noch offen für den Abschluss von #830:**

1. A5 nachziehen (Doku): A4-Ergebnis und Peters Freigabe „JIT an“ (#885) eintragen. **Erledigt** im PR zu diesem Dokument.
2. **Entscheidung Peter:** Die Doppelabbildung einer `memfd` (eine Sicht RW, eine RX) ist seit 3. Dezember nur **vorläufig** erlaubt (N7-Plan, offene Frage 1). Der JIT braucht sie nicht (B6). Vorschlag: so lassen, bis ein Dienst sie braucht; dann neu entscheiden. **Peter, 6. Dezember: vorläufig so lassen.**
3. Nicht gemessen: Zahl der `mprotect`-Aufrufe und Abschüsse je Lauf (Ursache des Zuschlags bei `sort.js`, A4 Befund 2), `js.html` im Fenster, PSS. VMware, WHPX, Hardware offen (Sammelblock #925).
4. Nebenbefund A4/7: `for` auf oberster Ebene in `js -c` endet mit `Maximum call stack size exceeded`, auch unter Linux. Upstream-Verhalten, nicht ZehOS.
5. Aufräumen (Mensch): `task/lb-jit-paket-bau` (Runbook, 3 Commits, nicht gemergt; #866 ist geschlossen) und die gemergten `task/lb-n7-*`-Branches.

**Empfehlung:** #830 nach dem Merge dieses Dokuments schließen (Punkte 1 und 2 erledigt); Punkt 3 als Messpaket für einen Engineer, wenn gewünscht.

## 2. #831 N7-B Oberfläche: Stand

| Paket | Inhalt | Stand auf `master` |
| --- | --- | --- |
| B1 | Leiste: Werkzeugleiste, Adressfeld, Zurück/Vor/Neu laden/Stopp, Ladebalken | `ui-zehos-5-leiste.patch` |
| B2 | Fehler- und Startseiten (deutsch) | `ui-zehos-6-seiten.patch`, `pkgs/ladybird/zehos-seiten/` |
| B3 | Suche im Adressfeld (Google) | `ui-zehos-6-suche.patch` |
| B4 | Tabs, höchstens 8, Überlaufliste | `ui-zehos-7-tabs.patch`, [Abnahme](2026-12-04-ladybird-n7b4-abnahme.md) |
| B5 | Lesezeichen (Strg+D, Stern, Leiste, `~/.ladybird/lesezeichen.tsv`) | `ui-zehos-8-lesezeichen.patch`, [Abnahme](2026-12-04-ladybird-n7b5-persistenz.md) |
| B6 | Download-Panel, `~/Downloads/` | `ui-zehos-9-downloads.patch`, Plan N7-B Abschnitt B6 |

Damit ist der ursprüngliche Umfang von #831 umgesetzt. Offen laut Abnahmen: TCG-Zeiten für Tabs und Lesezeichen, VMware, WHPX, gezielter
Ausfall eines einzelnen WebContent bei mehreren Tabs (`pkgs/ladybird/README.md`, Tabelle). Parallel läuft #945 (Laser): Absturz bei
mehreren Tabs und weißes Bild nach einigen Sekunden; das gehört vor jede Politur, weil es dieselben Dateien berührt.

## 3. Entwurf (a): bestehende Leiste polieren

Lücken, die der Code zeigt (gezählt in den `+`-Zeilen von `ui-zehos-*.patch`):

| Nr | Lücke | Befund | Vorschlag | Aufwand |
| --- | --- | --- | --- | --- |
| a1 | Dunkles Design nie aktiv | `ChromeBar(level, *m_font, false)`: das dunkle Thema aus dem Entwurf ist gebaut, aber fest aus | Schalter in den Einstellungen (b1), Vorgabe hell | klein |
| a2 | Keine Zwischenablage | Frontend meldet `supports_clipboard_type` als nicht unterstützt; `libzehos` hat keine Zwischenablage | Zuerst nur innerhalb des Browsers (Adressfeld und Seite, Strg+C/V/X/A); eine systemweite Zwischenablage braucht eine neue Kernelschnittstelle und ist ein eigenes Paket | mittel / groß |
| a3 | Kein Kontextmenü | 0 Treffer für `context_menu`; Rechtsklick tut nichts Sichtbares | Schwebendes Menü wie die Tabliste: Link in neuem Tab, Link-Adresse kopieren (nach a2), Zurück, Neu laden | mittel |
| a4 | Keine Suche in der Seite | 0 Treffer für Find-in-Page | Strg+F öffnet eine Suchzeile unter der Werkzeugleiste (Ladybird `find_in_page`), Enter/Umschalt+Enter weiter/zurück | mittel |
| a5 | Adressfeld ohne Vorschläge | Ladybird bringt `Autocomplete`/`Omnibox` mit, ungenutzt | Liste unter dem Feld aus Lesezeichen und (nach b2) Verlauf; keine Netzanfragen an Suchanbieter | mittel, nach b2 |
| a6 | Mittelklick, Strg+Klick | ein Treffer für Mittelklick, kein „Link in neuem Tab“ | Mittelklick und Strg+Klick öffnen einen Tab (Grenze 8 bleibt) | klein |
| a7 | Robustheit | #945 (Laser) | erst #945 abschließen, dann Politur auf dem Stand bauen | — |

Nicht vorgeschlagen: Favicons (bewusst ausgelassen, Plan B4), Animationen (Entwurf 2 schließt sie aus).

## 4. Entwurf (b): neue Funktionen

### b1 Einstellungen

- **Was Ladybird schon hat:** `about:settings` (`Base/res/ladybird/about-pages/settings.html`, `LibWebView/WebUI/SettingsUI.cpp`) und
  `WebView::Settings` mit JSON-Datei im Profil (`Settings::create(settings_path)`). Der Hub registriert die WebUI-Seiten (`Services/Hub/ConnectionFromUI.cpp:43`).
- **Entscheidung Peter (6. Dezember):** eigene deutsche Seite, **nicht** `about:settings`. Die Seite folgt dem Stil der B2-Seiten
  (`pkgs/ladybird/zehos-seiten/`), erreichbar über ein Menü „⋮“ rechts in der Werkzeugleiste (32×32, neben dem Download-Knopf) und Strg+Komma.
  Einträge: helles/dunkles Design (a1), Startseite, Suchmaschine (Vorgabe Google, Auswahl aus den Anbietern in `SearchEngine.cpp`), Verlauf löschen (b2).
  Gespeichert wird über `WebView::Settings` (JSON im Profil `~/.ladybird/`), damit Zoom je Host und Suchmaschine denselben Speicher nutzen.
- **Offen für den Plan:** wie die eigene Seite die Werte liest und schreibt (eigene WebUI-Registrierung im Hub wie `SettingsUI` oder Frontend-Dialog);
  entscheidet der Senior beim Planen nach dem Code am Pin.

### b2 Verlauf

- **Was Ladybird schon hat:** `HistoryStore` (SQLite über `LibDatabase`), Seite `about:history`, Verwendung im `Omnibox`.
- **Risiko (nicht belegt):** Die Datenbank liegt im Profil und braucht SQLite-Dateisperren, `fsync` und wachsende Dateien im 64-MiB-Kontingent von `~/.ladybird`.
  Ob SQLite im ZehOS-Linux-Pfad auf FAT32 läuft, ist ungeprüft. Ohne schreibbares Profil fällt Ladybird auf `HistoryStore::create_disabled()` zurück.
- **Vorschlag:** Erst eine Gastprobe (Opus, klein): Verlauf an, drei Seiten besuchen, Browser schließen, wieder öffnen, `about:history` zeigt sie;
  Datenplatte als isolierte Kopie. Scheitert SQLite, Rückfall: Verlauf nur im Speicher je Sitzung (wie heute `Zurück/Vor`) und eine einfache Liste in der Leiste.
  Bedienung: Strg+H öffnet `about:history`; Eintrag „Verlauf löschen“ in den Einstellungen.
- **Gastprobe (6. Dezember, Branch `task/lb-verlauf-probe`):** `scripts/sqlite-history-probe.c` bildet Ladybirds Verlaufsspeicher nach
  (LibDatabase: `History.db`, `journal_mode=WAL`, `synchronous=NORMAL`; Tabelle und Upsert wie `HistoryStore.cpp:150/220`; zweite Verbindung
  wie der Omnibox-Worker, `AutocompleteService.cpp:117`), `scripts/test-sqlite-history-guest.py` fährt sie auf einer neuen FAT32-Platte
  (`linux-root-disk.py`) über zwei Starts: drei Besuche schreiben und geordnet schließen, lesen, drei Besuche ohne `sqlite3_close` (wie ein
  mit F4 beendeter Browser, WAL bleibt liegen), `shutdown`, neu starten, beide Datenbanken lesen (`integrity_check`, genau drei Einträge) und
  einen Besuch nachtragen; nach jedem Start prüft Python-sqlite3 eine Rohkopie. Ergebnis mit master `90ef23239` (`-p:ZehOSLinuxRun=true`,
  ISO `54969660…`), SQLite 3.50.2, QEMU/KVM smp1 und smp4: je **5/5 Schritte**, Kernel ohne Halt, Host-Prüfung ok; die zweite Verbindung sah
  jeden Besuch sofort, das liegengebliebene WAL wurde nach dem Neustart eingespielt. TCG, VMware und Ladybird selbst nicht geprüft.
  Grenze dieses Laufs: Beide Verbindungen lagen im selben Prozess und teilen sich in SQLite das `-shm`-Mapping und die Sperren; das belegt
  keine Kohärenz zwischen Prozessen. Nachtrag (Branch `task/lb-verlauf-probe-p3`): Ein `fork`-Kind liest bei `write` und `abort` mit eigener
  Verbindung mit (eigenes `-shm`-Mapping über `MAP_SHARED`, `fcntl`-Sperren V28b) und sah ebenfalls jeden Besuch; master `2f25dbad9`
  (Kernel unverändert seit `90ef23239`, dieselbe ISO), KVM smp1 und smp4 je 5/5, Host-Prüfung ok. Die Ladybird-Zeilenangaben oben stammen
  aus der Quelle am Pin `6fba5b78`.
- **Befund zum Plan:** Am Pin gehört der Verlauf zum Qt-Frontend: `UI/Qt/Application.cpp:1489` (`create_history_store`, eigene `History.db`)
  und `UI/Qt/HistoryPage.cpp` (WebUI für `about:history`); der Hub und das ZehOS-Frontend haben keinen `HistoryStore`. „Verlauf an“ ist
  also kein Schalter, sondern Portierung dieser beiden Teile ins ZehOS-Frontend (Paket 4). Ablage: `XDG_DATA_HOME` liegt im
  Arbeitsspeicher (`LinuxHome.cs:94`); für einen bleibenden Verlauf muss die Datenbank nach `~/.ladybird/` (64-MiB-Kontingent).
- **Empfehlung:** SQLite-Verlauf wie Ladybird umsetzen (kein Rückfall nötig). Rückfall nur, wenn Paket 4 im Ladybird-Gastlauf mit
  `~/.ladybird/History.db` scheitert: `HistoryStore::create(FaviconStore&)` (Speicher je Sitzung) wie Qt bei einem Öffnungsfehler.

### b3 Zoom

- **Was Ladybird schon hat:** `ViewImplementation::zoom_in/zoom_out/reset_zoom/set_zoom`, Zoom je Host in den Einstellungen gespeichert
  (`ViewImplementation.cpp:879-898`).
- **Vorschlag:** Strg+Plus, Strg+Minus, Strg+0; im Adressfeld rechts eine Pille „110 %“, nur wenn ≠ 100 %, Klick setzt zurück. Kein Zoom mit dem Mausrad.
- **Aufwand:** klein; Gastprobe Pixelvergleich bei 100 % und 150 % wie N6-E.

### b4 Vollbild

- **Was es gibt:** Der Desktop maximiert Fenster schon (`WindowManager.Maximize`, `ProjektZeh/Graphics/WindowManager.cs:275`) und meldet die
  neue Größe an native Fenster (`ZEHOS_EV_RESIZE`, `ui-zehos-4-groesse.patch`). Ladybird kennt Element-Vollbild (`on_fullscreen_window`,
  `view_fullscreen_window` in `HubClient.ipc:377`, `set_is_fullscreen`).
- **Lücke:** Echtes Vollbild ohne Rahmen und Taskleiste gibt es im Desktop nicht; `libzehos` (`pkgs/libzehos/zehos.h`, API 1) hat keinen Aufruf dafür.
- **Entscheidung Peter (6. Dezember):** echtes Vollbild, für F11 und Element-Vollbild; F4 und Esc bleiben bei ZehOS. Stufe 1 entfällt als Ziel
  und bleibt nur als möglicher Zwischenschritt.
- **Umsetzung:**
  1. ~~F11 = maximieren~~ (nur Zwischenschritt, kein eigenes Paket).
  2. **Echtes Vollbild** (Kernel, Opus): neuer `ioctl` `ZEHOS_IOC_FULLSCREEN` (additiv, `ZEHOS_API_VERSION` bleibt 1 oder wird 2, zu entscheiden), Desktop zeichnet nur noch dieses Fenster.
     F11 und Element-Vollbild (Videos, `requestFullscreen`) nutzen ihn. **F4 und Esc bleiben bei ZehOS** (Textshell-Recovery, `docs/regeln/CODE.md`); Esc beendet das Vollbild deshalb nicht, F11 schon.
     Gegenprobe: Recovery aus dem Vollbild, zweites Fenster, Schließen.

## 5. Vorgeschlagene Reihenfolge und Rollen

| Schritt | Inhalt | Rolle | Voraussetzung |
| --- | --- | --- | --- |
| 0 | #945 abschließen | Laser | — |
| 1 | b3 Zoom, a1 Design-Schalter, a6 Mittelklick | engineer | 0 |
| 2 | b2 Gastprobe SQLite-Verlauf | senior | — (nur Probe, kann parallel zu 0) |
| 3 | b1 eigene deutsche Einstellungsseite + Menü „⋮“ | engineer | 1 |
| 4 | b2 Verlauf, dann a5 Vorschläge | engineer | 2 bestanden |
| 5 | a3 Kontextmenü, a4 Suche in der Seite | engineer | 1 |
| 6 | a2 Zwischenablage systemweit, b4.2 echtes Vollbild (F11 und Element-Vollbild) | senior (Kernel/`libzehos`) | eigener Plan |

Jedes Paket wie N7-B: eigene Patchdatei auf der vorigen (`ui-zehos-10-…`), Gasttest mit Pixelvergleich KVM smp1/smp4, TCG 1/1, F4/Esc-Recovery, zweites Fenster.

## 6. Entscheidungen Peter (6. Dezember 2026, über lead1)

| Frage | Entscheidung |
| --- | --- |
| 1. Umfang | **alles** aus (a) und (b), einschließlich Kernelarbeit (a2 Zwischenablage, b4.2 echtes Vollbild) |
| 2. Einstellungen | **eigene deutsche Seite**, nicht `about:settings` (b1) |
| 3. Vollbild | **echtes Vollbild**: F11 und Element-Vollbild; F4 und Esc bleiben bei ZehOS (b4) |
| 4. `memfd`-Doppelabbildung | **vorläufig so lassen**; A5-Bericht nachziehen (erledigt), dann schließt lead1 #830 |

Reihenfolge wie Abschnitt 5; Schritt 0 (#945, Laser) zuerst.
