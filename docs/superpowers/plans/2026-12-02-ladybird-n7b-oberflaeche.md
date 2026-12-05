# Ladybird N7-B: Moderne Browser-Oberfläche

Teil der [N7-Übersicht](2026-12-02-ladybird-n7-plan.md). Issue-Titel: **Ladybird N7-B: Moderne Browser-Oberfläche**. Stand 2. Dezember 2026, Basis `story/ladybird` `c3713d58` und `task/lb-n6-e3-navigation` `eef2a068`.

**Ziel:** Das Frontend `UI/ZehOS` zeichnet eine eigene, dauerhaft sichtbare Browserleiste. Sie ersetzt die einzeilige Strg+L-Zeile aus N6-E3. Die Leiste bietet Adresse und Suche in einem Feld, Zurück, Vor, Neu laden und Stopp sowie eigene Fehler- und Startseiten. Tabs, Lesezeichen und Downloads folgen gestaffelt.

**Entwurf:** [docs/design/ladybird-browser-ui.html](../../design/ladybird-browser-ui.html). Die Datei enthält alle Ansichten und Zustände, hell und dunkel, im Maßstab 1:1 zum Fensterinhalt.

## Architektur

```
ZehOS-Desktop 1024×768: Rahmen, Titel, X (ZehOS zeichnet, eigene Zeichen)
└── Fensterinhalt 800×560 = ein Bild, das ladybird-zehos per zehos_present liefert
    ├── Leiste (Frontend zeichnet selbst, Klasse ZehOS::Chrome)   Höhe H
    └── Seite (Ladybird/WebContent liefert das Bild)            560 − H
```

