# N5-C2: libcurl mit mbedTLS statt OpenSSL (Block #821)

Stand: umgesetzt mit **mbedTLS 3.6.8 (LTS), statisch in libcurl.so**; 4.1.2 und ein eigenes Paket `pkgs/mbedtls` wurden verworfen (Abschnitt „Vorschlag“ ist der ursprüngliche Entwurf). Branch `task/lb-n5-curl-mbedtls` ab `origin/story/ladybird`.

## Grund
NetSurf ist GPL-2.0-only. libcurl mit OpenSSL (Apache-2.0 ab 3.0) lässt sich damit nicht als Gesamtwerk verteilen (Apache-2.0 ist mit GPL-2.0 unverträglich). mbedTLS steht unter `Apache-2.0 OR GPL-2.0-or-later`; die GPL-2.0-Option ist verträglich.

## Befund im Bestand
- `pkgs/libcurl/build.sh` und `pkgs/netsurf/build.sh` bauen curl 8.23.0 je mit `--with-openssl` gegen entpackte Alpine-APKs; `pkgs/netsurf/manifest.toml` und `pkgs/libcurl/manifest.toml` hängen von `openssl>=3.5.9-r2` ab; `check-headless.sh` und `build-headless.sh` (Ladybird) erwarten `libssl.so.3`/`libcrypto.so.3`.
- Ladybird-Patch 0006 setzt das vcpkg-Feature `openssl`; Patch 0007 bindet `libcurl.so.4`.
- NetSurf: `NETSURF_USE_OPENSSL := YES` (`Makefile.config`), `build.sh` prüft NEEDED = musl, libcrypto, libcurl, libssl.
- Alpine 3.24 liefert `mbedtls 4.1.2-r0`; Upstream hat 4.3.0, 4.2.0, 4.1.2 und LTS 3.6.8. curl 8.23 unterstützt mbedTLS 3.x und 4.x.

## Vorschlag
1. **Neues Paket `pkgs/mbedtls`** (Quelle: Tarball von Mbed-TLS/mbedtls mit festem SHA-256, Version 4.1.2, damit gleiche Linie wie Alpine 3.24; Alternative LTS 3.6.8, falls 4.x im curl-Bau Probleme macht). Gebaut mit dem vorhandenen Builder (CMake, gemeinsame Bibliotheken, ohne Programme und Tests). Lizenztexte ins Paket, Lizenzoption GPL-2.0-or-later im Manifest benannt.
   Alternative: mbedTLS **statisch in libcurl.so** (kein zusätzliches Laufzeitpaket, `libcurl` hängt nur von `musl`/`ca-certificates` ab). Empfehlung: statisch, weil dann nur ein Paket sich ändert und die Abhängigkeitskette kürzer wird. Gegenargument: ein zweiter Verbraucher von mbedTLS müsste es erneut einbinden. Entscheidung bei lead1.
2. **`pkgs/libcurl`**: `--with-mbedtls`, `--without-openssl`; `depends` ohne `openssl`; Release erhöhen (`8.23.0-r2`); Test: `readelf -d` zeigt keine `libssl`/`libcrypto`-Abhängigkeit.
3. **`pkgs/netsurf`**: curl-Teilbau analog; `NETSURF_USE_OPENSSL := NO` (NetSurfs curl-Fetcher nutzt `CURLOPT_SSL_CTX_FUNCTION` nur unter `WITH_OPENSSL`; Zertifikatsfehlerdialog ist danach zu prüfen); NEEDED-Prüfung anpassen; `depends` ohne `openssl`.
4. **Ladybird**: Patch 0006 auf Feature `mbedtls` umstellen; `build-headless.sh`, `check-headless.sh`, `build-ladybird-test-repo.py`, `test-ladybird-package-guest.py` ohne `libssl`/`libcrypto` für RequestServer.
5. **Builder-Image**: voraussichtlich kein Zusatz (cmake, make, python3 prüfen); falls doch, feste Versionen laut DELEGATION.md.
6. **Tests**: zwei netzlose Bauten bytegleich; `scripts/test-netsurf-native-guest.py` (HTTPS gegen Test-CA, falsche CA schlägt fehl) im Gast mit KVM; Hosttests `scripts/tests/test_netsurf_pkg.py`.

## Offene Fragen an lead1
- **Ladybird selbst** nutzt `OPENSSL_SSL_LIBRARY` (build-headless.sh Zeile 42): Falls Ladybird-Code (nicht nur curl) OpenSSL linkt, bleibt das Gesamtwerk Ladybird+OpenSSL unter dem gleichen Lizenzproblem. Ist das im Umfang von #821 oder separat? Das `openssl`-Paket bliebe dann für Ladybird bestehen.
- Statisch oder als eigenes Paket (Punkt 1)?
- mbedTLS 4.1.2 oder LTS 3.6.8?
