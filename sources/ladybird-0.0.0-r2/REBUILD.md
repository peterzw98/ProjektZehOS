# Ladybird 0.0.0-r2 mit geaenderter LGPL-Bibliothek neu bauen

Ladybird 0.0.0-r2 bindet FFmpeg n9.0.2 (LGPL-2.1-or-later), libidn2 2.3.7 und libunistring 1.2 (LGPL-3.0-or-later)
statisch ein. Dieser Ordner enthaelt alles, um die Programme mit einer eigenen Fassung dieser Bibliotheken neu zu bauen
und zu linken: die Quellen in `lgpl/`, die vcpkg-Portrezepte in `ports/`, die Ladybird-Quelle in `ladybird/`, die
ZehOS-Patches und Bauskripte in `rezept/` und die Linkzeilen des ausgelieferten Baus in `build/`. Anwendungscode liegt in
Quellform bei (LGPL-2.1 Abschnitt 6a, LGPL-3.0 Abschnitt 4d0), nicht als Objektdateien.

Bau-Kopf: ZehOS `0dea708f71cb2053fb461502c4cde50aeb00d7d8` (https://github.com/peterzw98/ProjektZehOS).

## Plattform und Werkzeuge

- Linux x86_64 mit podman, Netz nur fuer Schritt 1.
- Builder: Alpine 3.24.4 mit gcc/g++ 15.2.0-r5, musl-dev 1.2.6-r3, binutils 2.45.1-r1, cmake 4.2.3, ninja 1.13.2,
  Rust 1.98.0. Rezept: `deploy/native-builder/Containerfile` (in `rezept/zehos-werkzeuge-0dea708f7.tar.gz`), darauf
  `pkgs/ladybird/Containerfile` (in `rezept/pkgs-ladybird-0dea708f7.tar.gz`). Der ausgelieferte Bau lief im lokalen
  Image mit Digest `sha256:4a69443cbcddabd3ca6e43fcee522e2fc1e41dcef13ce60dbcaa1cd97f4defda`; dieses Image ist nicht
  veroeffentlicht. Ein Neubau aus den Containerfiles liefert dieselben Werkzeugversionen, solange Alpine sie anbietet;
  bytegleiche Programme sind damit nicht zugesichert.

## Schritte

1. Builder bauen (mit Netz), Digest festhalten:

   ```sh
   tar -xzf rezept/zehos-werkzeuge-0dea708f7.tar.gz && tar -xzf rezept/pkgs-ladybird-0dea708f7.tar.gz
   podman build -t zehos-native-builder zehos-0dea708f7/deploy/native-builder
   podman build --build-arg ZEHOS_BUILDER_IMAGE=zehos-native-builder -t zehos-ladybird-builder pkgs/ladybird
   ```

2. Ladybird-Quelle entpacken und die ZehOS-Patches anwenden:

   ```sh
   tar -xzf ladybird/ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a.tar.gz
   src=ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a
   for p in pkgs/ladybird/patches/*.patch; do git -C "$src" apply "$p"; done
   ```

3. LGPL-Bibliothek aendern: Den Port der Bibliothek aus `ports/` in das Overlay-Verzeichnis der Quelle
   (`$src/Meta/CMake/vcpkg/overlay-ports/<port>/`) kopieren. Dort entweder eigene Patches in `portfile.cmake` eintragen
   oder `SHA512` und Quellarchiv auf die eigene Fassung umstellen; die unveraenderten Quellarchive liegen in `lgpl/`
   und gehoeren in den vcpkg-Download-Ordner `$VCPKG_ROOT/downloads/` (im Rezept
   `$src/Build/vcpkg-distribution/downloads/`; vcpkg prueft sie gegen das SHA-512 im Portfile).

4. Bauen wie in `pkgs/ladybird/README.md` beschrieben (Abschnitte "Vorbereitung mit Netz" und "Netzloser Bau"), mit
   `N6_WITH_ZEHOS_FRONTEND=1` und `ZEHOS_JS_JIT=1` fuer `build-headless.sh`. Der vcpkg-Schritt baut dabei die
   geaenderte Bibliothek; `build-headless.sh` linkt alle Programme neu.

5. Nachweis: `python3 pkgs/ladybird/check-lgpl-relink.py <build> <neuer-ordner>` linkt jedes betroffene Programm mit
   einer Ersatzkopie jeder LGPL-Bibliothek und prueft per `nm`, dass die Ersatzkopie wirkt. Fuer den Linker gold die
   Fassung ab ZehOS-PR #875 verwenden (`-Wl,--undefined`). Auf dem ausgelieferten Bau: rc=0, zehn Programme
   (`build/relink.txt`). `build/nr3/linkline-<Programm>.txt` enthaelt je Programm die Linkzeile des ausgelieferten Baus.

6. Paketieren und installieren: `zehos-0dea708f7/scripts/build-ladybird-test-repo.py --with-frontend --jit --strip`
   erzeugt ein Format-2-Repo, signiert mit einem eigenen Schluessel (`scripts/build-package.py keygen <ordner>`). Ein ZehOS-Kernel
   mit `-p:ZehOSLinuxRun=true -p:ZehOSPackageKeyPath=<eigener public.b64>` nimmt dieses Repo an (`pkg source`,
   `pkg native install ladybird`).