- **Ladybird liefert nur die Seite.** Der Seitenbereich ist ein eigener Viewport mit `set_viewport(800, 560 − H)` (N6-E4). Die Leiste überdeckt die Seite **nicht**, anders als die Zeile in N6-E3. Mausereignisse unterhalb von `H` werden um `H` nach oben verschoben weitergegeben.
- **Die Leiste zeichnet das Frontend selbst** in das Bild, bevor es an `zehos_present` geht. Dafür braucht es einen kleinen Software-Zeichner (Entwurf 2, „modern“): gefüllte Flächen mit weichen Ecken (Radius 6, 8, 12 und Pille, Rand per Deckkraftmaske geglättet), Alphamischung für Hover und den einen Schatten der schwebenden Menüs, Symbole als 1,5-px-Striche mit runden Enden (Pfade aus dem Entwurf) und Text mit FreeType. Verläufe, Unschärfe außer dem Menüschatten und Animationen sind ausgeschlossen. Die einzige Bewegung ist die Ladeanzeige. Der Zeichner ist neu gegenüber dem Stand N6-E3, der nur Rechtecke kennt, und wird in B1 zuerst gebaut und mit Hosttests (Pixelvergleich einzelner Formen) abgesichert. Ob er unter TCG schnell genug bleibt, ist nicht gemessen: [Annahme B-A5](#annahmen).
- **Schrift:** DejaVu Sans proportional, 13 px, Titel und Schaltflächen fett, über FreeType (`fonts-dejavu`, dieselbe Anbindung wie die Zeile in N6-E3, `AddressBar.h`). Gekürzt wird mit „…“ nach gemessener Breite (`FT_Load_Glyph` Vorschub), nicht nach Zeichenzahl. Webfonts gibt es nicht. Die Gastzeichen des Desktops (16×32) gelten nur für Rahmen und Titel, die ZehOS zeichnet.
- **Fehler-, Start- und Downloadseiten** sind HTML aus dem Paket und werden von Ladybird gezeichnet. Ladybird bringt dafür `Base/res/ladybird/templates/error.html` und `about-pages/newtab.html` mit (englisch, im Quelltext des N6-Paketbaus gelesen). N7-B2 ersetzt sie durch deutsche Seiten im Stil des Entwurfs. Nur die Leiste ist Frontend-Code.
- **Zustand kommt aus dem Hub.** `Hub::ViewState` (`Services/Hub/HubClient.ipc:201`) liefert unter anderem `url`, `title`, `is_loading`, `can_navigate_back`, `can_navigate_forward` und `crash_overlay_active`. `Hub::DownloadState` (`:98`) liefert Downloads, `view_open_new_view` (`:321`) neue Tabs. `ZehOSApplicationHost` bekommt kein `view_state_changed`; die Leiste hängt an den View-Rückrufen (`on_url_change`, `on_title_change`, `on_loading_state_change`, `on_load_*`, Traversal) und liest `view.current_state()`: [Annahme B-A1](#annahmen).

### Tasten- und Zeigerregeln

Die Regeln aus N6-E3 (`pkgs/ladybird/README.md` auf `task/lb-n6-e3-navigation`) bleiben in Kraft:

| Taste | Wirkung | Herkunft |
| --- | --- | --- |
| Strg+L, Klick ins Feld | Feld wird bearbeitbar, die Adresse ist ausgewählt („offene Zeile“) | N6-E3 |
| Enter | Adresse laden oder suchen, Zeile schließen | N6-E3, Suche neu |
| Esc in offener Zeile | Eingabe verwerfen, Zeile schließen | N6-E3 |
| Esc ohne offene Zeile, F4 | gehen an ZehOS (Textshell-Recovery), nie an die Leiste | AGENTS.md |
| Alt+Links/Rechts | Zurück/Vor; der Desktop leitet sie an native Fenster weiter (`WindowManager.HandleNativeAlt`) | N6-E3 |
| F5 | neu laden; während des Ladens hat das Symbol die Form Stopp, Esc stoppt aber nicht | N6-E3 |
| Strg+T, Strg+W, Strg+Bild↑/↓ | neuer Tab, Tab schließen, Tab wechseln (P2) | neu |
| Strg+D | Lesezeichen setzen oder entfernen (P3) | neu |

**Zeigerfang nur bei offener Zeile.** `zehos_pointer_capture(fd, true)` gilt genau so lange, wie die Zeile offen ist. Enter, Esc, Fokusverlust und das Schließen des Fensters geben den Zeiger frei, wie in N6-E3. Hover über der Leiste braucht keinen Fang, weil Mausbewegungen ohnehin ans Fenster gehen.

### Fensterraster (Fensterinhalt 800 × 560)

| Stufe | Tableiste | Werkzeugleiste | Lesezeichenleiste | Seite | Download-Panel |
| --- | --- | --- | --- | --- | --- |
| P1 | – | y 0–43 (44) | – | y 44–559 (516) | – |
| P2 | y 0–39 (40) | y 40–83 (44) | – | y 84–559 (476) | – |
| P3 | y 0–39 (40) | y 40–83 (44) | y 84–115 (32) | y 116–559 (444) | bei Bedarf schwebend über der Seite ab y 88, die Seite wird nicht kürzer |

Werkzeugleiste (44 hoch, Innenabstand 8, Abstand der Knöpfe 4):

- Knöpfe je 32×32 bei x 8, 44 und 80 (Zurück, Vor, Neu laden/Stopp), Radius 6.
- Adressfeld als Pille, 32 hoch, ab x 124. Ohne Download-Knopf endet es bei x 791, mit Download-Knopf bei x 751 (Knopf x 760–791). Symbol (Schloss, Datei oder Warnung) bei x 136, Text ab x 160, Sternknopf (P3) 16 breit am rechten Rand.
- Der Download-Knopf erscheint erst, wenn es Downloads gibt; läuft einer, zeigt er einen 2-px-Fortschrittsstrich.
- Ladebalken: y 42–43 über die ganze Breite.

Tableiste (40): Tabs 32 hoch, Radius 8, 96 bis 180 breit, mit Symbolkachel (Anfangsbuchstabe, siehe B4), Titel und Schließen-Knopf 20×20. „+“-Knopf 32×32 hinter dem letzten Tab. Passen die Tabs auch bei 96 nicht mehr (n·96 + 76 > 800, also ab 8 Tabs), stehen „+“ und ein Pfeilknopf (32 breit) fest rechts. Sichtbar bleiben 7 Tabs zu 96, darunter immer der aktive. Der Pfeilknopf öffnet die Liste aller Tabs als schwebendes Menü (12 px Radius, ein Schatten).

Die Koordinaten sind die Klickpunkte der Gasttests (N7-B7). Ändert sich das Raster, ändert sich die Tabelle hier mit.

## Annahmen

| Nr | Annahme | Geprüft in |
| --- | --- | --- |
| B-A1 | **Korrigiert (senior, `Services/Hub/View.cpp:683-687`):** `ZehOSApplicationHost` bekommt kein `view_state_changed`. Die Leiste hängt an den Rückrufen `on_url_change`, `on_title_change`, `on_loading_state_change`, `on_load_*` und am Traversal und liest bei Bedarf `view.current_state()`. Neu laden und Zurück/Vor wie in N6-E3 (`load`, `reload`, `traverse_the_history_by_delta`); Stopp ist `view.stop_loading()`. Gastprobe der Rückrufe bleibt in N7-B1. | N7-B1, erster Schritt |
| B-A2 | Ladefehler, Zertifikatsfehler und „Server nicht erreichbar“ laufen alle über `templates/error.html` mit `%failed_url%` und `%error_message%`. Zertifikatsfehler sind nicht gelesen. | N7-B2, mit N6-F |
| B-A3 | Mehrere Views in einem Hub (Tabs) kosten je einen WebContent-Prozess. Bei rund 334 MiB PSS je `static`-Seite (L1, Linux) begrenzt der Speicher die Zahl der Tabs. | N7-B4, Messung mit N6-H |
| B-A4 | Downloads laufen über `Hub::DownloadState` ohne eigenen UI-Dialog, das Ziel bestimmt das Frontend. | N7-B6 |
| B-A5 | Der neue Zeichner (Rundungen, Alpha, Schatten, Text mit Vorschubmessung) bleibt unter TCG schnell genug: Ein Neuzeichnen der Leiste (800×116) und eines Menüs soll im Gast unter 20 ms liegen. Nicht gemessen. | N7-B1, erste Messung vor dem Rest |
| B-A6 | Menüs und das Download-Panel liegen über der Seite. Beim Schließen genügt es, den Bereich aus dem letzten Seitenbild neu zu kopieren (das Frontend hält das letzte Seitenbild ohnehin). Nicht gelesen. | N7-B4 |

## Arbeitspakete

Jedes Leistenpaket bringt eine eigene Patchdatei mit, die auf die vorige aufsetzt, wie in N6-E: `pkgs/ladybird/patches/ui-zehos-5-leiste.patch` und folgende. Gebaut wird seriell mit N6-E und N7-A3.

| ID | Prio | Inhalt | Rolle | Branch | Braucht |
| --- | --- | --- | --- | --- | --- |
| N7-B0 | – | Entwurf abnehmen (diese Datei und die HTML-Datei) | Peter | `docs/lb-n7-plan` | — |
| N7-B1 | P1 | Leiste: Werkzeugleiste, Adressfeld mit offener Zeile, Navigation, Ladeanzeige, Seitenversatz | senior | `task/lb-n7-b1-leiste` | N6-E3 gemergt, N6-E4 |
| N7-B2 | P1 | Fehler- und Startseiten: a) HTML, b) verdrahten | engineer | `task/lb-n7-b2-seiten` | a) —, b) B1, N6-F |
| N7-B3 | P1 | Suche im Adressfeld | engineer | `task/lb-n7-b3-suche` | B1 |
| N7-B4 | P2 | Tabs mit Überlauf | senior | `task/lb-n7-b4-tabs` | B1, Tor N6-Z |
| N7-B5 | P3 | Lesezeichenleiste | engineer | `task/lb-n7-b5-lesezeichen` | B4 |
| N7-B6 | P3 | Download-Panel | engineer | `task/lb-n7-b6-downloads` | B1, N6-F |
| N7-B7 | je Paket | Gasttests und Referenzbilder | engineer, Läufe: Clerk | im jeweiligen Paketbranch | je Paket |

