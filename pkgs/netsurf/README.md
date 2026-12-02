# NetSurf nativ (N5-G)

NetSurf 3.11 mit Framebuffer-Frontend als natives Programm: Bild und Eingabe über `libzehos` (`zehos_native.c`, übersetzt die Ereignisse wie `experiments/NetSurf.Wasi/frontend/zehos.c`), Abruf über NetSurfs curl-Fetcher mit `libcurl`/OpenSSL aus N5-C. Gleiche `id` wie das Wasm-Paket, Version ab 2.0.0. Die Wasm-Quellen bleiben unverändert bis N5-K.

## Bauen

Das Builder-Image braucht flex, bison, gperf, perl und m4 (und libpng/zlib für NetSurfs Hostwerkzeug `convert_image`): `Containerfile` in diesem Ordner leitet es vom festen Builder-Image ab (apk-Pins). Danach den lokalen Digest in eine Rezeptkopie eintragen und `scripts/build-native-package.py <kopie> -o <ziel>` aufrufen. curl und OpenSSL werden nur zum Linken gebaut (gleiche Quellen und Optionen wie `pkgs/libcurl`); zur Laufzeit gelten die Pakete `libcurl`, `openssl`, `ca-certificates`. zlib und libzehos sind statisch eingebunden.

## Abweichungen von der Wasm-Fassung

- **Fetcher:** NetSurfs curl-Fetcher statt `fetch_http.c`. Entfallen sind vorerst die Warnseite bei HTTPS→HTTP-Weiterleitung, die Warnseite für Formulare an `http://` und die 4-Verbindungen-Grenze. Folgepaket, falls gewünscht.
- **Mixed Content:** nicht vom Benutzer ausgelöste `http://`-Abrufe einer HTTPS-Seite scheitern asynchron in `fetch_start` (Umleitung auf eine unbekannte `resource:`-Adresse, 404; ein synchroner Fehlercode brach die ganze Seite ab; `patches/netsurf-zehos-mixed-content.patch`, ohne den Formularteil der Wasm-Fassung). HSTS wertet weiter `urldb` aus. Grenze: Die Sperre sitzt nur im Abruf selbst; das `http://`-Ziel einer Weiterleitung einer Unterressource kann aus dem Cache kommen (`llcache.c`, Weiterleitungspfad ohne `FORCE_FETCH`).
- **Zertifikate:** NetSurf prüft über OpenSSL gegen `/etc/ssl/certs/ca-certificates.crt` (`res/Choices`), nicht über den Kernel-TLS-Weg.
- **Seiten:** Startseite `file:///usr/share/netsurf/pages/index.html`, Ressourcen unter `/usr/share/netsurf/res`.
- **Lizenz (offene Frage):** NetSurf steht unter GPL-2.0-only, OpenSSL unter Apache-2.0 (nur mit GPL-3 kompatibel). Gedacht ist die Systembibliotheks-Ausnahme, weil OpenSSL als eigenes Paket zur Laufzeit geladen wird; das ist nicht rechtlich geklärt, Peter wird informiert.
- **Nicht gebaut/geprüft:** PNG/JPEG/SVG bleiben aus wie bei Wasm.

## Gastprobe

`scripts/test-netsurf-native-guest.py` startet den Gast und prüft HTTP, Weiterleitung, HTTPS (Test-CA und selbstsigniert), Mixed Content, Maximieren (Seite bis an den Rand, Adresse und Zurück im maximierten Fenster, Wiederherstellen), Schließen über X und zwei Starts nacheinander. Mit `--wasm-package <ordner>` (Paketordner wie bei `scripts/test-netsurf-desktop.py`) installiert es zusätzlich die Wasm-Version derselben `id`, prüft, dass das Menü trotzdem die native startet, öffnet die Wasm-Version mit `run --pkg netsurf --wasm` und vergleicht die Startseiten: Anteil der Punkte im Seitenbereich, die nicht Hintergrund sind, höchstens 0,5 Prozentpunkte auseinander. Es braucht eine ISO mit Testschlüssel und einen `--build`-Ordner mit den Paketen netsurf, musl, libcurl, openssl und ca-certificates. Die Adresszeilen- und X-Koordinaten im Skript sind noch nicht am echten Fenster bestätigt. HSTS prüft die Gastprobe nicht. Die „erscheint nicht“-Prüfungen (selbstsigniert, Mixed-CSS) sind Negativprüfungen und bestehen auch bei langsamem oder leerem Bild; aussagekräftig sind sie nur zusammen mit den Positivprüfungen derselben Läufe.
