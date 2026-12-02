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
- **Die Leiste zeichnet das Frontend selbst** in das Bild, bevor es an `zehos_present` geht. Dafür reicht ein einfacher Software-Zeichner: Flächen, 1-px-Linien, Ecken mit 3 px Rundung als ausgelassene Eckpixel, Symbole als 16×16-Pixelmasken und Text mit FreeType. Verläufe, Schatten, Unschärfe, Transparenz über der Seite und Animationen sind ausgeschlossen. Die einzige Bewegung ist die Ladeanzeige, ein 2 px hoher Balken mit festen Schritten. Je Zustand gibt es 1 bis 2 Farbtöne.
- **Schrift:** DejaVu Sans Mono, 14 px Pixelgröße, über FreeType, wie die Zeile in N6-E3 (`AddressBar.h`, `fonts-dejavu`). Bei fester Breite ist die Kürzung („…“) eine Zeichenzählung. Webfonts gibt es nicht. Die Gastzeichen des Desktops (16×32) gelten nur für Rahmen und Titel, die ZehOS zeichnet ([offene Frage 1](#offene-fragen)).
- **Fehler-, Start- und Downloadseiten** sind HTML aus dem Paket und werden von Ladybird gezeichnet. Ladybird bringt dafür `Base/res/ladybird/templates/error.html` und `about-pages/newtab.html` mit (englisch, im Quelltext des N6-Paketbaus gelesen). N7-B2 ersetzt sie durch deutsche Seiten im Stil des Entwurfs. Nur die Leiste ist Frontend-Code.
- **Zustand kommt aus dem Hub.** `Hub::ViewState` (`Services/Hub/HubClient.ipc:201`) liefert unter anderem `url`, `title`, `is_loading`, `can_navigate_back`, `can_navigate_forward` und `crash_overlay_active`. `Hub::DownloadState` (`:98`) liefert Downloads, `view_open_new_view` (`:321`) neue Tabs. Wie `ZehOSApplicationHost` aus N6-E1 diese Meldungen bekommt, ist nicht gelesen: [Annahme B-A1](#annahmen).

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

| Stufe | Tableiste | Werkzeugleiste | Lesezeichenleiste | Seite | Downloadhinweis |
| --- | --- | --- | --- | --- | --- |
| P1 | – | y 0–39 (40) | – | y 40–559 (520) | – |
| P2 | y 0–31 (32) | y 32–71 (40) | – | y 72–559 (488) | – |
| P3 | y 0–31 (32) | y 32–71 (40) | y 72–99 (28) | y 100–559 (460) | bei Bedarf unten, y 520–559 (40), die Seite schrumpft |

Werkzeugleiste (40 hoch, Innenabstand 6):

- Knöpfe je 28×28 bei x 6, 36 und 66 (Zurück, Vor, Neu laden/Stopp).
- Adressfeld x 102–793 (692×28) mit Symbol (Schloss, Info oder Warnung) bei x 110 und Text ab x 132. Das sind rund 75 Zeichen bei 8,4 px Zeichenbreite.
- P3: Sternknopf im Feld bei x 765.
- Ladebalken: y 38–39 über die ganze Breite.

Tableiste (32): Tabs von 96 bis 200 breit, Schließen-Knopf 16×16 im Tab, „+“-Knopf 28×28 hinter dem letzten Tab. Passen die Tabs auch bei 96 nicht mehr (n·96 + 28 > 800, also ab 9 Tabs), stehen „+“ und ein Überlauf-Knopf (32 breit, zeigt die Zahl n) fest rechts. Sichtbar bleiben 7 Tabs zu 96, darunter immer der aktive. Der Knopf öffnet die Liste aller Tabs.

Die Koordinaten sind die Klickpunkte der Gasttests (N7-B7). Ändert sich das Raster, ändert sich die Tabelle hier mit.

## Annahmen

| Nr | Annahme | Geprüft in |
| --- | --- | --- |
| B-A1 | `ZehOSApplicationHost` bekommt `Hub::ViewState` bei jeder Änderung (`view_state_changed`) und kann `load`, `reload`, `traverse_the_history_by_delta` und einen Stopp auslösen. Die ersten drei nutzt N6-E3 schon. Den Stopp hat niemand gelesen. | N7-B1, erster Schritt |
| B-A2 | Ladefehler, Zertifikatsfehler und „Server nicht erreichbar“ laufen alle über `templates/error.html` mit `%failed_url%` und `%error_message%`. Zertifikatsfehler sind nicht gelesen. | N7-B2, mit N6-F |
| B-A3 | Mehrere Views in einem Hub (Tabs) kosten je einen WebContent-Prozess. Bei rund 334 MiB PSS je `static`-Seite (L1, Linux) begrenzt der Speicher die Zahl der Tabs. | N7-B4, Messung mit N6-H |
| B-A4 | Downloads laufen über `Hub::DownloadState` ohne eigenen UI-Dialog, das Ziel bestimmt das Frontend. | N7-B6 |

## Arbeitspakete

Jedes Leistenpaket bringt eine eigene Patchdatei mit, die auf die vorige aufsetzt, wie in N6-E: `pkgs/ladybird/patches/ui-zehos-5-leiste.patch` und folgende. Gebaut wird seriell mit N6-E und N7-A3.

| ID | Prio | Inhalt | Rolle | Branch | Braucht |
| --- | --- | --- | --- | --- | --- |
| N7-B0 | – | Entwurf abnehmen (diese Datei und die HTML-Datei) | Peter | `docs/lb-n7-plan` | — |
| N7-B1 | P1 | Leiste: Werkzeugleiste, Adressfeld mit offener Zeile, Navigation, Ladeanzeige, Seitenversatz | senior | `task/lb-n7-b1-leiste` | N6-E3 gemergt, N6-E4 |
| N7-B2 | P1 | Fehler- und Startseiten: a) HTML, b) verdrahten | engineer | `task/lb-n7-b2-seiten` | a) —, b) B1, N6-F |
| N7-B3 | P1 | Suche im Adressfeld | engineer | `task/lb-n7-b3-suche` | B1, offene Frage 2 |
| N7-B4 | P2 | Tabs mit Überlauf | senior | `task/lb-n7-b4-tabs` | B1, Tor N6-Z |
| N7-B5 | P3 | Lesezeichenleiste | engineer | `task/lb-n7-b5-lesezeichen` | B4, offene Frage 3 |
| N7-B6 | P3 | Downloadhinweis | engineer | `task/lb-n7-b6-downloads` | B1, N6-F, offene Frage 3 |
| N7-B7 | je Paket | Gasttests und Referenzbilder | engineer, Läufe: Clerk | im jeweiligen Paketbranch | je Paket |

