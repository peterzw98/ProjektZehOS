# NetSurf nativ (N5-G)

NetSurf 3.11 mit Framebuffer-Frontend als natives Programm: Bild und Eingabe über `libzehos` (`zehos_native.c`, übersetzt die Ereignisse wie `experiments/NetSurf.Wasi/frontend/zehos.c`), Abruf über NetSurfs curl-Fetcher mit `libcurl` aus N5-C (mbedTLS 3.6.8 statisch darin, kein OpenSSL, #821). Gleiche `id` wie das Wasm-Paket, Version ab 2.0.0. Die Wasm-Quellen bleiben unverändert bis N5-K.

## Bauen

Das Builder-Image braucht flex, bison, gperf, perl und m4 (und libpng/zlib für NetSurfs Hostwerkzeug `convert_image`): `Containerfile` in diesem Ordner leitet es vom festen Builder-Image ab (apk-Pins). Danach den lokalen Digest in eine Rezeptkopie eintragen und `scripts/build-native-package.py <kopie> -o <ziel>` aufrufen. curl und mbedTLS werden nur zum Linken gebaut (gleiche Quellen und Optionen wie `pkgs/libcurl`); zur Laufzeit gelten die Pakete `libcurl` und `ca-certificates`. zlib und libzehos sind statisch eingebunden.

## Abweichungen von der Wasm-Fassung

- **Fetcher:** NetSurfs curl-Fetcher statt `fetch_http.c`. Die 4-Verbindungen-Grenze der Wasm-Fassung entfällt.
- **Bekannte Lücke (#836, nach N6-Z):** Leitet eine HTTPS-Seite per Weiterleitung auf `http://` um, lädt die native Fassung das Ziel **ohne Warnung unverschlüsselt**; ebenso geht ein Formular von einer HTTPS-Seite an ein `http://`-Ziel ohne Bestätigung hinaus. Die Wasm-Fassung zeigt in beiden Fällen eine Warnseite (`fetch_http.c`, `warned_targets.h`).
- **Mixed Content:** nicht vom Benutzer ausgelöste `http://`-Abrufe einer HTTPS-Seite scheitern asynchron in `fetch_start` (Umleitung auf eine unbekannte `resource:`-Adresse, 404; ein synchroner Fehlercode brach die ganze Seite ab; `patches/netsurf-zehos-mixed-content.patch`, ohne den Formularteil der Wasm-Fassung). HSTS wertet weiter `urldb` aus. Grenze: Die Sperre sitzt nur im Abruf selbst; das `http://`-Ziel einer Weiterleitung einer Unterressource kann aus dem Cache kommen (`llcache.c`, Weiterleitungspfad ohne `FORCE_FETCH`).
- **Zertifikate:** NetSurf prüft über libcurl mit mbedTLS gegen `/etc/ssl/certs/ca-certificates.crt` (`res/Choices`), nicht über den Kernel-TLS-Weg.
- **Seiten:** Startseite `file:///usr/share/netsurf/pages/index.html`, Ressourcen unter `/usr/share/netsurf/res`.
- **Lizenz:** NetSurf steht unter GPL-2.0-only. Seit #821 nutzt `libcurl` mbedTLS (Apache-2.0 OR GPL-2.0-or-later, hier unter der GPL-Option) statt OpenSSL (Apache-2.0, mit GPL-2.0-only unverträglich); NetSurf wird mit `NETSURF_USE_OPENSSL := NO` gebaut und braucht zur Laufzeit nur `libcurl`, `musl`, `ca-certificates`. Der statisch eingebundene `libzehos.c` (GPL-2.0-or-later) ist damit unproblematisch. Rechtlich geprüft ist das nicht.
- **Nicht gebaut/geprüft:** PNG/JPEG/SVG bleiben aus wie bei Wasm.

## Gastprobe

`scripts/test-netsurf-native-guest.py` startet den Gast und prüft HTTP, Weiterleitung, HTTPS (Test-CA und selbstsigniert), Mixed Content, Maximieren (Seite bis an den Rand, Adresse und Zurück im maximierten Fenster, Wiederherstellen), Schließen über X und zwei Starts nacheinander. Mit `--wasm-package <ordner>` (Paketordner wie bei `scripts/test-netsurf-desktop.py`) installiert es zusätzlich die Wasm-Version derselben `id`, prüft, dass das Menü trotzdem die native startet, öffnet die Wasm-Version mit `run --pkg netsurf --wasm` und vergleicht die Startseiten: Anteil der Punkte im Seitenbereich, die nicht Hintergrund sind, höchstens 0,5 Prozentpunkte auseinander. Es braucht eine ISO mit Testschlüssel und einen `--build`-Ordner mit den Paketen netsurf, musl, libcurl und ca-certificates. Die Koordinaten (Adresszeile, X, Maximieren/Wiederherstellen, Zurück, Randpunkte) sind am echten Fenster bestätigt: N5-Z-Abnahme am 3. Dezember 2026, KVM smp1 und smp4 je 3/3, TCG smp1 1/1, mit Bildvergleich gegen die Wasm-Version (7,98 gegen 7,96 Prozent). HSTS prüft die Gastprobe nicht. Die „erscheint nicht“-Prüfungen (selbstsigniert, Mixed-CSS) sind Negativprüfungen und bestehen auch bei langsamem oder leerem Bild; aussagekräftig sind sie nur zusammen mit den Positivprüfungen derselben Läufe.