### N7-B1 Leiste (P1)

- **Dateien:** `UI/ZehOS/Chrome.h`, `Chrome.cpp`, `ChromeDraw.h` (Zeichner: Rundrechteck, Pille, Strich mit runden Enden, Schatten, Textmessung), `ChromeIcons.h` (Strichpfade der 15 Symbole aus dem Entwurf). `AddressBar.h` aus N6-E3 geht darin auf und entfällt.
- **Reihenfolge:** Zuerst `ChromeDraw.h` mit Hosttests und der Messung B-A5, dann die Leiste darauf. Ist die Messung zu langsam, vereinfacht der Zeichner (kein Schatten, Eckmasken vorberechnet) und der Entwurf bleibt.
- **Schnittstelle (verbindlich für B2 bis B6):**

```cpp
namespace ZehOS {
struct ChromeTheme { u32 frame, tab_hover, bar, field, field_edit, field_invalid, line, text, muted, hover, press, accent, on_accent, danger, shadow; };
ChromeTheme const& chrome_theme(bool dark); // Werte = Tokens in ladybird-browser-ui.html
enum class ChromeLevel : u8 { P1, P2, P3 };

class Chrome {
public:
    explicit Chrome(ChromeLevel);
    int height() const;                                  // 44, 84 oder 116 (Raster oben)
    void update(Hub::ViewState const&);                  // aus view.current_state(), aufgerufen aus den View-Rückrufen
    bool handle_key(Hub::View&, Web::KeyEvent const&);   // true: verbraucht, nicht an die Seite
    bool handle_mouse(Hub::View&, int x, int y, u8 zehos_event_type, u8 buttons); // true: y < height()
    bool editing() const;                                // offene Zeile ⇔ Zeigerfang
    bool take_redraw();
    void paint(u32* pixels, int width, int rows, int stride) const; // Zeilen 0 .. height()-1, schwebende Menüs darüber hinaus
};
}
```