### N7-B1 Leiste (P1)

- **Dateien:** `UI/ZehOS/Chrome.h`, `Chrome.cpp`, `ChromeIcons.h` (16×16-Masken als `u16[16]`). `AddressBar.h` aus N6-E3 geht darin auf und entfällt.
- **Schnittstelle (verbindlich für B2 bis B6):**

```cpp
namespace ZehOS {
struct ChromeTheme { u32 tabs, bar, field, field_edit, field_invalid, line, text, muted, hover, press, accent, danger; };
ChromeTheme const& chrome_theme(bool dark); // Werte = Tokens in ladybird-browser-ui.html
enum class ChromeLevel : u8 { P1, P2, P3 };

class Chrome {
public:
    explicit Chrome(ChromeLevel);
    int height() const;                                  // 40, 72 oder 100 (Raster oben)
    void update(Hub::ViewState const&);                  // URL, Titel, Laden, Zurück/Vor
    bool handle_key(Hub::View&, Web::KeyEvent const&);   // true: verbraucht, nicht an die Seite
    bool handle_mouse(Hub::View&, int x, int y, u8 zehos_event_type, u8 buttons); // true: y < height()
    bool editing() const;                                // offene Zeile ⇔ Zeigerfang
    bool take_redraw();
    void paint(u32* pixels, int width, int rows, int stride) const; // nur Zeilen 0 .. height()-1
};
}
```

- **Inhalt:**
  - Knöpfe mit Zuständen normal, Hover, gedrückt, aus (`can_navigate_back/forward` falsch) und Fokus (2 px Rahmen `accent`, nur über Tastatur).
  - Neu laden wird während `is_loading` zu Stopp.
  - Adressfeld in drei Zuständen: ruhend (Host hervorgehoben, Rest `muted`), offen (`field_edit`, Cursor, Auswahl) und ungültig (`field_invalid`, wie N6-E3).
  - Ladebalken in 8 festen Stufen, höchstens alle 120 ms neu gezeichnet und nur die Leiste.
- **Abnahme:**
  - Gastskript: Klick auf Zurück, Vor und Neu laden an den Rasterpunkten wirkt wie Alt+Links, Alt+Rechts und F5 in N6-E3.
  - Strg+L, Tippen, Enter lädt; Esc schließt die Zeile; das zweite Esc erreicht die Textshell.
  - Ein Klick in die Seite bei y = 40 kommt bei Ladybird als y = 0 an (Prüfseite `pages/klick.html` zeigt die Koordinate).
  - Ein Leistenbild gegen eine Referenz-PNG (`png-compare.py`, höchstens 1 je Kanal). KVM smp1 und smp4 je 3/3, TCG 1/1.

### N7-B2 Fehler- und Startseiten (P1)

- **a) HTML (sofort, ohne Bau):**
  - `pkgs/ladybird/zehos-seiten/fehler.html` ersetzt `templates/error.html`: gleiche Platzhalter, deutsch, drei Ausprägungen über `%error_message%` (ungültige Adresse, Zertifikat, nicht erreichbar).
  - `start.html` als `about:newtab`, mit Suchfeld und den Lesezeichen aus P3, falls vorhanden.
  - Nur Schriften aus `fonts-dejavu`, kein Skript außer „Erneut versuchen“.
  - Hosttest: Die Platzhalter sind vollständig ersetzt (`scripts/tests/`).
