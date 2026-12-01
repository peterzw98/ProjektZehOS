# N3-D · Sysroot

Block [#775](https://github.com/peterzw98/ProjektZehOS/issues/775), Branch `task/lb-n3-sysroot` ab `story/ladybird`.
Zuschnitt im [N3-Schnitt](2026-11-28-ladybird-n3-schnitt.md), Bauwerkzeug aus N3-C (`scripts/build-native-package.py`).
Stand 1. Dezember 2026, agent-peter-senior.

## Freigegebene Toolchain

Peter (Terminal, 1. Dezember 2026, weitergegeben von agent-nweh-lead1): Alpine 3.24.4 mit festem Digest,
GCC 15.2.0, Rust 1.98.0 musl. Keine Veröffentlichung, kein `master`.

Geprüft am 1. Dezember 2026 gegen Registry und Alpine-Spiegel (`dl-cdn.alpinelinux.org/alpine/v3.24`):

| Werkzeug | Stand | Herkunft |
| --- | --- | --- |
| Basis | `alpine:3.24.4@sha256:f59abe65…71bf` (Index), amd64 `sha256:0f49f331…f52b` | Docker Hub |
| C/C++ | `gcc`/`g++`/`libstdc++-dev` 15.2.0-r5, `binutils` 2.45.1-r1 | Alpine main |
| libc | `musl`/`musl-dev` 1.2.6-r3 | Alpine main |
| Bau | `cmake` 4.2.3-r0, `samurai` 1.2-r8 (Ninja), `make` 4.4.1-r4, `pkgconf` 2.5.1-r0 | Alpine main |
| Rust | 1.98.0, `rust-1.98.0-x86_64-unknown-linux-musl.tar.xz`, SHA-256 `6c4f5a01…4d44` | static.rust-lang.org |
| toybox | 0.8.15, `toybox-0.8.15.tar.gz`, SHA-256 `44e2bab4…375e` | landley.net |

Abweichung vom Spiegel: Alpine 3.24 liefert `rust` 1.96.1. Freigegeben ist 1.98.0; wie in der N1-Probe kommt Rust
deshalb aus dem offiziellen Dist-Archiv (dort per `rustup`, hier ohne `rustup` mit fester Prüfsumme).
`toybox` gibt es in Alpine 3.24 nicht; es wird aus der Quelle gebaut.

## Builder-Image

`deploy/native-builder/Containerfile` baut einmal mit Netz das Image mit allen Werkzeugen. `build-native-package.py`
startet es danach netzlos, schreibgeschützt und unprivilegiert. Der lokale Digest des gebauten Images steht in jeder
`package.toml` der Sysroot-Pakete und gilt auch für N5-C (#773), damit OpenSSL und libcurl gegen dieselbe Toolchain bauen.
Ein Neubau des Images ergibt einen anderen Digest; die Rezepte wechseln dann gemeinsam.

## Entscheidungen (Senior, zur Bestätigung durch den Lead)

1. **Compiler ist GCC 15.2.0, Triple `x86_64-linux-musl`.** Der Schnitt nennt ein Clang/CMake-Ziel; freigegeben ist GCC.
   CMake bekommt eine Toolchain-Datei mit `--sysroot`, Cargo das Ziel `x86_64-unknown-linux-musl` mit `gcc` als Linker.
2. **`libcxx` ist die GCC-Laufzeit**: `libstdc++.so.6` und `libgcc_s.so.1` aus GCC 15.2.0, Header in `libcxx-dev`.
   LLVM-`libc++` würde eine zweite C++-ABI neben der N1-Probe (GCC) einführen. Paketname bleibt `libcxx` wie im Plan.
3. **`musl` und `libcxx` stammen aus dem Builder-Image** (Alpine-Binärstand, Herkunft über Image-Digest und apk-Version),
   nicht aus einem eigenen Quellbau. Damit lädt der Gast dieselbe `ld-musl-x86_64.so.1` wie die bisherigen N1/N2-Nachweise.
4. **`toybox` 0.8.15** wird im Image aus der Quelle gebaut, dynamisch gegen `musl`.
5. **`libzehos`**: nur Header und eine dünne `libzehos.so` mit den Aufrufen, die N3-F für `/dev/zehos` braucht.
   Die Header-Schnittstelle wird vor dem Bau mit dem N3-F-Bearbeiter abgestimmt.

## Ablauf

1. Builder-Image bauen, Digest festhalten.
2. Rezepte `pkgs/musl`, `pkgs/libcxx`, `pkgs/toybox`, `pkgs/libzehos` mit `-dev`-Teilen.
3. Sysroot aus den gebauten Paketen zusammensetzen, Testprojekt CMake (C++) und Cargo unverändert dagegen bauen,
   effektive Linkziele mit `readelf -d` protokollieren.
4. Gastlauf über den Paketbestand folgt mit N3-E; Geräteabnahme in N3-F.

## Offen

- **Containerlaufzeit auf MSI fehlt:** Benutzer `peter` ist nicht in der Gruppe `docker`, Podman ist nicht installiert
  (`apt` Kandidat 5.4.2). `/etc/subuid` und unprivilegierte Namensräume sind vorhanden. Schritt 1–3 brauchen eines von
  beiden; das ist eine Rechte-/Installationsentscheidung eines Projektbenutzers.
