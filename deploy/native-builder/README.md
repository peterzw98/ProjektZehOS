# Builder-Image und Sysroot (N3-D)

Plan: [2026-12-01-ladybird-n3d-sysroot.md](../../docs/superpowers/plans/2026-12-01-ladybird-n3d-sysroot.md).
Alles hier ist lokal; signiert und veröffentlicht wird nichts.

## Bauschnittstelle

| Sprache | Compiler | Ziel | Einstellungen |
| --- | --- | --- | --- |
| C/C++ (CMake) | GCC 15.2.0 (`gcc`/`g++` im Image) | `x86_64-linux-musl` | `-DCMAKE_TOOLCHAIN_FILE=zehos-x86_64-linux-musl.cmake -DZEHOS_SYSROOT=<sysroot>` |
| Rust (Cargo) | Rust 1.98.0 (`/opt/rust`) | `x86_64-unknown-linux-musl` | `CARGO_TARGET_X86_64_UNKNOWN_LINUX_MUSL_LINKER=gcc`, `RUSTFLAGS="-C target-feature=-crt-static -C link-self-contained=no -C link-arg=--sysroot=<sysroot> -C link-arg=-B<sysroot>/usr/lib -C link-arg=-L<sysroot>/usr/lib"` |

Programme linken dynamisch gegen `/lib/ld-musl-x86_64.so.1` (Paket `musl`), C++ zusätzlich gegen `libstdc++.so.6`
und `libgcc_s.so.1` (Paket `libcxx`); Rust ohne `crt-static` braucht ebenfalls `libgcc_s.so.1` (Unwinding).
Ohne `-crt-static` würde Cargo statisch mit Rusts eigener musl-Kopie linken, also nicht gegen das Sysroot.

Das Alpine-GCC im Image ist ohne `--with-sysroot` gebaut. `--sysroot` verschiebt deshalb nur `/usr/include`, nicht die
libstdc++-Header und nicht die compilerrelativen Bibliothekspfade. Die Toolchain-Datei setzt beides ausdrücklich
auf das Sysroot; `crtbegin*.o` und `libgcc.a` kommen weiter aus GCCs eigenem Verzeichnis (Teil des Compilers).
Startdateien (`Scrt1.o`, `crti.o`) findet GCC nur über `-B<sysroot>/usr/lib` im Sysroot, sonst nimmt es die des Images.
Die Linkerflags der Toolchain-Datei sind `*_INIT`-Werte: Ein eigenes `-DCMAKE_EXE_LINKER_FLAGS=…` ersetzt sie;
zusätzliche Linkeroptionen deshalb über `CMAKE_EXE_LINKER_FLAGS_<CONFIG>` oder `target_link_options`.

## Pakete

| Paket | Inhalt | Herkunft |
| --- | --- | --- |
| `musl` 1.2.6-r3 | `lib/ld-musl-x86_64.so.1`, Link `libc.musl-x86_64.so.1` | apk `musl` im Image |
| `musl-dev` 1.2.6-r3 | Header, `crt*.o`, leere Stub-Archive, Link `usr/lib/libc.so`; ohne `libc.a` | apk `musl-dev` |
| `libcxx` 15.2.0-r5 | `libstdc++.so.6.0.34` (+ Link `.so.6`), `libgcc_s.so.1` | apk `libstdc++`, `libgcc` |
| `libcxx-dev` 15.2.0-r5 | `usr/include/c++/15.2.0`, Links `libstdc++.so`, `libgcc_s.so`; ohne statische Archive | apk `libstdc++-dev` |
| `toybox` 0.8.15-r1 | `usr/bin/toybox` (defconfig, dynamisch), 239 Links aus `commands.txt` | Quelle landley.net |
| `libzehos` 1.0.0-r1 | `usr/lib/libzehos.so.1` (nur die sieben `zehos_*`-Funktionen exportiert) | eigene Quelle `pkgs/libzehos/libzehos.c` |
| `libzehos-dev` 1.0.0-r1 | `usr/include/zehos/zehos.h`, `libzehos.a` (PIC), Link `libzehos.so` | dieselbe Quelle |
| `sdl3` 3.4.22-r2 | `usr/lib/libSDL3.so.0.4.22` (+ Link `.so.0`); Video `zehos` (Patch, dynamisch gegen `libzehos.so.1`), `dummy`/`offscreen`, Audio über OSS (`/dev/dsp`) oder Dummy, ohne GPU, OpenGL, Vulkan, X11, Wayland | Quelle libsdl.org (`release-3.4.22`), `patches/` |
| `sdl3-dev` 3.4.22-r2 | `usr/include/SDL3`, CMake-Config, `sdl3.pc`, `libSDL3.a` (statisch zusätzlich `-lzehos`), Link `libSDL3.so` | dieselbe Quelle |
| `sdl2-compat` 2.32.74-r1 | `usr/lib/libSDL2-2.0.so.0.3200.74` (+ Link `.so.0`); lädt `libSDL3.so.0` per `dlopen`, `depends` auf `sdl3` | Quelle libsdl.org (`release-2.32.74`), SDL3-Header aus dem sdl3-Tarball |
| `sdl2-compat-dev` 2.32.74-r1 | `usr/include/SDL2`, `sdl2-config`, CMake-Config, `sdl2.pc`, `libSDL2main.a`, Links `libSDL2.so`, `libSDL2-2.0.so` | dieselbe Quelle |

