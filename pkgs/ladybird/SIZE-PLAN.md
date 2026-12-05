# WebContent unter 100 MiB mit JIT: Plan (Messbau durch senior25; Rezeptintegration ungebaut, Trockenlauf)

Ausgangswert (A3, senior25): WebContent mit JIT, gc-sections + strip-unneeded = 105.910.624 B (101,005 MiB), 1.053.024 B (ca. 1 %) über der Grenze.
Ohne JIT waren es 98,9 MiB (ABNAHME.md). Gebraucht werden also mindestens ca. 1,1 MiB, besser 3 MiB Reserve.

## Stellen
- `pkgs/ladybird/build-headless.sh`, Zeile `cmake --preset Distribution ...`: Flags kommen als `-DCMAKE_EXE_LINKER_FLAGS_RELEASE=...` und `-DCMAKE_CXX_FLAGS_RELEASE=...` (heute nur `--gc-sections`).
- `deploy/native-builder/zehos-x86_64-linux-musl.cmake`: `CMAKE_*_FLAGS_INIT`; Compilerflags für alles gehören nicht hierher, nur Linker/Sysroot.
- Pro Bibliothek (-Os nur LibJS/LibWeb): neuer Patch `pkgs/ladybird/patches/0010-size-optimize-libjs-libweb.patch` (Muster der Patches 0001-0008), setzt `target_compile_options(LibJS PRIVATE -Os)` bzw. LibWeb in deren `CMakeLists.txt`.
- Prüfung der Linkzeile: wie bei `--gc-sections` in `build-headless.sh` (`ninja -t commands WebContent | tail -n 1`) auf die neuen Flags prüfen.

## Schritte (Reihenfolge nach lead1, je ein Messwert)
1. **function-sections + ICF.** `-ffunction-sections -fdata-sections` in `CMAKE_CXX_FLAGS_RELEASE` (vorher mit `ninja -t commands` prüfen, ob Ladybird sie schon setzt; sonst greift gc-sections nur grob). ICF: GNU ld kennt `--icf` nicht. Optionen: gold (`-fuse-ld=gold -Wl,--icf=safe`; Alpine `binutils-gold`, im Builder-Image zu prüfen) oder lld (`--icf=all`, ungetestet mit Sysroot/musl). Zuerst `--icf=safe` (gold). Erwartung 1-3 % von .text (95 MiB), unbelegt; genügt womöglich schon. Vollbau nötig, da -ffunction-sections alle Objekte betrifft.
2. **-Os nur LibJS/LibWeb** (Patch 0010; 0009 ist der pkey-Patch), falls 1. nicht reicht. Erwartung unbekannt, -Os kann Laufzeit der JS-Engine senken: danach `JITSAMPLE`/js-Probe und Hub-Zeichnung vergleichen.
3. **Rest nach Messung:** `-fno-unwind-tables`/eh_frame (7 MiB) nur wenn Ladybird ohne Ausnahmen läuft (nicht geprüft, wahrscheinlich nein); `--compress-debug-sections` ist unerheblich (Debug liegt außerhalb); LTO bleibt aus (RAM, Bauzeit).

## Messung und Abnahme
Je Schritt: Bau, `build-ladybird-test-repo.py --strip --debug-dir <dir>`, Größe und SHA von WebContent; Ziel < 104.857.600 B. Danach Gasttest wie A3 (js/Hub JITSAMPLE, Exit 0). Bauzeit ungemessen, Ganzbau erneut nötig (ca. 0,5-1 Tag Rechenzeit, Schätzung); inkrementell nur Schritt 2.

## Offen
Bauplatz erst nach senior25 A3. Ob Ladybird `-ffunction-sections` schon setzt und ob gold im Builder liegt, ist nicht geprüft (kein Ladybird-Quellbaum auf diesem Rechner).

## Rezeptänderungen Stufe 1 (für den Bauenden; belegt: gold im Builder nachinstallierbar, sonst nur gelesen)
Geprüft (Alpine 3.24.4, podman, 3.12.): Im Image `zehos-native-builder` gibt es nur `ld.bfd` (binutils 2.45.1-r1), weder gold noch lld.
`apk add binutils-gold=2.45.1-r1` liefert `ld.gold` (GNU gold 1.16), passend zu binutils. lld ist nur als `lld22` (hängt an libLLVM, groß): nicht nehmen, gold genügt.

