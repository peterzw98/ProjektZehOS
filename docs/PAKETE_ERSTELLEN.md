# Apps für ZehOS bauen und als Paket veröffentlichen

Stand: 15. November 2026. Diese Anleitung beschreibt, was eine App für den ZehOS-Wasm-Loader können darf und wie sie zum signierten Paket wird. Formatdetails stehen in [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md), Messwerte und Hintergründe in [WASM_FEASIBILITY.md](WASM_FEASIBILITY.md). Unter QEMU geprüft sind Doom (C, doomgeneric) und NetSurf 3.11 als Offlinebrowser (siehe [NETSURF.md](NETSURF.md)); die C#-Probe lief nur als Konsolenprogramm in der Gastprobe, nicht als Paket.

## Was eine App ist

- Ein **WebAssembly-Modul (wasm32, WASI Preview 1)** mit Einstiegspunkt `_start`. Kein natives ELF und keine .NET-DLL.
- Seit N5-K Stufe 1 (wasm3 entfernt) startet der Kernel nur noch das vom Herausgeber mit `wamrc` übersetzte `.aot` (siehe AOT unten); ein Paket ohne passendes `.aot` startet nicht. Neue Apps sollten als native Pakete (v2, `pkgs/`) entstehen.
- Erprobte Toolchains:
  - **C/C++:** wasi-sdk 25 mit `--target=wasm32-wasip1`. Beispiel: `experiments/Wasm.DoomProbe/build.py`.
  - **C#:** .NET 10 `wasi-experimental` mit dem WASIp1-Umbau aus `experiments/Wasm.CSharpProbe/`. Das ist experimentell und hängt an internen SDK-Targets. Die App wird doppelt interpretiert (Mono in wasm3), und der Start dauert Sekunden.

## Was eine App vom Kernel bekommt

**Grafik, Zeit und Eingabe** (Importmodul `zehos_v1`, Deklarationen siehe `experiments/Wasm.DoomProbe/platform/doomgeneric_zehos.c`):