- **b) Verdrahten:** Ein Paketpatch legt die Seiten an die Stelle der Originale. Kann `sanitize_url` eine Eingabe gar nicht aufbereiten, wird das Feld rot wie in N6-E3, und es erscheint keine Seite; ab B3 wird stattdessen gesucht. Die Seite „Adresse ungültig“ gilt für URLs, die zwar aufbereitet werden, die Ladybird aber nicht laden kann, etwa wegen eines unbekannten Schemas.
- **Abnahme:** Gastlauf mit N6-F:
  - nicht erreichbarer Port zeigt „Server nicht erreichbar“,
  - Test-CA falsch zeigt „Zertifikat nicht vertrauenswürdig“ (B-A2),
  - „Erneut versuchen“ lädt neu.
  - KVM 3/3.

### N7-B3 Suche (P1)

- **Regel:** Liefert `WebView::sanitize_url` eine URL, wird sie geladen. Enthält die Eingabe ein Leerzeichen oder keinen Punkt und kein Schema, wird gesucht. Für die Suche gilt die Vorlage aus `LibWebView/SearchEngine.cpp` (dort stehen 10 Anbieter). Welcher Anbieter gilt, entscheidet [offene Frage 2](#offene-fragen). Der Feldhinweis lautet „Suchen oder Adresse eingeben“.
- **Abnahme:** Hosttest der Einordnung mit Fällen wie `zehos`, `zehos.de`, `10.0.2.2:8000`, `file:///x` und `zwei wörter`. Gastlauf: Eine Eingabe öffnet die Such-URL am Testserver (Vorlage per Umgebungsvariable `ZEHOS_SEARCH_URL` nur im Testbau).

### N7-B4 Tabs (P2)

- **Inhalt:**
  - Ein `Hub::View` je Tab in einem Fenster.
  - Tableiste 32 px mit Titel (gekürzt) und Ladepunkt statt Favicon; Favicons kommen in P2 nicht.
  - Schließen, „+“, Strg+T, Strg+W, Strg+Bild↑/↓.
  - `view_open_new_view` (Link mit `target=_blank`) öffnet einen Tab.
  - Grenze `MaxTabs` aus der Messung (B-A3). Am Limit wird „+“ abgeschaltet, und ein Hinweis in der Leiste nennt den Grund.
  - Überlauf ab 9 Tabs: Liste als eigene Fläche unter dem Knopf, mit Tastatur bedienbar.
- **Abnahme:**
  - 3 Tabs öffnen, wechseln und schließen.
  - Absturz eines Tab-WebContent (N6-G) lässt die anderen Tabs bedienbar.
  - PSS mit 3 Tabs steht im Bericht.
  - KVM smp4 3/3.

### N7-B5 Lesezeichen (P3)

- **Inhalt:**
  - Leiste 28 px. Strg+D und der Stern im Feld setzen und entfernen ein Lesezeichen.
  - Speicher ist eine Textdatei `lesezeichen.tsv` mit `titel<TAB>url` je Zeile. Ersetzt wird über Temp-Datei und `rename`.
  - Ort nach [offener Frage 3](#offene-fragen). Ohne schreibbaren Ort ist die Leiste nur lesend aus dem Paket.
  - Überlauf: „»“ öffnet die Liste.
- **Abnahme:** Setzen, Neustart des Browsers, Lesezeichen ist da. Eine beschädigte Datei führt zu leerer Leiste und Protokollzeile, nicht zu einem Absturz. KVM 3/3.

### N7-B6 Downloadhinweis (P3)

- **Inhalt:**
  - Hinweis unten mit 40 px: Dateiname, Größe, Fortschritt in Zahlen (kein Ring) und die Knöpfe „Öffnen“ nur für bekannte Typen, „Ordner“ entfällt, „Schließen“.
  - Gespeichert wird nur am Ort aus offener Frage 3, ohne Rückfrage-Dialog in P3.
- **Abnahme:** Download einer 1-MiB-Datei vom Testserver mit stimmender SHA-256. Ein Abbruch durch einen Serverfehler zeigt den Fehlerzustand. KVM 3/3.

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

## Offene Fragen

1. **Schrift der Leiste:** DejaVu Sans Mono 14 px über FreeType (Stand N6-E3, belegt im Patch) oder die Gastzeichen 16×32 des Desktops? Bei 16×32 passen nur rund 40 Zeichen ins Feld, und die Werkzeugleiste müsste 44 px hoch sein. Der Entwurf nimmt DejaVu Sans Mono 14 px.
2. **Suchmaschine** (Übersicht, Frage 2).
3. **Schreibbarer Ort** für Lesezeichen und Downloads (Übersicht, Frage 3).