`zehos.h` und `libzehos.c` liegen in beiden Rezepten (ein Rezept sieht nur sich selbst);
`scripts/tests/test_libzehos.py` prüft Gleichheit und die Bibliothek gegen ein nachgebildetes `/dev/zehos` auf dem Host.
Vertrag: [N5-Plan, Abschnitt „Vertrag libzehos“](../../docs/superpowers/plans/2026-12-01-ladybird-n5-plan.md).

`sdl3` und `sdl3-dev` bauen mit demselben `build.sh` (Prüfung `scripts/tests/test_sdl3_pkg.py`) und werden zusammen
freigegeben; die CMake-Config und der Linkername zeigen auf den SONAME-Link `libSDL3.so.0`, damit `sdl3-dev` auch mit einem neueren `sdl3` gültig bleibt. Plan:
[SDL3-Plan, SDL-0](../../docs/superpowers/plans/2026-12-02-sdl3-plan.md). Gastprobe: `scripts/test-sdl3-native-guest.py --iso <iso>
--key <private.pem> --out <out mit musl, musl-dev, libzehos, libzehos-dev, sdl3, sdl3-dev> --image <name@sha256:…> [--runtime docker] --accel kvm`
baut ein Testprogramm per `find_package(SDL3)` gegen das Sysroot und prüft im Gast `SDL_Init(SDL_INIT_VIDEO)` mit dem Treiber `dummy`.
`scripts/test-sdl3-video-guest.py` (gleiche Argumente) prüft den Treiber `zehos` (SDL-1): Programm aus dem Startmenü, Farbe im
Bildschirmfoto, Schließen über X mit Exit 0 innerhalb 1 s, Wiederstart; in der Textshell scheitert `zehos_open` erwartungsgemäß mit `ENODEV`.
Der Treiber liegt als `pkgs/sdl3/patches/0001-video-zehos.patch` (gleich in `pkgs/sdl3-dev`); `build.sh` baut `libzehos.so.1` aus den
Kopien `zehos.h`/`libzehos.c` im Rezept nur zum Linken. `0002-zehos-events.patch` (SDL-2) bildet die Ereignisse von `/dev/zehos` ab:
Tasten über eine Scancode-Tabelle, Text, Maus, Rad, relativer Modus über `zehos_pointer_capture`, Fenstergröße. Ohne E0-Merkmal im
Tastencode meldet der Treiber Pfeile und Navigation statt Ziffernblock-Ziffern (die kommen als Text). Keycodes folgen der fest
eingebauten deutschen Belegung des Kernels (Z/Y getauscht, Umlaute, ß); der Tastaturfokus folgt dem Fenster, das Tasten oder einen Klick bekommt. AltGr ist wie unter X11 `SDLK_MODE`.
Bekannte Grenze (Kernelblock SDL-K): `zehos_present` wartet, solange ein Fenster nicht aktiv ist; ein Programm mit einem Thread, das
ein hinteres Fenster neu zeichnet, hält dort an, bis dieses Fenster aktiviert wird. `scripts/test-sdl3-events-guest.py`
(gleiche Argumente) löst die Eingaben per QMP aus und verlangt genau die erwartete Ereignisfolge.

Der Bau prüft `SDL_AUDIO_DRIVER_OSS` im erzeugten `SDL_build_config.h` (`sys/soundcard.h` aus `musl-dev`) und nur musl und
`libzehos` als ELF-Abhängigkeiten. `SDL_DISKAUDIO` ist abgeschaltet. Das Beispiel `ton` spielt bei Leertaste 0,5 s mit
523 Hz. Ohne Audiogerät startet das Fenster und gibt die Meldung von `SDL_GetError` auf stdout aus.

`sdl2-compat` und `sdl2-compat-dev` (SDL-3) bauen ebenfalls aus einem `build.sh` (Prüfung `scripts/tests/test_sdl2_compat_pkg.py`) und
werden gemeinsam freigegeben. `libSDL2-2.0.so.0` hat nur musl als `NEEDED`; `libSDL3.so.0` lädt sdl2-compat zur Laufzeit mit
`dlopen("libSDL3.so.0")`. Ohne Schrägstrich sucht musl `LD_LIBRARY_PATH`, `/etc/ld-musl-x86_64.path`, dann `/lib:/usr/local/lib:/usr/lib`; ein
eigener Pfad ist nicht nötig (im Gast bestätigt, `libSDL3.so.0` kommt aus `/usr/lib`). `ld-musl --list` zeigt `libSDL3` deshalb nicht, das
Probeprogramm listet die geladenen Objekte selbst. Gastprobe: `scripts/test-sdl2compat-native-guest.py` (Aufruf wie bei sdl3, `--out` mit
zusätzlich sdl2-compat und sdl2-compat-dev).

