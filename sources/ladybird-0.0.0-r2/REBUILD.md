# Ladybird 0.0.0-r2 mit geaenderter LGPL-Bibliothek neu bauen

Ladybird 0.0.0-r2 bindet FFmpeg n9.0.2 (LGPL-2.1-or-later), libidn2 2.3.7 und libunistring 1.2 (LGPL-3.0-or-later)
statisch ein. Dieser Ordner enthaelt alles, um die Programme mit einer eigenen Fassung dieser Bibliotheken neu zu bauen
und zu linken: die Quellen in `lgpl/`, die vcpkg-Portrezepte in `ports/`, die Ladybird-Quelle in `ladybird/`, alle
ZehOS-Rezepte (`rezept/pkgs-0dea708f7.tar.gz`) und Bauwerkzeuge (`rezept/zehos-werkzeuge-0dea708f7.tar.gz`) und die
Linkzeilen des ausgelieferten Baus in `build/nr3/`. Anwendungscode liegt in Quellform bei (LGPL-2.1 Abschnitt 6a,
LGPL-3.0 Abschnitt 4d0), nicht als Objektdateien. Hintergrund zu jedem Schritt steht in `pkgs/ladybird/README.md` und
`deploy/native-builder/README.md` (in den Archiven).

Bau-Kopf: ZehOS `0dea708f71cb2053fb461502c4cde50aeb00d7d8` (https://github.com/peterzw98/ProjektZehOS).

## Plattform und Werkzeuge

- Linux x86_64 mit podman (Docker geht mit den Hinweisen in `deploy/native-builder/README.md`). Netz nur fuer die
  Vorbereitung (Schritte 1 und 3), der Bau selbst laeuft mit `--network=none`.
- Builder: Alpine 3.24.4 mit gcc/g++ 15.2.0-r5, musl-dev 1.2.6-r3, binutils 2.45.1-r1, linux-headers 7.0.0-r1,
  cmake 4.2.3, ninja 1.13.2, Rust 1.98.0.
- Der ausgelieferte Bau lief im lokalen Image `localhost/zehos-ladybird-builder` mit Digest
  `sha256:4a69443cbcddabd3ca6e43fcee522e2fc1e41dcef13ce60dbcaa1cd97f4defda`. Dieses Image ist **nicht veroeffentlicht**;
  Schritt 1 baut es aus den Containerfiles nach. Das ergibt dieselben Werkzeugversionen, solange Alpine sie anbietet
  (die Containerfiles pinnen Paketversionen und das Alpine-Basisimage per Digest). Bytegleiche Programme sind damit nicht
  zugesichert.

## Schritte

Alle Befehle aus diesem Ordner; `work` ist ein leerer Arbeitsordner.

1. Archive auspacken und Builder bauen (mit Netz), Digests festhalten:

   ```sh
   tar -xzf rezept/zehos-werkzeuge-0dea708f7.tar.gz && tar -xzf rezept/pkgs-0dea708f7.tar.gz -C zehos-0dea708f7
   cd zehos-0dea708f7
   podman build -t localhost/zehos-native-builder deploy/native-builder
   base=localhost/zehos-native-builder@$(podman image inspect --format '{{.Digest}}' localhost/zehos-native-builder)
   podman build --pull=never --build-arg "ZEHOS_BUILDER_IMAGE=$base" -t localhost/zehos-ladybird-builder pkgs/ladybird
   image=localhost/zehos-ladybird-builder@$(podman image inspect --format '{{.Digest}}' localhost/zehos-ladybird-builder)
   ```

2. Sysroot aus den Rezepten bauen (netzlos), wie `deploy/native-builder/README.md` Schritte 2 und 3, zusaetzlich mit
   openssl, libcurl und ca-certificates und den Linux-UAPI-Headern:

   ```sh
   sed -i "s|image = \".*\"|image = \"$image\"|" pkgs/{musl,musl-dev,libcxx,libcxx-dev,toybox,libzehos,libzehos-dev,openssl,libcurl,ca-certificates}/package.toml
   for p in musl musl-dev libcxx libcxx-dev toybox libzehos libzehos-dev openssl libcurl ca-certificates; do
       python3 scripts/build-native-package.py pkgs/$p -o out/$p
   done
   python3 scripts/assemble-sysroot.py -o "$work/sysroot" out/musl out/musl-dev out/libcxx out/libcxx-dev out/toybox \
       out/libzehos out/libzehos-dev out/openssl out/libcurl out/ca-certificates
   podman run --rm --pull=never --network=none -v "$work/sysroot:/s" --entrypoint /bin/sh "$image" \
       -c 'cp -a /usr/include/linux /usr/include/asm /usr/include/asm-generic /s/usr/include/'
   ```

3. Arbeitsordner vorbereiten (mit Netz):

   ```sh
   mkdir -p "$work/build" "$work/cache/HSTSPreload" "$work/host-home"
   tar -xzf ../ladybird/ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a.tar.gz -C "$work"
   mv "$work/ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a" "$work/source"
   for p in pkgs/ladybird/patches/*.patch; do git -C "$work/source" apply "$p"; done
   git clone https://github.com/microsoft/vcpkg "$work/source/Build/vcpkg-distribution"
   git -C "$work/source/Build/vcpkg-distribution" checkout "$(cat ../build/vcpkg-commit.txt)"
   bash pkgs/ladybird/prepare-cargo-vendor.sh "$work/source" "$work/cargo-vendor.tar.gz"
   mkdir -p "$work/vendor-bundle" && tar -xzf "$work/cargo-vendor.tar.gz" -C "$work/vendor-bundle"
   ```

   Den HSTS-Datensatz (Chromium `9b11d8e5…`, SHA-256 nach Base64-Dekodierung `fafed0c6…`) nach
   `$work/cache/HSTSPreload/transport_security_state_static.json` legen, wie in `pkgs/ladybird/README.md`
   ("Vorbereitung mit Netz") beschrieben.

4. LGPL-Bibliothek aendern. Den Port aus `ports/` in das Overlay der Quelle kopieren (Overlay-Ports haben Vorrang vor
   der vcpkg-Registry); FFmpeg liegt dort schon:

   ```sh
   port=libidn2   # oder ffmpeg, libunistring
   cp -r ../ports/$port "$work/source/Meta/CMake/vcpkg/overlay-ports/"
   ```

   Weg A, eigener Patch: `mein.patch` in den Portordner legen und in `portfile.cmake` in der `PATCHES`-Liste
   (bei `vcpkg_extract_source_archive` bzw. `vcpkg_from_github`) ergaenzen.
   Weg B, eigenes Quellarchiv: das Archiv unter dem im Portfile genannten Dateinamen in
   `$work/source/Build/vcpkg-distribution/downloads/` legen und den `SHA512`-Wert im Portfile durch
   `sha512sum <archiv>` ersetzen. Die unveraenderten Archive aus `lgpl/` passen zu den eingetragenen SHA-512-Werten.

5. Bauen (netzlos), wie `pkgs/ladybird/README.md` "Netzloser Bau", mit Fenster und JIT:

   ```sh
   podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
       --tmpfs /tmp:rw,exec,nosuid,nodev --volume "$work:/work:rw" --workdir /work/source \
       --env HOME=/work/host-home --env LADYBIRD_SOURCE_DIR=/work/source \
       --env LADYBIRD_MAIN_SOURCE_DIR=/work/source --env VCPKG_ROOT=/work/source/Build/vcpkg-distribution \
       --env VCPKG_FORCE_SYSTEM_BINARIES=1 --env VCPKG_MAX_CONCURRENCY=2 \
       --entrypoint /usr/bin/python3 "$image" \
       Meta/ladybird.py deps --preset Distribution --cc gcc --cxx g++ --jobs 2
   podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
       --tmpfs /tmp:rw,exec,nosuid,nodev --volume "$work:/work:rw" \
       --volume "$PWD/pkgs/ladybird/build-headless.sh:/build-headless.sh:ro" \
       --env N6_WITH_ZEHOS_FRONTEND=1 --env ZEHOS_JS_JIT=1 \
       --entrypoint /bin/bash "$image" /build-headless.sh /work 2
   ```

   Der erste Lauf baut die vcpkg-Ports neu, also auch die geaenderte Bibliothek; der zweite linkt alle Programme neu.
   Ohne Netz im ersten Lauf muessen die Quellarchive der Ports bereits in `downloads/` liegen (siehe
   `pkgs/ladybird/README.md`, `--fetch`).

6. Nachweis: `python3 ../rezept/check-lgpl-relink.py "$work/build" "$work/relink"` im selben Builder linkt jedes
   betroffene Programm mit einer Ersatzkopie jeder LGPL-Bibliothek und prueft per `nm`, dass die Ersatzkopie wirkt;
   `bash ../rezept/check-headless.sh "$work"` schreibt das Lizenzinventar. Beide Skripte liegen in `rezept/` in der
   Fassung von ZehOS master `dcac5b937` (PR #875 und #884: Linker gold, Fenster-Frontend `ladybird-zehos`); die
   Fassung in `rezept/pkgs-0dea708f7.tar.gz` ist aelter und erfasst das Frontend nicht.
   Auf dem ausgelieferten Bau: rc=0, elf Programme einschliesslich ladybird-zehos (`build/relink.txt`). `build/nr3/linkline-<Programm>.txt`
   enthaelt je Programm die Linkzeile des ausgelieferten Baus.

7. Paketieren und installieren: `scripts/build-package.py keygen <ordner>` erzeugt einen eigenen Schluessel;
   `scripts/build-ladybird-test-repo.py --with-frontend --jit --strip` baut daraus ein Format-2-Repo (Aufruf und
   Pflichtargumente: `--help` und `pkgs/ladybird/README.md`). Ein ZehOS-Kernel, gebaut mit
   `ZehOSLinuxRun=true ZehOSWasm=true ZehOSPackageKeyPath=<eigener public.b64>`, nimmt dieses Repo an
   (`pkg source`, `pkg native update`, `pkg native install ladybird`).