- **Inhalt:**
  - Knöpfe mit Zuständen normal, Hover, gedrückt, aus (`can_navigate_back/forward` falsch) und Fokus (2 px Rahmen `accent`, nur über Tastatur).
  - Neu laden wird während `is_loading` zu Stopp (`view.stop_loading()`).
  - Adressfeld in drei Zuständen: ruhend (Host hervorgehoben, Rest `muted`), offen (`field_edit`, 2-px-Ring `accent`, Cursor, Auswahl) und ungültig (`field_invalid`, Ring `danger`, wie N6-E3, dazu eine Sprechblase mit dem Grund).
  - Ladebalken in 8 festen Stufen, höchstens alle 120 ms neu gezeichnet und nur die Leiste.
- **Abnahme:**
  - Gastskript: Klick auf Zurück, Vor und Neu laden an den Rasterpunkten wirkt wie Alt+Links, Alt+Rechts und F5 in N6-E3.
  - Strg+L, Tippen, Enter lädt; Esc schließt die Zeile; das zweite Esc erreicht die Textshell.
  - Ein Klick in die Seite bei y = 44 kommt bei Ladybird als y = 0 an (Prüfseite `pages/klick.html` zeigt die Koordinate).
  - Ein Leistenbild gegen eine Referenz-PNG (`png-compare.py`, höchstens 1 je Kanal). KVM smp1 und smp4 je 3/3, TCG 1/1.

### N7-B2 Fehler- und Startseiten (P1)

- **a) HTML (sofort, ohne Bau):**
  - drei Dateien `fehler-ungueltig.html`, `fehler-zertifikat.html`, `fehler-nicht-erreichbar.html` ersetzen `templates/error.html`: gleiche Platzhalter (`%failed_url%`, `%error_message%`), deutsch, wie im Entwurf; B2b wählt die Datei per Patch nach Fehlerart. `start.html` trägt den Footer `Ladybird @LADYBIRD_COMMIT@`, den der Paketbau einsetzt.
  - `start.html` als `about:newtab`, mit Suchfeld und den Lesezeichen aus P3, falls vorhanden.
  - Nur Schriften aus `fonts-dejavu`, kein Skript außer „Erneut versuchen“.
  - Hosttest: Die Platzhalter sind vollständig ersetzt (`scripts/tests/`).
- **b) Verdrahten:** Ein Paketpatch wählt je Fehlerart die passende Datei und legt die Seiten an die Stelle der Originale. Kann `sanitize_url` eine Eingabe gar nicht aufbereiten, wird das Feld rot wie in N6-E3, und es erscheint keine Seite; ab B3 wird stattdessen gesucht. Die Seite „Adresse ungültig“ gilt für URLs, die zwar aufbereitet werden, die Ladybird aber nicht laden kann, etwa wegen eines unbekannten Schemas.
- **Abnahme:** Gastlauf mit N6-F:
  - nicht erreichbarer Port zeigt „Server nicht erreichbar“,
  - Test-CA falsch zeigt „Zertifikat nicht vertrauenswürdig“ (B-A2),
  - „Erneut versuchen“ lädt neu.
  - KVM 3/3.

### N7-B3 Suche (P1)