1. `pkgs/ladybird/Containerfile`: in der `apk add`-Liste `binutils-gold=2.45.1-r1` ergänzen (alphabetisch vor `bison`). Image neu bauen (nur diese Schicht ändert sich).
2. `pkgs/ladybird/build-headless.sh`, `cmake --preset Distribution`-Aufruf:
   - `-DCMAKE_EXE_LINKER_FLAGS_RELEASE="-fuse-ld=gold -Wl,--gc-sections -Wl,--icf=safe"` (ersetzt die heutige Zeile 41). Die Toolchain-Datei braucht keine Änderung: `-B<sysroot>/usr/lib` bleibt aus `CMAKE_EXE_LINKER_FLAGS_INIT`.
   - `-DCMAKE_C_FLAGS_RELEASE="<Standard> -ffunction-sections -fdata-sections"` und dasselbe für `CMAKE_CXX_FLAGS_RELEASE`. ACHTUNG: Wer `_RELEASE` setzt, ERSETZT den Standardwert (`-O3 -DNDEBUG`
     bei CMake). Vorher im bestehenden Bau mit `ninja -C <build> -t commands LibJS/...` (eine Compilezeile) die heutigen Optimierungsflags lesen und hier wörtlich vorneanstellen,
     sonst baut man unbeabsichtigt ohne -O und ohne NDEBUG. Nicht `CMAKE_CXX_FLAGS` setzen (ersetzt `CMAKE_CXX_FLAGS_INIT` der Toolchain: -nostdinc++ ginge verloren).
   - Prüfung nach dem Configure, analog zu Zeile 55: WebContent-Linkzeile (`ninja -t commands WebContent | tail -n 1`) muss `-fuse-ld=gold` und `--icf=safe` enthalten; eine Compilezeile `-ffunction-sections`.
3. Nur-Link-Variante zum Vorab-Test (kein Vollbau): ICF/gold allein auf bestehenden Objekten; `--icf=safe` ohne function-sections wirkt aber nur auf ganze Objekt-Sektionen, Gewinn also klein. Der volle Wert braucht den Vollbau (8 min mit Cache laut senior25, wenn Objekte neu übersetzt werden eher länger).
4. Falls gold den Link verweigert (Fehler bei Linker-Skripten/TLS/`--icf` mit musl): Rückfall `--icf=none` und nur function-sections; Gewinn dann aus gc-sections allein. Meldung an mich/lead1 mit Fehlertext.
5. vcpkg-Bibliotheken (Skia, ICU, ...) werden mit dem vcpkg-Triplet gebaut, nicht mit diesen Flags: sie haben ggf. keine eigenen function-sections. Wirkt auf den Gewinn, nicht auf Richtigkeit.
6. Messung: wie oben; zusätzlich `readelf -S WebContent | grep -c '\.text\.'` vorher/nachher (ungestrippt) als Beleg, dass function-sections greift.

## Ergebnis Stufe 1 (senior25, A3, `106eebd1`)
Gold (`binutils-gold=2.45.1-r1`) mit `--icf=safe`, `--gc-sections`, `-O3 -DNDEBUG -ffunction-sections -fdata-sections` (C und C++), `--strip-unneeded` plus Debuglink:
WebContent mit JIT **104.665.648 B**, 191.952 B unter 100 MiB, SHA-256 `6f6c33bc190f3f9ec1329985686eedf8a94518cef17b85fabfb049f0ff3b80d4`. Ohne Sections vorab 109.875.656 B. Stufe 2 (-Os) ist damit nicht nötig.

**RELR:** Gold kennt `-z pack-relative-relocs` nicht. Ladybirds `compile_options.cmake` setzt es über `LAGOM_LIBC_SUPPORTS_PACKED_RELATIVE_RELOCS`. Der Messbau setzte den Cachewert des Linkerchecks auf nicht unterstützt; `build-headless.sh` setzt stattdessen `-DLAGOM_LIBC_SUPPORTS_PACKED_RELATIVE_RELOCS=OFF` (gleiche Wirkung: RELR aus). Mit gleichem Ergebnis nicht gebaut: die Integration ist ein Trockenlauf, die Bytezahl gilt für den Messbau von senior25.
Rezept im Zweig: Containerfile `binutils-gold`, Release-Flags und Linkflags in `build-headless.sh` samt Prüfung von Linkzeile (Gold, `--icf=safe`) und Compilezeile (`-ffunction-sections`).