Jedes Rezept prüft die apk-Version im Image und bricht bei Abweichung ab. Das toybox-Rezept vergleicht die
gebauten Befehle mit `pkgs/toybox/commands.txt`; weicht die Liste ab, werden Datei und `[link]` gemeinsam nachgezogen.

Lizenztexte liegen in jedem Fremdpaket unter `usr/share/licenses/<id>/` und kommen aus der Originalquelle mit fester
Prüfsumme (Alpine liefert sie nicht mit): musl `COPYRIGHT` aus `musl-1.2.6.tar.gz`, libcxx und libcxx-dev `COPYING3` und
`COPYING.RUNTIME` aus `gcc-15.2.0.tar.xz` (je etwa 100 MB Download pro Bau), toybox `LICENSE` aus dem toybox-Archiv.
Die Prüfsummen wurden einmal gegen die Signaturen der Projekte geprüft (Schlüssel im Kommentar der `package.toml`).

`assemble-sysroot.py` prüft jede Bauausgabe wie ein Paket (`package2.Manifest`: Pfade nur unter `usr/`, `lib/`, `etc/`,
keine `..`, nur reguläre Dateien, kein Symlink in `files/`), paketübergreifend wie im Gast (kein Pfad doppelt, keine Datei
unter einem fremden Link), und verlangt, dass jedes Linkziel im fertigen Sysroot existiert. Das Sysroot entsteht in einem
Nachbarordner und wird erst am Ende umbenannt. `build-native-package.py` lehnt den Platzhalter-Digest aus Nullen mit
einer eigenen Meldung ab.

## Ablauf (Linux oder WSL, Podman oder Docker)

In der CI erledigt `scripts/build-native-ci.sh <rechner|netsurf> <ordner>` die Schritte 1 bis 3 für ein Paket mit Podman
(Workflow „Native packages“, nur bei Änderungen an Paketen oder Builder und nachts). Den Digest des im Lauf gebauten Images
trägt es nur in eine Rezeptkopie ein; die eingecheckten Rezepte bleiben unverändert.

```sh
# 1. Image bauen (einziger Schritt mit Netz) und Referenz mit Digest bestimmen.
podman build -t localhost/zehos-native-builder deploy/native-builder
podman image inspect --format '{{.Digest}}' localhost/zehos-native-builder
# 2. Digest in alle Rezepte eintragen (ersetzt den Platzhalter aus Nullen).
sed -i 's/@sha256:0\{64\}/@sha256:<digest>/' pkgs/{musl,musl-dev,libcxx,libcxx-dev,toybox,libzehos,libzehos-dev,sdl3,sdl3-dev,sdl2-compat,sdl2-compat-dev}/package.toml
# 3. Pakete bauen (netzlos), Sysroot zusammensetzen.
for p in musl musl-dev libcxx libcxx-dev toybox libzehos libzehos-dev sdl3 sdl3-dev sdl2-compat sdl2-compat-dev; do python3 scripts/build-native-package.py pkgs/$p -o out/$p; done
python3 scripts/assemble-sysroot.py -o out/sysroot out/musl out/musl-dev out/libcxx out/libcxx-dev out/toybox \
  out/libzehos out/libzehos-dev out/sdl3 out/sdl3-dev out/sdl2-compat out/sdl2-compat-dev
# 4. Abnahme: CMake- und Cargo-Projekt unverändert gegen das Sysroot bauen, Protokoll in out/check/protokoll.txt.
mkdir out/check
podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
  --tmpfs /tmp:rw,exec --volume "$PWD/out/sysroot:/sysroot:ro" --volume "$PWD/deploy/native-builder:/check:ro" \
  --volume "$PWD/out/check:/out:rw" --entrypoint /bin/sh localhost/zehos-native-builder@sha256:<digest> \
  /check/sysroot-check/check.sh
```

Mit Docker entfällt `--userns=keep-id`. Ob `--pull=never` mit `name@sha256:<digest>` ein nur lokal gebautes Image
findet, hängt von der Laufzeit ab (Podman ja; Docker nur mit containerd-Image-Speicher). Sonst das Image einmal in eine
lokale Registry legen und deren Referenz eintragen.

`check.sh` prüft per Linker-Map, dass jede Eingabe aus dem Sysroot, aus GCCs Verzeichnis, der Rust-Toolchain oder dem
Bauordner kommt, startet beide Programme über `ld-musl` des Sysroots mit dessen Bibliotheken und protokolliert
Werkzeugversionen, Prüfsummen, Interpreter und `NEEDED` (`readelf`).
