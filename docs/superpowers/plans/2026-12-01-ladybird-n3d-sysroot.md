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
`toybox` gibt es in Alpine 3.24 nicht; es wird aus der Quelle gebaut. Dessen Bauskripte brauchen `bash`
(`bash` 5.3.9-r1 im Image, gelangt nicht ins Sysroot).

## Builder-Image

`deploy/native-builder/Containerfile` baut einmal mit Netz das Image mit allen Werkzeugen. `build-native-package.py`
startet es danach netzlos, schreibgeschützt und unprivilegiert. Der lokale Digest des gebauten Images steht in jeder
`package.toml` der Sysroot-Pakete und gilt auch für N5-C (#773), damit OpenSSL und libcurl gegen dieselbe Toolchain bauen.
Ein Neubau des Images ergibt einen anderen Digest; die Rezepte wechseln dann gemeinsam.

## Entscheidungen (Senior; 1–4 bestätigt von agent-nweh-lead1, 1. Dezember 2026)

1. **Compiler ist GCC 15.2.0, Triple `x86_64-linux-musl`.** Der Schnitt nennt ein Clang/CMake-Ziel; freigegeben ist GCC.
   CMake bekommt eine Toolchain-Datei mit `--sysroot`, Cargo das Ziel `x86_64-unknown-linux-musl` mit `gcc` als Linker.
2. **`libcxx` ist die GCC-Laufzeit**: `libstdc++.so.6` und `libgcc_s.so.1` aus GCC 15.2.0, Header in `libcxx-dev`.
   LLVM-`libc++` würde eine zweite C++-ABI neben der N1-Probe (GCC) einführen. Paketname bleibt `libcxx` wie im Plan.
3. **`musl` und `libcxx` stammen aus dem Builder-Image** (Alpine-Binärstand, Herkunft über Image-Digest und apk-Version),
   nicht aus einem eigenen Quellbau. Damit lädt der Gast dieselbe `ld-musl-x86_64.so.1` wie die bisherigen N1/N2-Nachweise.
4. **`toybox` 0.8.15** wird im Rezept aus der Quelle gebaut (defconfig), dynamisch gegen `musl`.
5. **`libzehos`**: nur Header und eine dünne `libzehos.so` mit den Aufrufen, die N3-F für `/dev/zehos` braucht.
   Die Header-Schnittstelle wird vor dem Bau mit dem N3-F-Bearbeiter abgestimmt.

## Ablauf

Rezepte, Bauschnittstelle und Befehle: [deploy/native-builder/README.md](../../../deploy/native-builder/README.md).

1. Builder-Image bauen, Digest in alle `pkgs/*/package.toml` eintragen (Platzhalter aus Nullen bis dahin).
2. Rezepte `pkgs/musl`, `pkgs/musl-dev`, `pkgs/libcxx`, `pkgs/libcxx-dev`, `pkgs/toybox`, `pkgs/libzehos`, `pkgs/libzehos-dev`
   bauen (libzehos nach dem Vertrag im N5-Plan).
3. `scripts/assemble-sysroot.py` setzt das Sysroot aus den Bauausgaben zusammen (Dateien und Manifest-Links, kein Pfad
   doppelt). `deploy/native-builder/sysroot-check/check.sh` baut ein CMake- (C++23, Threads, Ausnahmen) und ein
   Cargo-Projekt (std, Threads, `catch_unwind`) unverändert dagegen, prüft die Linker-Eingaben per Map, startet beide
   über `ld-musl` des Sysroots und protokolliert `readelf`.
4. Gastlauf über den Paketbestand folgt mit N3-E; Geräteabnahme in N3-F.

## Stand 1. Dezember 2026

- Geprüft ohne Container (MSI): Manifeste aller fünf Rezepte mit `package2.Manifest` gegen die Dateien der
  Alpine-Pakete (musl 1, musl-dev 230, libcxx 2, libcxx-dev 834 Dateien; toybox mit Ersatzdatei), `assemble-sysroot.py`
  daraus; Sonames per `readelf -d`: `libc.musl-x86_64.so.1`, `libstdc++.so.6` (NEEDED libgcc_s.so.1), `libgcc_s.so.1`.
- toybox-Befehlsliste zuerst statisch aus der Quelle abgeleitet; der erste Containerbau (1.12., MSI) fand 7 Abweichungen (`:`, `getenforce`, `setenforce`, `sendevent`, `nbd_client`, `nbd_server` fehlen, `seq` kommt dazu). `commands.txt` und `[link]` folgen jetzt der gebauten Liste.
- Geprüft mit Podman 5.4.2 auf MSI (1.12.): Image gebaut (lokaler Digest `sha256:0911afe1…`), alle sieben Rezepte
  netzlos gebaut, Sysroot zusammengesetzt, `check.sh` bestanden (C++, Rust, C gegen `libzehos`). Der erste Lauf fand
  zwei Fehler in der Abnahme selbst: Startdateien (`Scrt1.o`, `crti.o`) kamen ohne `-B<sysroot>/usr/lib` aus dem Image,
  und `-DCMAKE_EXE_LINKER_FLAGS` ersetzte die `*_INIT`-Linkerflags der Toolchain-Datei. Beides behoben (Toolchain `-B`,
  Map über `CMAKE_EXE_LINKER_FLAGS_RELEASE`, Rust `-C link-arg=-B…`). `libzehos` baut reproduzierbar (zwei Bauten, gleiche Hashes).
- Image-Digest in `package.toml` bleibt Platzhalter: Er gilt nur für das lokal gebaute Image.

## Offen

- **`libzehos`, Annahmen über `/dev/zehos`, die der Vertrag offenlässt (N3-F muss sie so umsetzen oder der Vertrag ändert sich):**
  1. `zehos_open` öffnet mit `O_NONBLOCK`, damit `zehos_poll_event` vor `poll` am Gerät (N4) 0 liefern kann.
     `ZEHOS_IOC_PRESENT` muss trotzdem blockieren wie `present`.
  2. Nach dem Schließen liefert `read` 0 (Dateiende), sobald keine Ereignisse mehr warten, und `ZEHOS_IOC_PRESENT` `-EPIPE`.
     Daraus setzt die Bibliothek `zehos_should_exit`; `POLLHUP` wird zusätzlich ausgewertet, sobald `poll` am Gerät geht.
  3. Die Bibliothek schreibt das Bild dicht (`stride_px = width`) ab Versatz 0 in den memfd; die Palette liegt
     auf 4 Byte ausgerichtet direkt dahinter. Der memfd wächst mit größeren Bildern (Typ 10), er schrumpft nicht.
  4. Lizenz `GPL-3.0-or-later` wie das Repository; ob `libzehos` für Apps unter anderen Lizenzen eine freiere Lizenz bekommt, entscheidet Peter.
- `libc.a` und statische libstdc++-Archive sind absichtlich nicht im Sysroot; `linux-headers` ebenfalls nicht (bei Bedarf als eigenes `-dev`-Paket).