- **Regel:** Liefert `WebView::sanitize_url` eine URL, wird sie geladen. Enthält die Eingabe ein Leerzeichen oder keinen Punkt und kein Schema, wird gesucht. Für die Suche gilt die Vorlage aus `LibWebView/SearchEngine.cpp` (dort stehen 10 Anbieter). Es gilt Google (Entscheidung Peter, Frage 2). Der Feldhinweis lautet „Suchen oder Adresse eingeben“.
- **Abnahme:** Hosttest der Einordnung mit Fällen wie `zehos`, `zehos.de`, `10.0.2.2:8000`, `file:///x` und `zwei wörter`. Gastlauf: Eine Eingabe öffnet die Such-URL am Testserver (Vorlage per Umgebungsvariable `ZEHOS_SEARCH_URL` nur im Testbau).

### N7-B4 Tabs (P2)

- **Inhalt:**
  - Ein `Hub::View` je Tab in einem Fenster.
  - Tableiste 40 px mit Symbolkachel (Anfangsbuchstabe des Hosts auf einer festen Farbe aus fünf Tönen; Favicons werden nicht geladen), Titel (nach Breite gekürzt) und Ladekreis statt Kachel beim Laden.
  - Schließen, „+“, Strg+T, Strg+W, Strg+Bild↑/↓.
  - `view_open_new_view` (Link mit `target=_blank`) öffnet einen Tab.
  - Grenze `MaxTabs` aus der Messung (B-A3). Am Limit wird „+“ abgeschaltet, und ein Hinweis in der Leiste nennt den Grund.
  - Überlauf ab 8 Tabs bei 800 px, in schmaleren Fenstern entsprechend früher. Der Pfeilknopf öffnet die Liste aller Tabs als schwebendes Menü. Pfeiltasten wählen, Enter wechselt. Ein Klick neben die Liste oder erneut auf den Pfeil schließt sie. Esc bleibt für die ZehOS-Recovery reserviert. Eine gesonderte Escape-Weitergabe für native Menüs ist eine mögliche spätere Desktop-Aufgabe.
- **Abnahme:**
  - 3 Tabs öffnen, wechseln und schließen.
  - Absturz eines Tab-WebContent (N6-G) lässt Tabs in anderen WebContent-Prozessen bedienbar. Für `target=_blank` zusätzlich die Prozesszuordnung und das Verhalten bei einem geteilten Prozess prüfen und berichten.
  - PSS mit 3 Tabs steht im Bericht. Die vorläufige Grenze von acht Tabs anhand der Messung bewerten. Der gepinnte Hub behandelt einen Fehler beim Start eines neuen WebContent als fatal. Die Tab-Grenze ersetzt keine Behandlung dieses Fehlers.
  - KVM smp4 3/3.

### N7-B5 Lesezeichen (P3)

- **Inhalt:**
  - Leiste 32 px mit Symbolkachel und Titel je Eintrag. Strg+D und der Stern im Feld setzen und entfernen ein Lesezeichen.
  - Speicher ist eine Textdatei `lesezeichen.tsv` mit `titel<TAB>url` je Zeile. Ersetzt wird über Temp-Datei und `rename`.
  - Ort: Profilordner `/home/<benutzer>/.ladybird/` (Entscheidung Peter, Frage 3, „wie Firefox“). Ohne schreibbaren Ort ist die Leiste nur lesend aus dem Paket.
  - Überlauf: „»“ öffnet die Liste.
- **Abnahme:** Setzen, Neustart des Browsers, Lesezeichen ist da. Eine beschädigte Datei führt zu leerer Leiste und Protokollzeile, nicht zu einem Absturz. KVM 3/3.

### N7-B6 Download-Panel (P3)

- **Inhalt:**
  - Download-Knopf in der Werkzeugleiste (erscheint ab dem ersten Download) öffnet ein schwebendes Panel (340 px breit, Radius 12): je Eintrag Dateiname, Größe, Fortschritt in Zahlen und als Balken, „Abbrechen“ als Kreuz, nach dem Ende „Entfernen“, bei Fehler „Erneut“ und der Grund. Die Seite wird nicht kürzer.
  - Gespeichert wird in `/home/<benutzer>/Downloads/` (Entscheidung Peter, Frage 3), ohne Rückfrage-Dialog in P3. Der Ordner wird bei Bedarf angelegt.
