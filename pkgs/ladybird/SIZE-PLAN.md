# WebContent unter 100 MiB mit JIT: Plan (Vorbereitung, nichts gebaut)

Ausgangswert (A3, senior25): WebContent mit JIT, gc-sections + strip-unneeded = 105.910.624 B (101,005 MiB), 1.053.024 B (ca. 1 %) über der Grenze.
Ohne JIT waren es 98,9 MiB (ABNAHME.md). Gebraucht werden also mindestens ca. 1,1 MiB, besser 3 MiB Reserve.

## Stellen
- `pkgs/ladybird/build-headless.sh`, Zeile `cmake --preset Distribution ...`: Flags kommen als `-DCMAKE_EXE_LINKER_FLAGS_RELEASE=...` und `-DCMAKE_CXX_FLAGS_RELEASE=...` (heute nur `--gc-sections`).
- `deploy/native-builder/zehos-x86_64-linux-musl.cmake`: `CMAKE_*_FLAGS_INIT`; Compilerflags für alles gehören nicht hierher, nur Linker/Sysroot.
- Pro Bibliothek (-Os nur LibJS/LibWeb): neuer Patch `pkgs/ladybird/patches/0009-size-optimize-libjs-libweb.patch` (Muster der Patches 0001-0008), setzt `target_compile_options(LibJS PRIVATE -Os)` bzw. LibWeb in deren `CMakeLists.txt`.
- Prüfung der Linkzeile: wie bei `--gc-sections` in `build-headless.sh` (`ninja -t commands WebContent | tail -n 1`) auf die neuen Flags prüfen.

## Schritte (Reihenfolge nach lead1, je ein Messwert)
1. **function-sections + ICF.** `-ffunction-sections -fdata-sections` in `CMAKE_CXX_FLAGS_RELEASE` (vorher mit `ninja -t commands` prüfen, ob Ladybird sie schon setzt; sonst greift gc-sections nur grob). ICF: GNU ld kennt `--icf` nicht. Optionen: gold (`-fuse-ld=gold -Wl,--icf=safe`; Alpine `binutils-gold`, im Builder-Image zu prüfen) oder lld (`--icf=all`, ungetestet mit Sysroot/musl). Zuerst `--icf=safe` (gold). Erwartung 1-3 % von .text (95 MiB), unbelegt; genügt womöglich schon. Vollbau nötig, da -ffunction-sections alle Objekte betrifft.
2. **-Os nur LibJS/LibWeb** (Patch 0009), falls 1. nicht reicht. Erwartung unbekannt, -Os kann Laufzeit der JS-Engine senken: danach `JITSAMPLE`/js-Probe und Hub-Zeichnung vergleichen.
3. **Rest nach Messung:** `-fno-unwind-tables`/eh_frame (7 MiB) nur wenn Ladybird ohne Ausnahmen läuft (nicht geprüft, wahrscheinlich nein); `--compress-debug-sections` ist unerheblich (Debug liegt außerhalb); LTO bleibt aus (RAM, Bauzeit).

## Messung und Abnahme
Je Schritt: Bau, `build-ladybird-test-repo.py --strip --debug-dir <dir>`, Größe und SHA von WebContent; Ziel < 104.857.600 B. Danach Gasttest wie A3 (js/Hub JITSAMPLE, Exit 0). Bauzeit ungemessen, Ganzbau erneut nötig (ca. 0,5-1 Tag Rechenzeit, Schätzung); inkrementell nur Schritt 2.

## Offen
Bauplatz erst nach senior25 A3. Ob Ladybird `-ffunction-sections` schon setzt und ob gold im Builder liegt, ist nicht geprüft (kein Ladybird-Quellbaum auf diesem Rechner).
