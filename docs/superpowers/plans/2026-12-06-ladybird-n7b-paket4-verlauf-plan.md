# #831 Paket 4: Verlauf im ZehOS-Frontend (Kurzplan)

Stand 6. Dezember 2026, `master` @`b0ae4717e`, Ladybird-Pin `6fba5b78`. Grundlage: [Bestand und Entwurf](2026-12-06-ladybird-n7-bestand-entwurf.md),
Abschnitt 4 (b2, mit Gastprobe #951/#952) und 5 (Schritt 4). Entwurf von agent-peter-senior an lead1; nichts gebaut oder im Gast geprüft.
Umsetzung durch einen Engineer **nach Paket 3** (Einstellungsseite, `ui-zehos-12`), weil beide dieselben Dateien der Patchkette ändern.

## Ziel

1. Besuchte Seiten werden dauerhaft in `~/.ladybird/History.db` gespeichert (SQLite, Ladybirds `HistoryStore`), auch über einen mit F4 beendeten Browser hinweg.
2. **Strg+H** öffnet `about:history`: eine deutsche Seite im Stil der B2-Seiten mit Suche, Gruppen nach Tag, „Eintrag entfernen“ und „Website vergessen“.
3. **„Verlauf löschen“** in der Einstellungsseite aus Paket 3 löscht den ganzen Verlauf.
4. **Rückfall:** Kann der Verlauf nicht dauerhaft gespeichert werden, gilt er nur für die Sitzung (im Speicher); die Seite sagt das.

Nicht im Umfang: Vorschläge im Adressfeld (a5, eigenes Paket danach), Favicons (bewusst ausgelassen, Plan B4), private Fenster (ZehOS hat keine),
Verlauf löschen „seit Zeitpunkt“ (nur alles).

## Befund im Code (Pin `6fba5b78`, Patchkette auf `master`)

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Hub und Frontend | ein Prozess: das ZehOS-Frontend startet den Hub mit eigenem `Hub::ApplicationHost`, ohne `ConnectionFromUI` | `ui-zehos-1-host.patch:258,307-308` |
| Verlauf im Qt-Frontend | `create_history_store`: `Database::create(dir, "History")`, Schema von `FaviconStore` und `HistoryStore` erst prüfen, dann anwenden; Fehler → `HistoryStore::create(*favicon_store)` im Speicher | `UI/Qt/Application.cpp:1489-1531` |
| Besuche melden | `Hub::View::did_visit_page` und `did_change_visited_page_title` schicken nur an `ConnectionFromUI::the()`; in ZehOS ist das `nullptr`, Besuche gehen heute verloren | `Services/Hub/View.cpp:782-792` |
| Qt schreibt | `record_visit`, `update_title` im `RemoteView` | `UI/Qt/RemoteView.cpp:482-493` |
| `about:history` | Seite `Base/res/ladybird/about-pages/history.html` (594 Zeilen, Nachrichten `loadHistoryEntries`, `removeHistoryEntry`, `forgetHistorySite`); die Gegenseite ist `UI/Qt/HistoryPage.cpp` (145 Zeilen, ohne Qt-Typen außer `Application::history_store()`) | `history.html:345,354,539`, `HistoryPage.cpp:61-145` |
| eigene WebUI-Seiten | `WebUI::add_application_page(host, title)` meldet die Seite an, `ApplicationWebUI::set_callbacks({on_open, on_message, on_close})` und `send_to_page` verbinden sie mit dem Programm; Qt und `ConnectionFromUI` nutzen genau das | `LibWebView/WebUI.cpp:64`, `WebUI/ApplicationWebUI.h:22-35`, `ConnectionFromUI.cpp:42-46` |
| Löschen | `WebView::Application::clear_browsing_data` ruft `did_clear_history_since`; der Hub reicht es nur an `ConnectionFromUI` weiter, Qt löscht mit `remove_entries_accessed_since` | `LibWebView/Application.cpp:2866`, `Services/Hub/Application.cpp:317-321`, `UI/Qt/Application.cpp:1583-1587` |
| Profilordner | `bookmark_home()` prüft `HOME` (`/home/…`, kein `..`) und lehnt temporäre oder fremde Profile ab; Lesezeichen liegen in `$HOME/.ladybird` | `ui-zehos-8-lesezeichen.patch:21-31,421` |
| Ablage | `XDG_DATA_HOME` liegt im Arbeitsspeicher; `~/.ladybird` ist Plattenwurzel mit Kontingent 64 MiB netto Wachstum je Start | `LinuxHome.cs:35,94`, `DirectoryFileStore.cs:119` |
| SQL-Fehler | jeder Fehler außer `SQLITE_INTERRUPT` beim Ausführen endet in `VERIFY_NOT_REACHED`: `SQLITE_FULL` am Kontingent beendet den Browser | `LibDatabase/Database.cpp:34-40,163-166` |
| SQLite im Gast | WAL, `synchronous=NORMAL`, Ende ohne `close`, zweiter Prozess: KVM smp1+smp4 je 5/5 | #951, #952, Entwurf b2 |

## Umsetzung (`ui-zehos-13-verlauf.patch`, Branch `task/lb-n7b-paket4`)

1. **Speicher (`UI/ZehOS/ChromeHistory.h`, neu).** Klasse `ZehOS::History` hält `Database`, `FaviconStore` und `HistoryStore`, angelegt in `main.cpp` nach dem Hub
   und vor dem ersten Tab. Ablauf wie Qt (`Application.cpp:1489-1531`), aber Ordner = `bookmark_home() + "/.ladybird"` (die Funktion als gemeinsames `profile_home()` aus
   `ChromeBookmarks.h` herausziehen, nicht kopieren). Speicher im Speicher (`HistoryStore::create(*favicon_store)`) bei: leerem `profile_home()`,
   `--disable-sql-database`, Fehler beim Öffnen oder Migrieren, neuerem Schema, Größengrenze (Punkt 5). `History::is_persistent()` merkt sich das Ergebnis.
   Der `FaviconStore` wird nur für Schema und Joins gebraucht; Favicons schreibt Paket 4 nicht.
2. **Besuche (Hub).** `Hub::ApplicationHost` bekommt `did_visit_page(URL const&, Optional<String> const& title, HistoryVisitTransition)` und
   `did_change_visited_page_title(URL const&, String const&)` mit leerer Standardumsetzung (andere Hosts bleiben unverändert). `Hub::View` ruft sie, wenn
   `ConnectionFromUI::the()` leer ist; derselbe Weg wie der Haken aus Paket 1. Das Frontend schreibt in `HistoryStore`. Nicht aufgezeichnet werden
   `about:`, `resource:`, `data:` und `file:` (eigene ZehOS-Regel, im Haken; vorher prüfen, ob `HistoryStore` schon filtert, und dann nur das Fehlende ergänzen).
3. **Seite `about:history`.** Beim Start `WebUI::add_application_page("history", "Verlauf")`. `ApplicationWebUI::set_callbacks` bekommt **einen** Verteiler nach `host`;
   baut Paket 3 die Einstellungsseite ebenfalls über `ApplicationWebUI`, erweitert Paket 4 dessen Verteiler statt einen zweiten zu setzen (`set_callbacks` ersetzt).
   Die Gegenseite `UI/ZehOS/ChromeHistoryPage.h` ist die Portierung von `UI/Qt/HistoryPage.cpp` (gleiche Nachrichtennamen und JSON-Felder, Grenzen 50/100 je Abruf),
   ergänzt um das Feld `persistent` in der Antwort auf `loadHistoryEntries`.
   Die Seite selbst: `pkgs/ladybird/zehos-seiten/verlauf.html`, deutsch, B2-Stil, ohne Favicons, aus `history.html` abgeleitet (Suche, Tagesgruppen, Entfernen, Website vergessen);
   bei `persistent: false` ein Hinweis „Der Verlauf wird in dieser Sitzung nicht gespeichert.“ `scripts/build-ladybird-test-repo.py` legt sie wie `start.html`
   als `about-pages/history.html` ins Paket `ladybird-libs`. Vor dem Bau prüfen, dass WebContent `about:history` aus `about-pages/` lädt (wie `about:newtab`).
4. **Strg+H** im Tastenweg des Frontends (`Chrome.cpp`, neben Strg+T/Strg+L): `activate_or_open_tab_with_url(about:history)`; sind 8 Tabs offen, im aktiven Tab öffnen.
5. **Größengrenze.** Weil `SQLITE_FULL` den Browser beendet (Befund), räumt `ZehOS::History` beim Start auf, bevor `HistoryStore` schreibt: Einträge älter als 90 Tage
   und alles über die neuesten 10 000 hinaus löschen, mit denselben Folgetabellen wie `remove_entry_for_url` (`OmniboxEngagements`), danach
   `PRAGMA wal_checkpoint(TRUNCATE)`. Sind `History.db` und `History.db-wal` danach zusammen größer als 16 MiB, Rückfall auf den Speicher je Sitzung und eine Zeile im Protokoll.
   Zahlen als Konstanten in `ChromeHistory.h`, der Engineer darf sie mit Begründung im PR ändern.
6. **Verlauf löschen.** Knopf in der Einstellungsseite (Paket 3, Abschnitt „Datenschutz“), zweistufig („Verlauf löschen“ → „Wirklich löschen?“), Nachricht `clearHistory`
   → `history.store().remove_entries_accessed_since(UnixDateTime::epoch())`, danach `wal_checkpoint(TRUNCATE)`. Zusätzlich bekommt `Hub::ApplicationHost`
   `did_clear_history_since(UnixDateTime)` (leer als Standard), damit auch `clear_browsing_data` den ZehOS-Verlauf löscht. Offene `about:history`-Tabs laden neu.
7. **Rückfall dauerhaft schalten.** Scheitert der Gastlauf mit `~/.ladybird/History.db` (Punkt Prüfung), wird nur Punkt 1 geändert: immer Speicher je Sitzung.
   Seite, Strg+H und Löschen bleiben gleich.

Dateien: `Services/Hub/Application.h`, `Services/Hub/View.cpp`, `UI/ZehOS/{main.cpp,Chrome.cpp,Chrome.h,ChromeBookmarks.h,ChromeHistory.h,ChromeHistoryPage.h,CMakeLists.txt}`
(im Patch), `pkgs/ladybird/zehos-seiten/verlauf.html`, `scripts/build-ladybird-test-repo.py`, `pkgs/ladybird/README.md`, `docs/handbuch/` (Bedienung Strg+H, Löschen).
Vor dem Bau prüfen, dass `libsqlite3` im Paket `ladybird-libs` liegt oder statisch gelinkt ist (der Hub-Bau ohne Qt hat `LibDatabase` bisher womöglich nicht gebraucht).

## Prüfung

- **Host:** `pkgs/ladybird/tests/chrome-draw/run-host.sh` mit neuem `test-history.cpp`: Verteiler und `ChromeHistoryPage` gegen einen Speicher-`HistoryStore`
  (laden mit Grenzen, entfernen, Website vergessen, `clearHistory`, `persistent`), `profile_home()`-Fälle, Aufräumen nach Punkt 5 auf einer Datei in `/tmp`
  (11 000 Einträge, davon 500 älter als 90 Tage → 10 000 bleiben, keine älter als 90 Tage).
- **Gast** (neues `scripts/test-ladybird-verlauf-guest.py`, isolierte Kopie des Datenimages, frisches `~/.ladybird`), KVM smp1 und smp4:
  1. drei lokale Seiten besuchen, Browser mit F4 beenden; Host-Kopie: `History.db` mit Python-`sqlite3`, `integrity_check` ok, genau drei Einträge mit Titel;
  2. neu starten, Strg+H: `about:history` zeigt die drei Titel (Bildschirmfoto), „Eintrag entfernen“ → zwei;
  3. Einstellungen → Verlauf löschen, neu starten: null Einträge.
- **Gegenproben:** temporäres Profil → keine `History.db`, Seite zeigt den Hinweis; vorbereitete `History.db` über 16 MiB → kein Absturz, Hinweis, Datei unverändert;
  `about:`-Seiten erscheinen nicht im Verlauf; Lesezeichen und Einstellungen aus Paket 3 unverändert.
- TCG über `agent-peter-clerk`; VMware offen.

## Offene Punkte für lead1

- Grenzen 90 Tage, 10 000 Einträge, 16 MiB: Vorschlag, keine Entscheidung Peters nötig, solange sie im Handbuch stehen.
- Reihenfolge: Paket 4 setzt auf den gemergten Stand von Paket 3 auf (Patchnummer 13, Verteiler und Einstellungsseite von dort). Liegt Paket 3 noch nicht auf `master`,
  wartet Paket 4; nur Punkt 1, 2 und 5 (ohne Seite) könnten vorher entstehen.
