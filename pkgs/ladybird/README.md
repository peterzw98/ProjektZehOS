# Ladybird ohne Qt für ZehOS vorbereiten

Geprüft sind die Patch-Reihe, die Offline-Auflösung der Rust-Abhängigkeiten, der vcpkg-Bestand und die Qt-freie CMake-Konfiguration. Der Vollbau und das erzeugte Paket sind offen.

## Quelle und Patches

Ladybird `6fba5b78a1043fe93b3451204e04dcc0e3bd983a` stammt aus dem [Quellarchiv des Upstreams](https://codeload.github.com/LadybirdBrowser/ladybird/tar.gz/6fba5b78a1043fe93b3451204e04dcc0e3bd983a).

```text
SHA-256  28adad1c17dc31c0d1b7f6e95dc86e572c8863238a26f47823269498a688e4f5
```

`ENABLE_GUI_TARGETS=OFF` lässt `Services` und Teile der Browserbibliotheken aus. Der neue Schalter `ENABLE_QT_FRONTEND=OFF` lässt bei `ENABLE_GUI_TARGETS=ON` nur die Qt-Suche und das UI-Frontend aus. Der Hub und seine Dienste bleiben in der Zielmenge. Patch 0006 lässt für curl die vcpkg-Features `openssl` und `websockets` stehen. Brotli, HTTP/2, HTTP/3 und zstd sind für die gemeinsame N5-C-Laufzeit vorerst deaktiviert. Patch 0007 bindet `CURL::libcurl` an die N5-C-Bibliothek, sobald `ZEHOS_SYSROOT` gesetzt ist. Die CMake-Suchparameter allein hatten den vcpkg-Config-Import nicht überstimmt.

Die ersten vier musl-Patches stammen aus `task/ladybird-n1d2-alles` bei `99fb75b7` und umfassen 87 geänderte Zeilen. Der Qt-Patch fügt fünf Zeilen hinzu und entfernt zwei. Der curl-Feature-Patch fügt eine Zeile hinzu und entfernt fünf. Der Sysroot-Import für curl fügt 14 Zeilen hinzu und entfernt eine.

```sh
recipe="$PWD/pkgs/ladybird"
git -C "$src" apply --check "$recipe"/patches/*.patch
git -C "$src" apply "$recipe"/patches/*.patch
```

## Cargo-Quellen für den netzlosen Bau

Die Lockdatei im Hauptverzeichnis enthält 423 Registry-Pakete mit Prüfsumme und 32 lokale Einträge. Die zweite Lockdatei gehört zu Flap. Das Skript vendort beide mit `--locked` und prüft beide Metadatensätze mit leerem Cargo-Cache und `--offline`. Erzeuge das Archiv unter Linux oder WSL mit GNU tar und GNU Coreutils. Im Alpine-Builder wird es nur entpackt und verwendet.

```sh
bash pkgs/ladybird/prepare-cargo-vendor.sh "$src" "$work/cargo-vendor.tar.gz"
```

Mit Cargo 1.96.1 waren zwei Archive aus dem gefüllten lokalen Cache bytegleich. SHA-256 `72c04cc0d742a039c921bc4adcc7f50b21b2fdd12d21355fc508851387d5a149`. Cargo 1.98.0 aus dem N3-D-Container hat beide Lockdateien aus dem entpackten Archiv ohne Netzwerk und ohne vorgefüllten Registry-Cache aufgelöst. Nach dem Entpacken liegen `.cargo/config.toml` und `vendor/` nebeneinander. Cargo bestimmt den Vendor-Pfad relativ zum Elternordner von `.cargo`. [Cargo-Dokumentation](https://doc.rust-lang.org/cargo/reference/config.html#config-relative-paths)

## CMake-Rezept für den späteren Vollbau

Vor der Konfiguration werden der N3-D-Sysroot mit den N5-C-Bibliotheken, das Cargo-Archiv und der vcpkg-Bestand für `x64-linux` bereitgestellt. Der Bausysroot braucht außerdem die Linux-UAPI-Header `linux`, `asm` und `asm-generic` aus `linux-headers=7.0.0-r1` des N3-D-Builders. Ladybirds Bootstrap verwendet den vcpkg-Baseline-Commit `8f363bdc11359ede4bc51e5eb32a2617538049c8`. Mit `Meta/ladybird.py deps --fetch` lassen sich die Quellen vorab beziehen. Der Lauf ohne `--fetch` stellte aus dem vorbereiteten Cache 71 Abhängigkeiten ohne Netzwerk bereit.

Der HSTS-Datensatz von Chromium `9b11d8e5ba397c2b843defa634210e8baabfc925` gehört nach `$cache/HSTSPreload/transport_security_state_static.json`. SHA-256 nach Base64-Dekodierung `fafed0c6c578cd51575a9808137db1268b44c55b31b41dd5a1ff1d5b8e475018`. Ladybirds HSTS-Generator erzeugte aus dieser Datei Header und Implementierung. [Chromium-Datensatz](https://chromium.googlesource.com/chromium/src/+/9b11d8e5ba397c2b843defa634210e8baabfc925/net/http/transport_security_state_static.json?format=TEXT)

```sh
export LADYBIRD_SOURCE_DIR="$src" LADYBIRD_MAIN_SOURCE_DIR="$src" VCPKG_ROOT="$vcpkg"
mkdir -p "$work/vendor-bundle"
tar -xzf "$work/cargo-vendor.tar.gz" -C "$work/vendor-bundle"
export CARGO_HOME="$work/vendor-bundle/.cargo" CARGO_NET_OFFLINE=true VCPKG_FORCE_SYSTEM_BINARIES=1

cmake --preset Distribution -S "$src" -B "$build" \
    -DVCPKG_MANIFEST_INSTALL=OFF -DVCPKG_TARGET_TRIPLET=x64-linux -DVCPKG_HOST_TRIPLET=x64-linux \
    -DVCPKG_INSTALLED_DIR="$vcpkg_installed" \
    -DVCPKG_CHAINLOAD_TOOLCHAIN_FILE="$n3d/deploy/native-builder/zehos-x86_64-linux-musl.cmake" \
    -DZEHOS_SYSROOT="$sysroot" -DLADYBIRD_CACHE_DIR="$cache" -DENABLE_NETWORK_DOWNLOADS=OFF \
    -DENABLE_GUI_TARGETS=ON -DENABLE_QT_FRONTEND=OFF -DENABLE_JS_JIT=OFF -DBUILD_TESTING=OFF \
    -DLADYBIRD_ENABLE_CCACHE=OFF -DLADYBIRD_ENABLE_LTO=OFF -DLADYBIRD_GENERATE_SYMBOL_FILES=OFF \
    -DLADYBIRD_ENABLE_CPPTRACE=OFF -DENABLE_INSTALL_FREEDESKTOP_FILES=OFF \
    -DBUILD_SHARED_LIBS=OFF -DCMAKE_SKIP_RPATH=ON \
    -DOPENSSL_SSL_LIBRARY:FILEPATH="$sysroot/usr/lib/libssl.so.3" \
    -DOPENSSL_CRYPTO_LIBRARY:FILEPATH="$sysroot/usr/lib/libcrypto.so.3" \
    -DOPENSSL_INCLUDE_DIR:PATH="$sysroot/usr/include"
```

Der erzeugte Ninja-Linkgraph für den RequestServer enthält `libcurl.so.4` aus dem N5-C-Sysroot. Der OpenSSL-Cache zeigt auf `libcrypto.so.3` und `libssl.so.3` aus demselben Sysroot. Die ELF-Abnahme prüft diese Bibliotheken nach dem Vollbau und sucht nach Qt-Bibliotheken. Der vcpkg-Curl-Overlay enthält zwei lokale Änderungen am Connection-Polling, die N5-C nicht übernimmt. Gleichzeitige Requests und Wiederverwendung einer Verbindung sind deshalb Teil der Netzabnahme in N6-F.

Für den Vollbau werden die Hub-Dienste und `js` als Ziele gewählt. Der Build deaktiviert `cpptrace`, damit LibGC libdwarf unter LGPL nicht statisch einbindet. LibGC verwendet den Upstream-Fallback für Stacktraces. Der Dateibaum für N6-B beginnt unter `/usr/lib/ladybird/` und enthält die erforderlichen Programme, Ressourcen und Lizenztexte. Die vollständige Lizenzliste, die generierten ELF-Dateien und die Größenprüfung des Paketformats bleiben Abnahmepunkte.