- **Abnahme:** Download einer 1-MiB-Datei vom Testserver mit stimmender SHA-256. Ein Abbruch durch einen Serverfehler zeigt den Fehlerzustand. KVM 3/3.

Der B6-Bau `8a3c4744` verwendet den B5-Profilstand aus Story `d938ef0b`, das Diagnose-ISO SHA-256 `6dab072bec9e023bf6d80ac8f14f9d18d36c53280badd68fcd643127fbdcbf2c` und das lokal signierte Testrepo mit Katalog SHA-256 `9d2b073e3a387d4d78e56a02d6b96a6577e0465b5bb59abf043dfc2f5a960c26`. Nativbau ohne JIT, C++-Hostsuite und unabhängiger Nachreview bestanden.

Die Gastprobe lädt synthetische Testdaten über den lokalen HTTP-Testserver. Nach Namenskollision müssen zwei unterschiedliche Dateien mit je 1 MiB erhalten bleiben. Ein Doppelklick auf „Entfernen“ der ersten Zeile lässt den zweiten Download zu Ende laufen. Ein absichtlich unterbrochener GET zeigt „Erneut“ und liefert beim zweiten Abruf eine vollständige Datei. Ein fehlerhafter POST wird nicht als GET wiederholt. Ein aktiver Download lässt sich abbrechen. Beim geordneten Fensterschließen werden aktive Downloads beendet. Nach regulärem Ausschalten prüft `mtype` auf der FAT32-Rohkopie die drei Dateien unter `::/home/tester/Downloads/`. Für `probe.bin` und `retry.bin` muss SHA-256 `0f238055e2bddf52de2159e96b6b757c87428418e609a3dd9691495fc65b5b37` gelten, für `probe (1).bin` `d7c25356a79aeb4b457dba38bb7f9ce7f828eeaf454d7ac82ceb758ed2f471e0`.

Mit dem finalen Testkatalog bestanden drei von drei KVM-Läufen (vCPUs in Reihenfolge 4, 1, 4), jeweils mit den drei erwarteten Dateien und ohne Schreibreste auf der FAT32-Kopie. Nach dem Schließen des Browsers ließ sich die Shell für das geordnete Ausschalten benutzen. TCG, VMware, F4/Esc-Recovery und der Bedienablauf mit einem zweiten Fenster waren in dieser Serie nicht enthalten.

Dateien werden mit `O_CREAT|O_EXCL` gegen Namenskollisionen reserviert. Während des Kopierens kann eine teilweise geschriebene Zieldatei sichtbar sein. Da Teil- und Zieldatei gleichzeitig unter demselben 64-MiB-Kontingent liegen, sind bei leerem Download-Ordner praktisch ungefähr 32 MiB pro Download möglich. Eine spätere Kernel-Unterstützung für `RENAME_NOREPLACE` könnte die doppelte Belegung vermeiden.

### N7-B7 Gasttests

- `scripts/test-ladybird-window-guest.py` bekommt `--chrome P1|P2|P3` und klickt an den Rasterpunkten.
- Referenzbilder der Leiste entstehen aus dem Gast selbst (erste abgenommene Fassung) und liegen wie in N6-D außerhalb des Repos. Im Repo stehen nur ihre SHA-256.
- Jede Abnahme prüft zusätzlich: Shell, F4/Esc-Recovery und ein zweites Fenster bleiben bedienbar.

## Nebeneinander

| Gleichzeitig | Warum es geht |
| --- | --- |
| B2a neben allem | nur HTML und Hosttest |
| B1 neben N7-A0, A1 und A2 | Kernel gegen Patchdatei; nur A3 konkurriert um den Bau |
| B3 und B2b nach B1 | getrennte Dateien (`Chrome.cpp`-Einordnung gegen Seitenpatch), aber serieller Bau |
| B5 und B6 | getrennte Leisten; Bau seriell |

## Entschieden und offen

1. **Schrift:** DejaVu Sans proportional 13 px (Entwurf 2, von Peter abgenommen).
2. **Suchmaschine:** Google.
3. **Schreibbarer Ort:** Profilordner `/home/<benutzer>/.ladybird/`, Downloads in `/home/<benutzer>/Downloads/`. Der normale Menüstart mit `capability=files` wurde für Lesezeichen in der [B5-Gastprobe](2026-12-04-ladybird-n7b5-persistenz.md) und für Downloads in B6 geprüft.