| Import | Zweck |
| --- | --- |
| `present(pixels, w, h, tic, test)` | 32-Bit-Bild 0x00RRGGBB, höchstens 1920×1200 |
| `present_indexed(indices, palette, w, h, tic)` | 8-Bit-Bild mit 256-Farben-Palette; die Umrechnung macht der Kernel nativ (schneller) |
| `ticks_ms()` | App-Uhr in ms; sie steht still, solange die App pausiert |
| `sleep_ms(ms)` | Warten, höchstens 1000 ms je Aufruf |
| `poll_key()` | -1 ohne Ereignis, sonst Bit 8 = gedrückt, Bits 0–7 = normalisierter ZehOS-Tastencode (Set 1) |
| `poll_event(ptr)` | 1 für ein Ereignis in 16 Byte Gastspeicher, 0 ohne Ereignis, -1 bei Hostfehler; Details unten |
| `should_exit()` | 1, wenn das Fenster geschlossen wird; die App muss dann zügig enden, sonst beendet sie der Kernel nach 5 s (siehe [Grenzen](#grenzen)) |
| `pointer_capture(on)` | 1 fängt den Zeiger ein, 0 gibt ihn frei; 0 bei Erfolg, -1 wenn das Fenster nicht aktiv ist. Seit ZehOS 0.2.22 |

`poll_event` schreibt vier Little-Endian-`i32` in der Reihenfolge `type, code, x, y`.
Nicht ausgerichtete Adressen sind erlaubt. Ein ungültiger 16-Byte-Bereich trappt **vor** der Entnahme;
bei Rückgabe 0 oder -1 bleibt der Zielbereich unverändert. `poll_key` und `poll_event` lesen unabhängige Puffer.
Sind 64 Einträge von `poll_key` ungelesen (Drücken und Loslassen belegen je einen), werden weitere Drücke verworfen,
das Loslassen einer gemeldeten Taste aber nie, damit keine Taste in der App hängen bleibt.

| type | Bedeutung von code und Koordinaten |
| --- | --- |
| 1 / 2 | Taste gedrückt / losgelassen; `code` = normalisierter ZehOS-Tastencode, `x=y=0` |
| 3 | Text als Unicode-Skalar in `code`, `x=y=0`; ungültige UTF-16-Folgen werden U+FFFD |
| 4 | Zeigerbewegung; `code=0`, `x/y` = Pixel im zuletzt gezeichneten App-Bild |
| 5 / 6 | Maustaste gedrückt / losgelassen; `code` = 1 links, 2 rechts, 4 Mitte, `x/y` wie oben |
| 7 | Mausrad; `code` = Schritte, positiv aufwärts, negativ abwärts, `x/y` wie oben |
| 8 | Eingabe zurücksetzen; `code=x=y=0`, alle gehaltenen Tasten/Maustasten verwerfen |
| 9 | relative Zeigerbewegung bei eingefangenem Zeiger; `code=0`, `x/y` = Pixel seit dem letzten Ereignis (rechts/unten positiv) |
| 10 | Fenstergröße; `code=0`, `x/y` = Breite/Höhe des Fensterinhalts in Pixeln, je Achse auf 1920 bzw. 1200 begrenzt (größere Fenster passt der Kernel ein). Seit ZehOS 0.5.1 |

Wiederholte Tastendrücke kommen erneut als Typ 1, Text zusätzlich als Typ 3. Pfeile verwenden 72/75/77/80,
Entf 83, AltGr 96. Ein E0-Merkmal steht nicht zur Verfügung; Ziffernblock und Navigation können denselben
Tastencode haben. Texteingabe deshalb aus Typ 3 lesen. Bei Fokusverlust werden wartende Ereignisse und
angefangene Surrogatpaare verworfen und durch Reset ersetzt. Der Puffer hält 128 Ereignisse;
bei Überlauf bleiben Reset und der neueste Input. Aufeinanderfolgende Bewegungen werden zusammengefasst.

Koordinaten berücksichtigen Bildskalierung und Zentrierung. Druck und Rad in schwarzen Rändern werden
ignoriert, Bewegung und Loslassen am Bildrand begrenzt. Ein begonnenes Ziehen behält alle Maustasten auch
außerhalb des Fensters bis zum letzten Loslassen oder Reset. Die App bestimmt die Bildgröße über `present`.
Typ 10 meldet die Größe des Fensterinhalts beim ersten Zeichnen und nach jeder Änderung; mehrere Änderungen
zwischen zwei Abfragen ergeben eine Meldung mit der letzten Größe, Reset und Überlauf verwerfen sie nicht. Eine App,
die danach Bilder in dieser Größe liefert, wird 1:1 gezeichnet. Apps ohne Typ 10 (oder ältere Kernel) behalten ihre
feste Größe. Bis das nächste Bild kommt, gelten Zeigerkoordinaten weiter für das zuletzt gezeichnete Bild; die App kann solche Ereignisse nicht von späteren unterscheiden. Der Kernel passt das Bild
seitentreu in den Fensterinhalt ein (nächster Nachbar, vergrößernd wie verkleinernd, Rest schwarz); Mauspositionen
kommen in Bildkoordinaten an. Scharf, also 1:1, ist es nur bei genau passender Größe: Ein Paketfenster öffnet mit
798×519 Inhalt.

**Zeiger einfangen:** Nach `pointer_capture(1)` erhält die App alle Zeigerereignisse, auch außerhalb ihres
Fensters; Taskleiste und andere Fenster reagieren dann nicht auf die Maus. Bewegungen kommen nur noch als Typ 9;
aufeinanderfolgende Deltas werden addiert. Maustasten (5/6) zählen überall und tragen auf das Bild begrenzte
Koordinaten; Tasten und Rad bleiben unverändert. Esc, Fokusverlust,
Fensterwechsel, F4 und Schließen geben den Zeiger frei; bei eingefangenem Zeiger erreicht Esc die App als Taste. Ein weiteres Esc führt zur Textshell. Nach der Freigabe
kommen wieder absolute Bewegungen (Typ 4), daran erkennt die App sie; bei Fokusverlust zusätzlich ein Reset.
Eine App ohne Aufruf von `pointer_capture` verhält sich wie bisher. Der Import fehlt in Kerneln vor 0.2.22;
eine App, die ihn importiert, startet dort nicht und setzt deshalb `min-kernel` (siehe unten, Veröffentlichen).
Ab ZehOS 0.5.2 bleiben relative PS/2-Mauspakete beim Zeigerfang auch am Rand des Gastbildschirms als Deltas erhalten. Bei absoluten
Tablets entstehen Deltas weiterhin aus Bildschirmpositionen; ihre Bewegung endet am Gastbildschirm- beziehungsweise
Hostfensterrand. Der Desktopzeiger wird solange nicht gezeichnet, wie ein Fenster den Zeiger einfängt (ab ZehOS 0.5.128, für jede App
mit `pointer_capture`); die App zeichnet bei Bedarf selbst einen Zielpunkt. Für echtes Mouselook braucht die VM ein relatives Gerät: In QEMU
startet `scripts/start-qemu.ps1 -RelativeMouse` ohne USB-Tablet (nur die PS/2-Maus; ein Klick ins Hostfenster fängt die Maus, Strg+Alt+G gibt sie zurück); mit Tablet
endet die Bewegung am Rand. Das Verhalten unter VMware ist nicht geprüft.

**Rasterisierung über `zehos_v1` (ab ZehOS 0.5.13):**

Der Kernel zeichnet texturierte Quads nativ in Puffer im Speicher der App, damit 3D-Apps nicht jedes Pixel im Interpreter rechnen. Grundlage und Bildregeln sind die des Software-Renderers SoftGPU von ClassiCube. Den Aufbau beschreibt [der Entwurf](superpowers/specs/2026-11-17-rasterizer-hostfunktion.md).

| Import | Verhalten |
| --- | --- |
| `raster_draw(call)` | Zeichnet nach der 140-Byte-Beschreibung `zehos_raster_call` (Version 1) an Adresse `call`. Erfasst werden Vertices, Farbpuffer, Tiefenpuffer, Textur, Scissor, Viewport, Texturversatz und MVP-Matrix. Flags: Tiefentest, Tiefe schreiben, Farbe schreiben, Alphatest (A < 128), Alphablending, Backface-Culling, 2D, Sprite, texturiert. Je 4 Vertices bilden ein Quad. |
| `raster_fill(ptr, count, value)` | Füllt `count` 32-Bit-Werte ab `ptr` mit `value` (Farb- oder Tiefenpuffer löschen). |

Datenformate (Little Endian):

- **Vertex:** Position `x, y, z` als float an Offset 0, 4 und 8; Farbe als u32 an Offset 12 mit den Bytes R, G, B, A (also `0xAABBGGRR`). Texturiert folgen `u, v` als float an Offset 16 und 20 (24 Byte je Vertex), sonst endet der Vertex nach 16 Byte.
- **Farbpuffer und Textur:** u32 `0xAARRGGBB` (B im niedrigsten Byte), wie bei `present`. Die Textur wird immer gelesen, auch bei farbigen Vertices im Sprite-Pfad; ohne eigene Textur eine weiße 1×1-Textur übergeben.
- **Tiefenpuffer:** float, nur nötig für 3D mit Tiefentest oder Tiefe schreiben; Löschwert üblich 1e8.

Die genaue Feldtabelle steht im Entwurf.

Beide liefern 0 oder `EINVAL` (28) bei unzulässigen Werten. Unzulässig sind unbekannte Version oder Flags, `count` nicht durch 4 teilbar oder über 262 144, Bild über 1920×1200, Zeilenabstand kleiner als die Breite oder über 7680, Textur keine Zweierpotenz und Scissor außerhalb; bei `raster_fill` mehr als 9 216 000 Werte. Liegt ein Bereich (Beschreibung, Vertices, Puffer, Textur) nicht im linearen Speicher, trappt der Aufruf. Der Kernel hält keinen Zustand und keine Handles; alle Puffer bleiben im Speicher der App. Die App sollte bei `EINVAL` selbst zeichnen. Ein Aufruf läuft ohne Unterbrechung im Worker der App; sehr viele große Quads können ihn entsprechend lange belegen, wie jede Rechenschleife der App selbst.

Ob der Kernel die Funktionen hat, meldet die WASI-Umgebung (siehe unten): `ZEHOS_FEATURES` enthält dann `raster_v1`. Ältere Kernel liefern eine leere Umgebung. Ein Modul mit diesen Imports lädt dort trotzdem: Der Loader ignoriert unbekannte Imports, und wasm3 meldet einen fehlenden Import erst, wenn er tatsächlich aufgerufen wird (Trap). Die App ruft die Funktionen deshalb nur, wenn `raster_v1` gemeldet ist, und braucht dann kein höheres `min-kernel`. Beispiel: `experiments/ClassiCube.Wasi/platform/Raster_ZehOS.c`.

**Netzwerk über `zehos_v1`:**

Nur ein signiertes Manifest mit `capability=net` erlaubt TCP-Verbindungen; `scripts/build-package.py package --network` setzt die Zeile. Die Berechtigung umfasst auch localhost und private LAN-Adressen. Es gibt höchstens vier Verbindungen und 64 KiB je Sende- und Empfangspuffer. IPv4-Adressen und ASCII-DNS-Namen sind möglich. TLS gibt es über das Flag `ZEHOS_NET_TLS` (siehe unten); es braucht keine eigene Berechtigung.

Alle Funktionen liefern einen WASI-Preview-1-Fehlercode (`0` bei Erfolg). Gastpuffer und Ausgabezeiger werden vor dem Hostzugriff geprüft; ungültige Bereiche verursachen einen Trap. Ausgabezahlen sind 32-Bit-Werte im Little-Endian-Format und dürfen unausgerichtet sein.

| Import | Verhalten |
| --- | --- |
| `net_open(host, len, port, flags, out_handle)` | Startet DNS und TCP asynchron. `flags` ist 0 oder `ZEHOS_NET_TLS` (1); andere Bits ergeben `ENOTSUP` (58), auch auf älteren Kerneln ohne TLS. Das Handle gehört zur App-Sitzung. Ohne Berechtigung `EACCES` (2). |
| `net_status(handle)` | `EAGAIN` (6) während DNS/Connect und gegebenenfalls TLS-Handshake, danach 0 oder ein Fehler; der Verbindungsaufbau hat einschließlich Handshake ein Zeitlimit von 10 s. |
| `net_send(handle, ptr, len, out_n)` | Übernimmt bis zu `len` Bytes in den begrenzten Sendepuffer; `out_n` meldet die übernommene Anzahl. Bei vollem Puffer `EAGAIN`. Ein erfolgreicher Aufruf bestätigt nicht die Zustellung. |
| `net_recv(handle, ptr, len, out_n)` | Liefert vorhandene Daten; bei leerem Puffer `EAGAIN`. Erfolg und `out_n=0` bei nichtleerem Zielpuffer bedeuten EOF. |
| `net_close(handle)` | Gibt das Handle frei und veranlasst das Schließen der Verbindung. Offene Handles werden beim Ende der Wasm-Sitzung ebenfalls geschlossen. Das Handle ist sofort frei, der Netzworker beendet die Verbindung aber erst später. Geschlossene Verbindungen zählen nicht gegen die Grenze von vier offenen Verbindungen; diese Grenze gilt global über alle Wasm-Sitzungen, nicht je App. Im Worker liegen insgesamt höchstens acht Verbindungen: Ist der Worker im Rückstand (zum Beispiel bei einem nicht abbrechbaren Cosmos-Connect), scheitert `net_open` auch mit weniger als vier offenen Handles weiter mit `EMFILE`; die Anwendung sollte dann kurz warten und es erneut versuchen. |

Einzelne Übertragungen sind auf 64 KiB begrenzt. Häufige Fehler sind `EBADF` (8), `EINVAL` (28), `EIO` (29), `EMFILE` (33), `ENOENT` (44, DNS-Auflösung fehlgeschlagen), `ENOTSUP` (58) und `ETIMEDOUT` (73). Für Datenverkehr nach dem Verbindungsaufbau muss die Anwendung selbst eine geeignete Frist setzen. Cosmos-interne Connect- und Sendewartephasen sind nicht sofort abbrechbar; währenddessen können andere Netzwerkaufträge warten, die Oberfläche bleibt durch den Netzwerkworker bedienbar. Ein gleichzeitig mit `net_close` beginnender Connect kann das Ziel noch erreichen; der Worker schließt den Socket nach Rückkehr des Cosmos-Aufrufs. Das ABI kennt außerdem `ECONNREFUSED` (14), `ECONNRESET` (15) und `EHOSTUNREACH` (23). Cosmos 3.0.94 unterscheidet diese Fälle nicht: Ein abgelehnter oder unerreichbarer Verbindungsaufbau meldet `EIO`, ein Abbruch durch RST erscheint wie ein normales Verbindungsende (`net_recv` liefert 0 Bytes). Anwendungen sollten die drei Werte trotzdem behandeln.

**TLS (`ZEHOS_NET_TLS`):** Der Kernel führt nach dem TCP-Aufbau einen TLS-1.2/1.3-Handshake mit denselben Suiten, Grenzen und derselben Zertifikatsprüfung wie die Shell aus (eingebautes Mozilla-Wurzelbundle, höchstens 8 Zertifikate je Kette). Der übergebene `host` ist zugleich SNI und Prüfname; ein IPv4-Literal wird ohne SNI gegen die IP-SAN geprüft. Eine Option zum Übergehen der Prüfung oder eigene Vertrauensanker gibt es nicht. `net_send` und `net_recv` übertragen Klartext; die Grenzen von vier Verbindungen und 64 KiB gelten für Klartext. Zusätzliche Fehler:

| Code | Bedeutung |
| --- | --- |
| `ENOSYS` (52) | sofort aus `net_open`: UTC-Uhr unplausibel, kein Hardwarezufall (RDRAND/RDSEED/virtio-rng) oder Wurzelbundle nicht lesbar |
| `EPERM` (63) | aus `net_status`: Zertifikat abgelehnt (Kette, Name, Gültigkeit, Verwendungszweck) |
| `EPROTO` (65) | aus `net_status`, `net_send` oder `net_recv`: sonstiger TLS-Fehler oder Alert des Servers |
| `ECONNRESET` (15) | Verbindung endet ohne `close_notify`, im Handshake oder nach den bereits gelieferten Daten |

Nach `close_notify` meldet `net_recv` EOF wie bei TCP. Endet die Verbindung ohne `close_notify`, liefert `net_recv` erst die restlichen Daten und dann `ECONNRESET`. Viele Server schließen ohne `close_notify`; eine Antwort mit bekannter Länge sollte die App deshalb nach dem letzten Byte selbst beenden. `net_close` sendet nach Möglichkeit `close_notify`. Die Wurzeln werden beim ersten TLS-Aufruf einmal je Kernellauf eingelesen; dieser Aufruf von `net_open` dauert entsprechend länger.

**WASI Preview 1:**

| Bereich | Stand |
| --- | --- |
| Konsole | `fd_write` nur auf stdout/stderr. stderr wird gesammelt; die letzte Zeile erscheint bei Exitcode ≠ 0 im Fenster. |
| Argumente, Umgebung | `argv` ist nur `["app"]`. Die Umgebung enthält ab ZehOS 0.5.13 genau `ZEHOS_FEATURES=<Liste>`, eine kommagetrennte Liste optionaler `zehos_v1`-Fähigkeiten (heute `raster_v1`). Ältere Kernel liefern eine leere Umgebung. |
| Uhren, Zufall | `clock_time_get` (Uhr 0 = UTC, sonst monoton) und `random_get` (Hardwarezufall über RDSEED/RDRAND, sonst virtio-rng; fehlt er oder versagt er, liefert der Aufruf `EIO` (29) statt Erfolg, und der Puffer ist nicht zu verwenden. Apps müssen den Status prüfen und dürfen keinen eigenen Rückfall auf Uhr oder Konstanten bauen. In wasi-libc (wasi-sdk 25) meldet `getentropy` (höchstens 256 Byte je Aufruf) den Fehler als `EIO`; `arc4random`/`arc4random_buf` brechen dagegen mit einem Trap ab, und die .NET-WASI-Laufzeit nutzt voraussichtlich diesen Weg. Solche Apps starten ohne Hardwarezufall also nicht). |
| Dateien | Das eigene Paketverzeichnis `files/` ist als `/` (fd 3) nur lesend freigegeben. Pfade relativ ohne `..`. `path_open`, `fd_read`, `fd_pread`, `fd_seek`, `fd_tell`, `fd_filestat_get`, `path_filestat_get`, `fd_close`; höchstens 16 offene Dateien. Mit `capability=storage` zusätzlich der schreibbare App-Speicher `/save` (fd 4), siehe „App-Speicher“. |
| Nicht vorhanden | Schreiben, Anlegen und Löschen außerhalb von `/save`, Verzeichnisse des Pakets lesen, `poll_oneoff` (also kein `sleep`/`nanosleep` der libc; `zehos_v1.sleep_ms` verwenden), WASI-Sockets, Threads. Diese Aufrufe liefern `ENOSYS` oder `EBADF`. |

`path_filestat_get` fragt Dateien und Ordner innerhalb des eigenen Pakets über den vorgeöffneten
Ordner fd 3 ab. `.` bezeichnet die Paketwurzel. Größe und Dateityp sind vorhanden; Zeitstempel und
Inodewerte sind null. Alle Gastbereiche werden vor dem Hostzugriff geprüft. Pfade verwenden dieselben
Schutzprüfungen wie `path_open`: keine absoluten Pfade, `..`, leeren Komponenten, Backslashes, Doppelpunkte
oder Nullbytes. Pakete haben keine symbolischen Links. `path_readlink` meldet für einen bestehenden
Nicht-Link `EINVAL`; fehlende Dateien bleiben `ENOENT`, Zugriffsfehler `EACCES`, sonstige Dateifehler `EIO`.
Verzeichnislisten (`fd_readdir`) und Öffnen von Verzeichnis-Handles des Pakets bleiben nicht verfügbar.

### App-Speicher `/save` (Etappe 13.4)

Pakete mit `capability=storage` erhalten einen eigenen, schreibbaren Ordner als zweiten vorgeöffneten Ordner `/save` (fd 4). Er liegt im Legacy-Profil unter `/data/.zehos-apps/<paket>/<konto-id>`, gehört also dem angemeldeten Konto. Andere Konten, der Dateimanager und andere Apps sehen ihn nicht.

**Wann `/save` fehlt:** Es fehlt, wenn niemand angemeldet ist, `/data` nicht eingebunden ist oder die Fähigkeit nicht im Manifest steht. `fd_prestat_get(4)` liefert dann `EBADF`, die WASI-libc kennt nur `/`, und `fopen("/save/...")` scheitert mit `ENOENT`/`ENOTCAPABLE`. Die App muss ohne Speichern weiterlaufen können.

**Unter `/save` erlaubt:**
- `path_open` mit `O_CREAT`, `O_EXCL`, `O_TRUNC`, `O_DIRECTORY` sowie Lese- und Schreibrechten; `fd_write`, `fd_pwrite`, `fd_read`, `fd_pread`, `fd_seek` (auch über das Ende hinaus) und `fd_filestat_set_size` auf Dateien;
- `fd_readdir` auf geöffneten Ordnern (`opendir("/save")` öffnet `.`);
- `path_create_directory`, `path_remove_directory` (nur leer), `path_unlink_file`, `path_rename` (Quelle und Ziel unter `/save`; ein vorhandenes Ziel wird atomar ersetzt), `path_filestat_get`, `fd_sync`, `fd_close`.

**Gesperrt:**
- `path_link` und `path_symlink` liefern `ENOTCAPABLE`.
- Schreibende Aufrufe auf das Paket (fd 3) liefern `ENOTCAPABLE` bzw. `EBADF`; die Rechte gelten je fd.
- Namen folgen den Regeln für Nutzerpfade: kein `..`, keine leeren Komponenten, nichts mit `.zehos-` am Anfang, kein abschließender Punkt oder Leerraum, keine `\`, `:`, `|`.

**Konsistenz:** Eine geöffnete Datei liegt vollständig im Kernel und wird erst bei `fd_sync` oder `fd_close` als Ganzes ersetzt (Temp + Rename). Nach einem Absturz oder Stromausfall bleibt die alte oder die neue Fassung, nie eine halbe. `O_TRUNC` leert nur den Puffer: Bis zum erfolgreichen `fd_close` bzw. `fd_sync` bleibt die alte Fassung auf der Platte, ein gescheitertes Speichern zerstört also nichts. Endet die App ohne `fd_close`, auch durch einen Trap, schließt das Laufzeitende alle Dateien und schreibt dabei ihren aktuellen Inhalt; bei einem harten Abbruch des Rechners gehen ungespeicherte Änderungen verloren. Heute läuft höchstens eine Paket-App gleichzeitig. Wer mehrere Dateien gemeinsam ändert, schreibt in eine Temp-Datei und benennt sie danach um. Ein Umbenennen auf denselben Namen (auch nur in anderer Groß-/Kleinschreibung) bleibt ohne Wirkung.

**Einschränkungen:** Alle Pfade beziehen sich auf `/save` (fd 4). Geöffnete Unterordner taugen nur für `fd_readdir`, nicht als Ausgangspunkt für `openat`/`fstatat` (`EBADF`). Pfade mit abschließendem `/` oder `./`-Teilen gelten als unzulässig (`EACCES`). Einen Schreibzugriff gibt es nur mit `fd_write`- oder `fd_filestat_set_size`-Recht; `O_CREAT` allein legt die Datei an, ohne den fd beschreibbar zu machen.

**Grenzen je App und Konto:**
- 64 MiB Gesamtgröße (jeder Ordner zählt mit 32 KiB, einem FAT-Cluster), 1024 Einträge;
- 16 MiB je Datei;
- 8 gleichzeitig beschreibbare Dateien;
- 16 MiB für alle geöffneten Dateien einer App-Instanz zusammen (sie liegen im Kernel-Speicher).

**Fehler** (nie Trap):

| errno | Ursache |
| --- | --- |
| `ENOSPC` (51) | Quote, Einträge, Pufferbudget, voller Datenträger oder voller Ordner |
| `EFBIG` (22) | Datei über 16 MiB |
| `EMFILE` (33) | mehr als 8 beschreibbare Dateien |
| `EBUSY` (10) | Das Datenlaufwerk wird gerade ausgehängt (`disk unmount`, `shutdown`, `reboot`) oder eine Systemaktion sperrt das Schreiben; Lesen geht weiter. Ein laufendes Schreiben wird vorher abgeschlossen; das Aushängen wartet so lange (bis zum Ersetzen einer Datei von höchstens 16 MiB). |
| `ENOENT` (44) | Datei fehlt oder das Laufwerk wurde ausgehängt |
| `EACCES` (2) | unzulässiger Pfad |
| `EIO` (29) | sonstiger Laufwerksfehler |

`fd_close` meldet einen Schreibfehler ebenfalls, der fd ist danach trotzdem frei und die alte Fassung bleibt.

## Grenzen

- **Grafische Apps:** Eine App startet nur als Fenster aus dem Startmenü. Reine Konsolen-Apps und einen Shellbefehl `run` gibt es noch nicht.
- **Gleiche `id` in Format 1 und 2 (N5-H):** Ist eine `id` als Wasm-Paket (dieses Format) und als natives Paket (Format 2, mit `entry`) installiert, zeigt das Startmenü einen Eintrag und startet die native Version; das Wasm-Paket bleibt nur im Menü, wenn der Index v2 die `id` nicht als Menüeintrag enthält (nicht installiert oder Index beschädigt, der Kernel schreibt dann eine Zeile `Startmenue: Index v2 unbrauchbar, nur Pakete v1 (…)` ins Systemprotokoll). Die Wasm-Version startet mit `run --pkg <id> --wasm` aus einem Terminal des Desktops (Kernel mit Linux-Lauf, seit #932 Standard); die Ausgabe bestätigt nur die Anforderung, ob das Fenster aufgeht (Wasm-Laufzeit frei, Platz im Desktop), zeigt der Desktop. Abgefangen wird nur genau diese Form mit einer gültigen Paketkennung; ein Programmpfad mit `/` (`run --pkg /usr/bin/x --wasm`) startet das native Programm und gibt ihm `--wasm` als Argument. `pkg install <id>` wählt in einem Kernel mit LinuxRun die native Version und lässt ein installiertes Wasm-Paket stehen; `pkg remove <id>` entfernt die id aus beiden Beständen ([Paketformat, Befehle](PACKAGE_FORMAT.md#befehle)).
- **Eine App zur Zeit:** Alle Paket-Apps teilen einen Worker. Läuft eine, startet keine zweite.
- **CPU-Fehler:** Löst der App-Code eine der Ausnahmen #DE (Division durch null), #UD (ungültiger Befehl), #GP (allgemeine Schutzverletzung) oder #PF (Seitenfehler) aus (etwa durch einen Fehler im Interpreter oder im AOT-Code), beendet der Kernel nur die App. Andere Ausnahmen wie NMI, Machine Check oder Double Fault halten das System wie bisher an. Das Fenster meldet „CPU-Fehler im App-Code; die App wurde beendet. Neustart empfohlen.“ Der Kernel gibt Thread, 8-MiB-Stack und nativen Speicher dieses Laufs wieder frei. Unter AOT gilt das nur, wenn die Ausnahme im AOT-Code der App lag; lag sie in der Laufzeit WAMR selbst, bleibt ihr Speicher belegt. Früher liefen Apps danach bis zum Neustart unter wasm3; diesen Rückfall gibt es seit N5-K Stufe 1 nicht mehr (wasm3 entfernt, WAMR-AOT ist die einzige Wasm-Laufzeit). Was der Kernel nach einem solchen Fehler in WAMR für weitere Starts tut, ist hier nicht belegt. Erst nach drei Fehlern, nach denen etwas belegt blieb oder offen war (auch nicht sauber geschlossene Dateien oder Verbindungen), starten Paket-Apps bis zum Neustart nicht mehr. Eine Ausnahme in einer Hostfunktion hält das System wie bisher an.
- **Ressourcen:** höchstens 256 MiB lineare Memory, 1 MiB Wasm-Stack, Modul höchstens 64 MiB, kein Gaslimit für Paket-Apps. Die 256 MiB sind eine Obergrenze, keine Zusage: Nach Anmeldung, Netzstart und Paketinstallation waren unter QEMU/KVM rund 425 MB belegt (18. November 2026, vor dem Start von ClassiCube). In einer VM mit 512 MiB blieben damit für eine App rund 80 MB frei; Messwerte für ClassiCube stehen in der [README](../README.md).
- **Beenden:** Nach dem Schließen des Fensters hat die App 5 s Zeit, über `should_exit()` selbst zu enden. Danach beendet der Kernel den Lauf (Roadmap 12.4-I2-A): Er endet am nächsten Prüfpunkt als Trap mit Status `Aborted`, das Protokoll zeigt `WASM Abbruch: App reagierte 5 s nicht auf das Schliessen`, und das Paket ist wieder frei. Prüfpunkte sind vor und nach jedem Hostaufruf (nie mitten darin) und unter wasm3 jeder Aufruf einer Wasm-Funktion und jeder Schleifendurchlauf (Roadmap 12.4-I2-B), also auch eine Schleife ganz ohne Aufruf. Unter AOT beendet der Scheduler-Tick eine solche Schleife, sobald er den Lauf im übersetzten Code antrifft (#423, R8). Grenzen: Ein langer Hostaufruf verzögert den Abbruch bis zu seinem Ende (heute höchstens 10 s im Netz, 1 s je `sleep_ms`). Die Hauptschleife sollte deshalb `should_exit()` abfragen. Ein Abbruch kann Speicherstände unvollständig hinterlassen.
- **Speicherstände nur mit `capability=storage`:** Ohne diese Fähigkeit können Apps nichts dauerhaft speichern; mit ihr nur im eigenen Ordner `/save` (siehe [App-Speicher](#app-speicher-save-etappe-134)).
- **Tasten:**
  - Das erste Esc bei eingefangener Maus gibt den Zeiger frei und erreicht die App als Taste; Wiederholungen eines gehaltenen Esc gehen nicht weiter. Ein erneutes Esc bei freiem Zeiger führt zur Textshell. F4 wechselt jederzeit zwischen Desktop und Textshell.
  - Bei Fokusverlust werden gehaltene Tasten losgelassen.
- **Pause:** Ist das Fenster nicht aktiv oder nicht sichtbar, blockiert `present` und `ticks_ms` steht still.
- **Fehler:** Ein Trap (ungültiger Speicherzugriff, falscher indirekter Aufruf) beendet nur die App; das Fenster zeigt die Ursache. Ein Fehler im Interpreter oder Host kann trotzdem den Kernel treffen. Das ist eine logische Grenze, keine Prozessisolation.
- **AOT (im Kernel Standard und einzige Wasm-Laufzeit; im Branch `packages` enthält bisher nur Doom 1.1.1 ein `.aot`):** Ein Paket darf `<entry ohne .wasm>.wamr245-aot5-x64-bc-nrz.aot` enthalten ([Paketformat](PACKAGE_FORMAT.md#aot-datei-optional-aot-plan-etappe-e)). Seit N5-K Stufe 1 ist es Pflicht: Ohne passendes `.aot` (fremde Kennung, über 64 MiB, Kernel ohne WAMR wie Recovery und Installer) lehnt der Start mit Meldung ab; scheitert das `.aot`, endet der Start ohne zweiten Versuch. Ältere Kernel installieren solche Pakete und starten das `.wasm` unter wasm3; dieselbe App sollte deshalb unter beiden Laufzeiten gleich funktionieren. Unterschiede unter AOT: kein Gasbudget, und eine WASI-Funktion, die ZehOS nur als Stub anbietet, trappt bei einer ungültigen Gastadresse, statt wie unter wasm3 `EBADF`/`ENOSYS` zu liefern. NetSurf und andere Apps mit Ausnahmen im exnref-Format laden unter WAMR 2.4.5 nicht und starten deshalb nur noch als native Pakete.
- **Paketformat:**
  - höchstens 128 Dateien und 128 MiB je Paket
  - Pfade nur aus `A–Z a–z 0–9 . _ -`, ohne Groß-/Kleinschreibungs-Duplikate
  - Kennung `[a-z0-9][a-z0-9-]{0,47}`, Anzeigename höchstens 32 ASCII-Zeichen
- **Dauer unter QEMU TCG:** Jede Datei wird beim Installieren und beim ersten Start nach jedem Neustart per SHA-256 geprüft. 28 MB brauchen beim Installieren rund 2 Minuten, beim ersten Start bis zu etwa 30 s.

## Veröffentlichen

1. App bauen (z. B. `python experiments/Wasm.DoomProbe/build.py --source <doomgeneric>`).
2. Lizenztexte aller Bestandteile als Paketdateien beilegen. GPL-Code verlangt zusätzlich, dass die Quellen öffentlich erreichbar sind.
3. Einen Arbeitsbranch von `packages` abzweigen (etwa `git worktree add -b pakete/doom-1.1.0 ../pakete origin/packages`) und darin eine **neue** Version bauen. Veröffentlichte Versionen sind unveränderlich; jede Änderung braucht eine höhere Version.

   ```bash
   python scripts/build-package.py package --key <privater-Schlüssel.pem> --repo <packages-Worktree> --id <id> --version <x.y.z> --name "<Name>" --entry <app.wasm> --min-kernel <x.y.z> <datei>=<pfad> ...
   ```

   `--min-kernel` nennt die ZehOS-Version, die den neuesten verwendeten Import eingeführt hat (die Hostfunktionen oben nennen sie). Ohne neuere Importe kann der Parameter entfallen. Kernel ab 0.3.0 lehnen Installation, Upgrade und Start mit einer Meldung ab, wenn sie älter als dieser Wert sind. Kernel vor 0.3.0 kennen das Feld nicht und verwerfen jedes Manifest mit `min-kernel`, auch wenn sie die Importe hätten; Einzelheiten in [PACKAGE_FORMAT.md](PACKAGE_FORMAT.md).

4. Den Katalog mit **höherer Generation** neu signieren. Das Werkzeug lehnt eine gleiche oder kleinere ab.

   ```bash
   python scripts/build-package.py catalog --key <privater-Schlüssel.pem> --repo <packages-Worktree> --generation <n+1>
   ```

5. Den Arbeitsbranch committen, pushen und per Pull Request nach `packages` bringen; direkte Pushes auf `packages` lehnt GitHub ab. Nach dem Merge übernimmt der Server (`deploy/package-repo`) den Stand innerhalb von 5 Minuten und schaltet ihn als Ganzes um.
6. In ZehOS: `pkg install <id>` oder `pkg upgrade`; beide laden den signierten Katalog automatisch. `pkg update` bleibt als freiwilliger Einzelabruf verfügbar.

Den privaten Herausgeberschlüssel nie ins Repository, in Logs oder auf den Server legen. Geht er verloren, lassen sich keine Pakete mehr veröffentlichen. Ein neuer Schlüssel braucht ein Kernelupdate mit neuem `ProjektZeh/Packages/package-key.pub`. Vorschlag für Schutz, Sicherung und Signierablauf: [PAKETSCHLUESSEL.md](PAKETSCHLUESSEL.md).

## AOT-Datei erzeugen

Übersetzen und Signieren sind zwei getrennte Schritte, weil `wamrc` fremde `.wasm` liest und deshalb ohne Zugriff auf den privaten Schlüssel laufen soll (Sicherheitsdokument, Abschnitt 5, Punkt 2). `scripts/build-package.py aot <wamrc> <app.wasm> -o <app.aot>` übersetzt den Einstiegspunkt mit `wamrc` in nativen x86-64-Code und braucht keinen Schlüssel. `package … --aot-file <app.aot>` legt die fertige Datei danach als `<entry ohne .wasm>.wamr245-aot5-x64-bc.aot` ins Paket, etwa `doom.wamr245-aot5-x64-bc.aot` neben `doom.wasm`. Die Datei steht als gewöhnliche, ordinal einsortierte `file`-Zeile im signierten Manifest; ein neues Manifestfeld gibt es nicht. Hintergrund und Sicherheitsabwägung: [AOT-Plan](superpowers/plans/2026-11-17-aot-kernel.md), Etappe E, und [Sicherheitsdokument](superpowers/specs/2026-11-17-aot-sicherheit.md).

- **Kennung `wamr245-aot5-x64-bc-nrz`:** WAMR 2.4.5, AOT-Formatversion 5 (`AOT_CURRENT_VERSION` in 2.4.5), Ziel x86-64, mit Speicher- und Stackprüfung, `nrz` = ohne Red Zone (Patch unten). Ein anderes WAMR ergibt eine neue Kennung. Die Kennung ist nur eine Behauptung im Dateinamen; der Kernel kann sie nicht prüfen. Dass Schalter und `wamrc` stimmen, stellt allein das Werkzeug beim Übersetzen sicher (siehe Beleg).
- **Feste Schalter:** `--target=x86_64 --cpu=x86-64 --bounds-checks=1 --stack-bounds-checks=1 --size-level=0 --disable-simd`, gleich `ProjektZeh/Native/AotProbe/fixture/compile-aot.sh` im Branch `feature/wasm-aot-runtime`. Weitere Schalter nimmt das Werkzeug nicht an.
- **Festes Werkzeug:** `aot` kopiert die angegebene `wamrc`-Datei in ein temporäres Verzeichnis und führt nur diese Kopie mit absolutem Pfad aus, also ohne Suche im `PATH` und ohne Austausch zwischen Prüfung und Start. Vorher prüft es den SHA-256 der Kopie gegen die Liste `WAMRC_SHA256` im Skript (derzeit nur das gepatchte `wamrc` ohne Red Zone aus dem Neubau vom 24. November, `c4367cf956629f0c2d2799c63d21ecf31313aa2999c98b4ee2fef6558b678197`) und danach `wamrc --version` auf 2.4.5. Ein unbekanntes `wamrc` läuft nicht einmal für `--version`. Der Hash deckt nur diese eine Datei: `wamrc` muss LLVM statisch gelinkt enthalten (Standard eines LLVM-Baus ohne `BUILD_SHARED_LIBS`/`LLVM_LINK_LLVM_DYLIB`). Gemeinsame Systembibliotheken wie die C-Bibliothek deckt die Prüfung nicht ab; das bleibt eine Grenze. `aot` lehnt eine Ausgabe ab, die gleich der Eingabe ist, und löscht eine Teil-Ausgabe, wenn `wamrc` scheitert.
- **Beleg:** `aot` schreibt neben die Ausgabe `<app.aot>.json` mit Kennung, `wamrc`-Version, SHA-256 von `wamrc`, `.wasm` und `.aot` sowie den festen Schaltern. `package --aot-file` verlangt diesen Beleg und bricht ab, wenn der Hash der `.aot` nicht passt, das `.wasm` nicht genau der Einstiegsdatei dieses Aufrufs entspricht, das `wamrc` nicht zugelassen ist oder Schalter oder Kennung abweichen. Der Beleg schützt gegen Verwechslung und veraltete Dateien, etwa eine `.aot` aus einer älteren App-Version. Er ist nicht signiert und schützt nicht gegen einen Angreifer, der auf der Übersetzungs- oder Signiermaschine Dateien ändern kann.
- **Red-Zone-Prüfung:** `aot` und `package --aot-file` disassemblieren die `.aot` mit `objdump` (GNU Binutils) und brechen ab, sobald Code unter RSP zugreift (`[rsp-0x..]`); `aot` löscht die Ausgabe dann. Das belegt am Ergebnis, was die `wamrc`-Prüfsumme nur voraussetzt. Ohne `objdump` baut das Skript keine AOT-Pakete. Einzeln: `python scripts/check-aot-redzone.py <app.aot>` (Ausgabe mit Zähler, Exitcode 1 bei Treffern). Grenzen: Die ganze Datei wird roh disassembliert, ein Treffer in Daten wäre ein Fehlalarm und von Hand zu klären (bei Doom, ClassiCube und den Probe-Fixtures gab es keinen), eine aus dem Takt geratene Dekodierung kann umgekehrt einen echten Befehl verfehlen, und `lea [rsp-0x..]` zählt mit, obwohl es nicht zugreift; Zugriffe über eine Kopie von RSP in einem anderen Register erkennt die Prüfung nicht. Die CI prüft so die committeten Probe-Fixtures; die waren schon mit dem alten `wamrc` frei von Treffern, der Schritt schützt also nur diese Dateien, nicht gegen ein falsches `wamrc` (das fängt `build-package.py` ab).
- **Temporäres Verzeichnis:** `aot` führt `wamrc` aus dem temporären Verzeichnis aus. Ist `/tmp` mit `noexec` eingehängt, `TMPDIR` auf ein ausführbares Verzeichnis setzen.
- **Grenzen:** Das `.aot` zählt gegen 128 Dateien und 128 MiB Paketinhalt und vergrößert den Download auch für Kernel, die es nicht nutzen. Der Pfad mit Suffix darf wie jeder Paketpfad höchstens 200 Zeichen lang sein, sonst bricht `package` ab. Ohne `--aot-file` arbeitet `package` unverändert.
- **Kernelstand:** Der normale Kernel startet nur noch ein passendes `.aot` (N5-K Stufe 1). Ältere Kernel starten jede App unter wasm3 und behandeln die Datei als gewöhnliche Paketdatei: `PackageManifest.Parse` nimmt jeden gültigen Pfad an, `pkg install` lädt und prüft sie wie jede andere Datei per SHA-256, gestartet wird nur `entry`. Die Datei kostet dort also nur Download, Speicherplatz und Prüfzeit.
- **Nur unter Linux:** Für Windows gibt es kein `wamrc`, und der Windows-Entwicklungsrechner hat kein WSL. `.aot`-Dateien entstehen deshalb bis auf Weiteres nur auf einem Linux-Rechner; signiert werden kann danach wie bisher.

### wamrc 2.4.5 und LLVM 18.1.8 bauen

Die Werkzeuge liegen unter `.tools/aot/` und gehören nicht ins Repository. Grundlage ist die Hostprobe 5b ([Bericht](AOT_HOSTPROBE.md)).

1. **LLVM 18.1.8 aus den Quellen:** `llvm-project-18.1.8.src.tar.xz` vom GitHub-Release `llvmorg-18.1.8` laden und die beiliegende Signatur (Tom Stellard) prüfen. Die Hostprobe hat den SHA-256 nur gekürzt festgehalten (`0b58557a…db2f2a`); er muss an Anfang und Ende übereinstimmen. Bauen nur für X86, ohne Clang und Tests, mit `-DCMAKE_CXX_FLAGS="-include cstdint"`, weil GCC 16 `<cstdint>` nicht mehr implizit einbindet. Das vorgebaute LLVM-18.1.8-Paket (Ubuntu 18.04) passt nicht (`wamrc` stürzt in `X86TargetMachine` ab); mit LLVM 23 baut WAMR 2.4.5 nicht (API-Brüche).
2. **WAMR 2.4.5 mit Patch:** `WAMR-2.4.5.tar.gz` von GitHub laden und den SHA-256 `1ab09d51099f276ca4a1d6629f6b589aab2bd0caa01445e05031a4bed22c199b` prüfen. Danach `ProjektZeh/Native/AotProbe/fixture/wamrc-noredzone.patch` anwenden: Er gibt in `aot_compile_wasm` (`core/iwasm/compilation/aot_compiler.c`) nach den LLVM-Optimierungen jeder definierten Funktion das Attribut `noredzone`. Grund: Cosmos 3.0.97 betritt Interrupts ohne Stackwechsel; ohne den Patch überschrieb ein Timer-Interrupt Werte, die der erzeugte Code unterhalb von RSP ablegt (zufällige Traps, Hänger und #GP-Paniken, [Machbarkeit](WASM_FEASIBILITY.md#messung-wasm3-gegen-aot-aot-plan-etappe-f)). `wamr-compiler` gegen das eigene, statisch gebaute LLVM bauen: `cmake -G Ninja -DCMAKE_BUILD_TYPE=Release -DWAMR_BUILD_WITH_CUSTOM_LLVM=1 -DLLVM_DIR=<llvm-build>/lib/cmake/llvm <wamr>/wamr-compiler && ninja` (GCC 16.2.1).
3. **Prüfen:** `wamrc --version` muss 2.4.5 melden. Zugelassen ist genau das `wamrc` mit Patch aus dem nativen Neubau vom 24. November 2026 (SHA-256 `c4367cf956629f0c2d2799c63d21ecf31313aa2999c98b4ee2fef6558b678197`, GCC 14.2, `cmake` und `ninja` aus einem venv, Peter hat den Hash im Terminal zugelassen). Das erste gepatchte `wamrc` vom 17. November (`5809858b…`, gebaut von agent-laser-RED mit GCC 16.2.1) und das frühere ohne Patch (`6b400e9c…`) sind nicht mehr zugelassen. Der Neubau mit GCC 14.2 ist nicht bytegleich zum ersten (`5809858b…`); ein weiter neu gebautes `wamrc` hat fast sicher einen anderen SHA-256 und wird vom Skript abgelehnt. Es in `WAMRC_SHA256` aufzunehmen ist eine eigene Änderung mit Rückfrage; vorher belegen Trap-Tests mit genau diesem `wamrc` (Speicherzugriff außerhalb, tiefe Rekursion) die Prüfungen im erzeugten Code (Sicherheitsdokument, Abschnitt 5, Punkt 3; Fixtures unter `ProjektZeh/Native/AotProbe/fixture/` im Branch `feature/wasm-aot-runtime`).

Ablauf:

```bash
# 1. Übersetzen unter Linux in einer getrennten Umgebung (etwa einem Container) ohne den privaten Schlüssel:
python scripts/build-package.py aot .tools/aot/<wamrc> <app.wasm> -o <app.aot>
# 2. Signieren wie unter „Veröffentlichen“, mit der übersetzten Datei:
python scripts/build-package.py package --key <privater-Schlüssel.pem> --repo <packages-Worktree> --id <id> --version <x.y.z> --name "<Name>" --entry <app.wasm> --aot-file <app.aot> <datei>=<pfad> ...
```

Die Belegdatei `<app.aot>.json` muss neben `<app.aot>` mit auf die Signiermaschine; ist das `.wasm` in Schritt 2 ein anderes als in Schritt 1, bricht `package` ab.

## Natives Paket auf dem Host bauen

N3-C baut unter Linux oder WSL. Ein Rezeptordner wie `pkgs/hello/` enthält
`package.toml`, `manifest.toml` und `build.sh`. Für `manifest.toml` gilt
[Paketformat 2](PACKAGE_FORMAT.md). `package.toml` nennt ein bereits lokal
vorhandenes Container-Image per vollständigem Digest. Für jede externe
Quelle enthält es einen `[[source]]`-Abschnitt mit `name`, öffentlicher
HTTPS-`url` und `sha256`. Der Bau erhält nur die drei Rezeptdateien,
`patches/*.patch` und ausdrücklich unter `local = ["datei"]` benannte
Dateien aus dem Rezeptordner. Für alle Downloads zusammen gilt 1 GiB.

`build.sh` läuft unter `/bin/sh` ohne Netzwerk. `/recipe` und die vorab
geprüften Downloads in `/sources` sind nur lesbar. Zwischenprodukte gehören
nach `/tmp`, reguläre Paketdateien unter `usr/`, `lib/` oder `etc/` nach
`/output/files`. Virtuelle Links stehen im Manifest. Lizenztexte werden
zum Beispiel unter `/output/files/usr/share/licenses/hello/` abgelegt.
Ein Signaturschlüssel gehört außerhalb des Rezeptordners.

```bash
python3 scripts/build-native-package.py pkgs/hello --output out/hello
python3 scripts/package2.py package --key /sicher/test-key.pem --repo out/test-repo \
  --spec out/hello/manifest.toml out/hello/files/usr/bin/hello=usr/bin/hello \
  out/hello/files/usr/share/licenses/hello/LICENSE=usr/share/licenses/hello/LICENSE
```

Der erste Befehl verwendet standardmäßig Rootless-Podman mit der Identität
des aufrufenden Benutzers. Alternativ ist `--runtime docker` mit einem lokalen
Docker-Dienst ohne Umabbildung der Benutzerkennungen möglich. Rootless-Docker
und automatische SELinux-Relabels für eingehängte Pfade sind nicht eingerichtet.
Verwende pro
gleichzeitigem Bau ein eigenes Ausgabeverzeichnis. Die Umbenennung folgt dem
[Verhalten des Paketwerkzeugs](PACKAGE_FORMAT.md#werkzeug).
Die neue Ausgabe enthält `files/`, `manifest.toml` und `build-info.json`
mit Image-Digest, Lizenz, Quellen und Prüfsummen der Eingaben und Produkte.
Der zweite Befehl signiert
das Paket für das angegebene lokale Repository. Toolchain-Freigabe,
Gastabnahme und Veröffentlichung folgen in eigenen Arbeitsschritten.

## Native Programme mit SDL3

Native Programme (Format 2) können SDL3 oder, über `sdl2-compat`, die SDL2-API nutzen. Es gibt nur Fenster mit Software-Bild: kein Audio, keine GPU
(OpenGL, Vulkan), keine Gamepads oder Joysticks, keine Kamera. Die Pakete sind `sdl3`, `sdl3-dev`, `sdl2-compat` und `sdl2-compat-dev` (Rezepte unter
`pkgs/`, Beispiele unter `pkgs/sdl3-beispiele/`).

### Pakete und Rezeptmuster

- **`sdl3`** (3.4.22) enthält `libSDL3.so.0.4.22` mit dem eingebauten Videotreiber `zehos` (Patch `0001-video-zehos.patch`) und den Ereignissen (Patch
  `0002-zehos-events.patch`). Die Bibliothek braucht nur musl und `libzehos` (`depends` im Manifest); `libzehos` bringt der Treiber für `/dev/zehos` mit.
  `sdl3-dev` liefert Header, `libSDL3.a`, `sdl3.pc`, die CMake-Config und den Linkernamen `libSDL3.so`.
- **`sdl2-compat`** (2.32.74) ist `libSDL2-2.0.so.0` und lädt `libSDL3.so.0` zur Laufzeit mit `dlopen`; die SDL2-Bibliothek hat deshalb **nur musl als `NEEDED`**,
  und `sdl3` steht in `depends`, damit sie beim Start da ist. `sdl2-compat-dev` bringt Header, `sdl2-config`, `sdl2.pc` und die CMake-Config.
  Programme gegen die SDL2-API nennen im Manifest **`sdl2-compat`** in `depends` (zum Beispiel `depends = ["musl>=…", "sdl2-compat>=…"]`); `sdl3` kommt über
  dessen `depends` mit. Nur Programme gegen die SDL3-API nennen `sdl3` (Muster `pkgs/sdl3-beispiele/sdl2-demo.toml` und `sdl3-demo.toml`).
- **Ein Rezept, zwei Pakete:** `pkgs/sdl3` und `pkgs/sdl3-dev` haben dieselbe `build.sh`; sie liest die `id` aus `/recipe/manifest.toml` und legt nur den
  Teil ins Paket, der zu dieser `id` gehört. Dasselbe gilt für `sdl2-compat` und `sdl2-compat-dev`. Ein Rezept sieht nur seinen Ordner, deshalb liegen
  gemeinsame Dateien (`libzehos.c`, `zehos.h`, Patches) in beiden Ordnern; `scripts/tests/test_sdl3_pkg.py` und `scripts/tests/test_sdl2_compat_pkg.py`
  prüfen, dass die Kopien gleich sind. Dein eigenes Paket mit `-dev`-Teil folgt diesem Muster.
- **Rezeptregeln:** Quellen kommen mit `sha256` aus `[[source]]` in `package.toml`; Patches liegen unter `patches/` und laufen in Namensreihenfolge; nicht
  gebrauchte Backends sind **ausdrücklich** abgeschaltet (`-DSDL_AUDIO=OFF`, `-DSDL_X11=OFF` …), damit ein späteres Image nichts still einschaltet. Die
  Links `libSDL3.so.0` und `libSDL3.so` stehen im Manifest unter `[link]`, nicht in der Bauausgabe. Die Lizenztexte (auch der eingebetteten Teile) kommen
  unter `usr/share/licenses/<id>/` mit.
- **Eigenes Programm bauen:** gegen `sdl3-dev` beziehungsweise `sdl2-compat-dev` (mit musl-dev und libzehos-dev) in einem Sysroot, dynamisch gelinkt
  (`find_package(SDL3 CONFIG COMPONENTS SDL3-shared)` oder `find_package(SDL2 CONFIG)`, siehe `pkgs/sdl3-beispiele/CMakeLists.txt`). Das Manifest nennt
  `entry`, `name`, `memory-mib`, `exec` und `depends = ["musl>=…", "sdl3>=…"]` (Muster `pkgs/sdl3-beispiele/sdl3-demo.toml`). `pkgs/sdl3-beispiele/`
  hat bisher kein eigenes `build-native-package.py`-Rezept; der Paketbauer bindet kein Sysroot ein.
- **Fenster:** Der Treiber nutzt die Fenster-Surface (`SDL_GetWindowSurface`, `SDL_UpdateWindowSurface`, Software-Renderer `SDL_CreateRenderer(window, "software")`
  oder `SDL_CreateWindowAndRenderer`). Das Bild geht als XRGB8888 an `/dev/zehos`. Das Programm muss aus dem Startmenü laufen (`run` im Terminal: kein Gerät,
  `SDL_CreateWindow` scheitert); höchstens 4 Fenster je Prozess.

### Lizenzen

`libzehos` (Paket `libzehos`, Header `zehos.h`) steht seit #888 unter **LGPL-2.1-or-later** (vorher GPL-2.0-or-later). `libSDL3` linkt dagegen dynamisch; SDL3 und
`sdl2-compat` stehen unter Zlib. Wer ein SDL3- oder SDL2-Programm weitergibt, hält damit die LGPL für `libzehos` ein (Lizenztext und Hinweis auf die Quelle der
Bibliothek mitliefern, Austausch der Bibliothek nicht verhindern); das eigene Programm bleibt davon frei. Die Lizenzfelder in den Manifesten von `sdl3` und `sdl3-dev`
nennen nur den Inhalt des jeweiligen Pakets, nicht `libzehos`.

### Ereignisabbildung

`/dev/zehos` liefert die Ereignisse 1–10 (Tabelle in [LINUX_ABI.md](LINUX_ABI.md)); der Treiber setzt sie so um:

| Gerät | SDL3 |
| --- | --- |
| Taste (Scancode, Make/Break) | `SDL_EVENT_KEY_DOWN/UP` mit SDL-Scancode aus einer Tabelle; Wiederholung als erneutes Drücken (SDL setzt `repeat`) |
| Text (Unicode-Skalar) | `SDL_EVENT_TEXT_INPUT`, nur bei aktiver Texteingabe (`SDL_StartTextInput`) |
| Zeiger, Taste links/rechts/Mitte | `SDL_EVENT_MOUSE_MOTION`, `SDL_EVENT_MOUSE_BUTTON_DOWN/UP` (`SDL_BUTTON_LEFT/RIGHT/MIDDLE`); ein Tastendruck aktiviert das Fenster |
| Rad | `SDL_EVENT_MOUSE_WHEEL`, nur senkrecht (`y`), positiv aufwärts; aktiviert kein Fenster |
| Zeiger relativ (`SDL_SetWindowRelativeMouseMode`) | über `zehos_pointer_capture`; Bewegung als relative Mausbewegung; Esc gibt den Zeiger frei (die Taste kommt trotzdem an) |
| Größenänderung (10) | `SDL_EVENT_WINDOW_RESIZED`; die Fenster-Surface wird in der neuen Größe neu angelegt |
| Reset (Fokusverlust, Fensterwechsel) | gehaltene Tasten und Maustasten werden losgelassen, ein eingefangener Zeiger frei |
| Schließen (X, `should_exit`) | `SDL_EVENT_WINDOW_CLOSE_REQUESTED`; beim letzten Fenster danach `SDL_EVENT_QUIT` |
| Bildbestätigung (11) und unbekannte Typen | werden ignoriert |

Tastaturbelegung ist die deutsche Tastatur des Kernels (Spalten Normal, Shift, AltGr); AltGr meldet SDL als `SDLK_MODE` mit `SDL_KMOD_MODE`.

### Grenzen

- **Kein Audio, keine GPU, keine Gamepads:** Audio, Joystick, Haptik und Kamera sind beim Bau ausgeschaltet; ein Programm initialisiert nur `SDL_INIT_VIDEO | SDL_INIT_EVENTS`.
  OpenGL-, Vulkan- und GPU-Fenster gibt es nicht (nur Software-Surface oder Software-Renderer).
- **Mehrere Fenster und Bildabgabe:** `SDL_UpdateWindowSurface` wartet im Kernel (`PRESENT`), solange das Fenster verdeckt oder nicht aktiv ist oder
  länger als 250 ms nicht gezeichnet wurde. Ein Fenster **ohne Fokus nimmt keine Bilder an**: Ein Thread, der ein hinteres Fenster neu zeichnet, hält
  dort an, bis der Benutzer es aktiviert; ein Signal bricht mit `-EINTR` ab (das Bild fällt weg, SDL meldet dann `SDL_EVENT_QUIT`). Mit mehreren
  Fenstern in **einem** Thread friert damit das ganze Programm ein, wenn es ein inaktives Fenster zeichnet. Abhilfe ohne SDL-Treiber: Der Kernel
  bietet `ioctl ZEHOS_IOC_PRESENT_NOWAIT` (`-EAGAIN` statt Warten, Bild fällt dann weg) und `POLLOUT` auf dem Fenster-fd (Bild würde angenommen, SDL-K,
  siehe [LINUX_ABI.md](LINUX_ABI.md)). Der SDL-Treiber nutzt beides noch nicht und gibt den fd nicht heraus; ein Programm, das ein inaktives Fenster
  nicht anhalten darf, zeichnet nur das aktive Fenster oder nutzt `libzehos` und `/dev/zehos` direkt.
- **Reihenfolge der Ereignisse:** Jedes Fenster hat eine eigene Warteschlange. SDL fragt zuerst das Fenster mit Fokus, dann die anderen ab; wechselt der
  Fokus zwischen zwei Abfragen mehrfach, kann die Reihenfolge der Fenster nicht stimmen. Den Fokus meldet das Gerät nicht; der Treiber schließt ihn aus
  Tasten, Text und Klicks.
- **Keine Layout-Abfrage:** Die Belegung ist fest die deutsche des Kernels. Eine Abfrage oder ein Wechsel des Layouts ist nicht vorgesehen;
  ein Programm darf nicht von einer anderen Belegung ausgehen.
- **Kein E0-Merker, Ziffernblock:** Die normalisierten Tastencodes tragen kein E0-Merkmal; Navigation und Ziffernblock teilen sich einen Code. Die Tabelle
  wählt die Taste **außerhalb** des Ziffernblocks (Pfeile, Bild auf/ab, Pos1/Ende, Enter, Strg), Ziffern kommen als Text. Programme erhalten daher nie
  `SDL_SCANCODE_KP_ENTER`, `KP_0`–`KP_4` oder `KP_6`–`KP_9` als Tasten, nur `KP_MULTIPLY`, `KP_MINUS`, `KP_PLUS` und `KP_5` (Code 76) kommen vor.
- **Startmenü ohne `argv`:** Das Menü startet das Programm ohne Argumente (`argc` = 1, nur `argv[0]` mit dem Pfad). Dateien, Optionen oder Kommandozeile
  braucht das Programm aus anderen Quellen (Konfigurationsdatei im App-Speicher, Auswahldialog im Programm).
- **Ein Programm zur Zeit:** Das Menü startet höchstens ein Programm zugleich; ein zweiter Start meldet „Es laeuft schon ein Programm“.
- **Nicht geprüft:** VMware und echte Hardware; die Gastprobe (`scripts/test-sdl-guest.py`) läuft unter QEMU.
