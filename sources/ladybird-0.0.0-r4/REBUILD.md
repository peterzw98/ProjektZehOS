# Ladybird 0.0.0-r4 neu bauen, auch mit geaenderter LGPL-Bibliothek

Ladybird 0.0.0-r4 bindet wie 0.0.0-r2 und r3 FFmpeg n9.0.2 (LGPL-2.1-or-later), libidn2 2.3.7 und libunistring 1.2 (LGPL-3.0-or-later)
statisch ein. Die Anleitung braucht zwei Ordner dieses Repositorys nebeneinander: diesen (`rezept/`, `build/`) und
`../ladybird-0.0.0-r2/` mit den unveraenderten Quellen (`lgpl/`, `ports/`, `ladybird/`). Anwendungscode liegt in Quellform bei
(LGPL-2.1 Abschnitt 6a, LGPL-3.0 Abschnitt 4d0), nicht als Objektdateien. Hintergrund zu jedem Schritt steht in
`pkgs/ladybird/README.md` und `deploy/native-builder/README.md` (in den Archiven).

Bau-Kopf: ZehOS `4765171d7e371dbde5759ffdb1e5700de069309a` (https://github.com/peterzw98/ProjektZehOS).

## Wie der ausgelieferte Bau entstand

Die Programme wurden aus einem sauberen Checkout des Bau-Kopfs gebaut (Patches 0001 bis 0009 und ui-zehos-1 bis 13 in Versionsreihenfolge,
`sort -V`), mit `ZEHOS_JS_JIT=1`, `N6_WITH_ZEHOS_FRONTEND=1` und 10 Jobs, ohne Download. Abweichend von den Schritten unten (siehe `build/NOTIZ`):

- **Die vcpkg-Ports wurden fuer r4 nicht neu gebaut.** Sie kamen aus dem Binaercache des Baus zu 0.0.0-r3 (dort frisch gebaut, Bau-Kopf `9d5a84024`);
  der erste Lauf von Schritt 5 (`ladybird.py deps`) entfiel in diesem Sinn. Ein Neubau von Grund auf, wie die Schritte unten ihn beschreiben, wurde
  fuer r4 nicht durchgefuehrt; er entspricht dem Bau zu r3. Aus demselben Grund war das ply-Wheel (siehe unten) fuer r4 nicht noetig.
- Das Builder-Image war schon vorhanden (dasselbe wie bei r3) und wurde nicht aus den Containerfiles neu gebaut (Schritt 1 entfiel).
- vcpkg-Werkzeug, Quellarchive der Ports, Cargo-Vendor-Archiv und HSTS-Datensatz kamen aus einem frueheren Bauplatz und wurden nicht neu
  geladen. Die Ladybird-Quelle wurde per SHA-256 geprueft; die Quellarchive der Ports pruefen die Portrezepte per SHA-512.
- Fuer einen Neubau der Ports braucht der Port `angle` das Python-Paket ply 3.11. Dafuer lag beim r3-Bau das Wheel von PyPI bereit
  (`ply-3.11-py2.py3-none-any.whl`, SHA-256 `096f9b8350b65ebd2fd1346b12452efe5b9607f7482813ffca50c22722a807ce`); es wurde nach dem Bau geloescht.
  Der Ablageort ist nicht festgehalten.
- Diese Anleitung wurde nicht noch einmal von Anfang bis Ende durchgespielt. Die Anleitung zu r2 liess in Schritt 3 zwei Dinge aus, die der
  Bau braucht: den Ordner `work/project/deploy` (Toolchain-Datei) und den Symlink `source/Build/distribution`. Beides steht hier in Schritt 3.

## Plattform und Werkzeuge

- Linux x86_64 mit podman (Docker geht mit den Hinweisen in `deploy/native-builder/README.md`). Netz nur fuer die
  Vorbereitung (Schritte 1 und 3), der Bau selbst laeuft mit `--network=none`.
- Builder: Alpine 3.24.4 mit gcc/g++ 15.2.0-r5, musl-dev 1.2.6-r3, binutils 2.45.1-r1, linux-headers 7.0.0-r1,
  cmake 4.2.3, ninja 1.13.2, Rust 1.98.0 (Angaben aus den Containerfiles; GCC und Rust stehen so auch in den Programmen).
- Der ausgelieferte Bau lief im lokalen Image `localhost/zehos-ladybird-builder` mit Digest
  `sha256:3525c957be048188e2488d49f1710217bc94bec54fc9614fe4dae2e22bee2e5d` (`build/builder-image.txt`; dasselbe wie bei r3, ein anderes als bei r2). Dieses Image ist **nicht veroeffentlicht**;
  Schritt 1 baut es aus den Containerfiles nach. Das ergibt dieselben Werkzeugversionen, solange Alpine sie anbietet
  (die Containerfiles pinnen Paketversionen und das Alpine-Basisimage per Digest). Bytegleiche Programme sind damit nicht
  zugesichert.

## Schritte

Alle Befehle aus diesem Ordner; `work` ist der absolute Pfad eines leeren Arbeitsordners, `r2` der des Nachbarordners:
`r2=$(realpath ../ladybird-0.0.0-r2)`.

1. Archive auspacken und Builder bauen (mit Netz), Digests festhalten:

   ```sh
   tar -xzf rezept/zehos-werkzeuge-4765171d7.tar.gz && tar -xzf rezept/pkgs-4765171d7.tar.gz
   cd zehos-4765171d7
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
   tar -xzf "$r2"/ladybird/ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a.tar.gz -C "$work"
   mv "$work/ladybird-6fba5b78a1043fe93b3451204e04dcc0e3bd983a" "$work/source"
   for p in $(ls "$PWD"/pkgs/ladybird/patches/*.patch | sort -V); do git -C "$work/source" apply "$p" || break; done   # sort -V: ui-zehos-10 bis 13 kommen nach 9 (anders als in pkgs/ladybird/README.md)
   git clone https://github.com/microsoft/vcpkg "$work/source/Build/vcpkg-distribution"
   git -C "$work/source/Build/vcpkg-distribution" checkout "$(cat ../build/vcpkg-commit.txt)"
   bash pkgs/ladybird/prepare-cargo-vendor.sh "$work/source" "$work/cargo-vendor.tar.gz"
   mkdir -p "$work/vendor-bundle" && tar -xzf "$work/cargo-vendor.tar.gz" -C "$work/vendor-bundle"
   # build-headless.sh liest die Toolchain-Datei aus work/project/deploy/native-builder/
   mkdir -p "$work/project" && cp -r deploy "$work/project/"
   # "ladybird.py deps" legt vcpkg_installed unter Build/distribution ab, build-headless.sh sucht es unter /work/build (Pfade im Container)
   ln -s /work/build "$work/source/Build/distribution"
   ln -s /work/cache "$work/source/Build/caches"
   ```

   Den HSTS-Datensatz (Chromium `9b11d8e5…`, SHA-256 nach Base64-Dekodierung `fafed0c6…`) nach
   `$work/cache/HSTSPreload/transport_security_state_static.json` legen, wie in `pkgs/ladybird/README.md`
   ("Vorbereitung mit Netz") beschrieben.

4. LGPL-Bibliothek aendern. Den Port aus `ports/` in das Overlay der Quelle kopieren (Overlay-Ports haben Vorrang vor
   der vcpkg-Registry); FFmpeg liegt dort schon:

   ```sh
   port=libidn2   # oder ffmpeg, libunistring
   cp -r "$r2"/ports/$port "$work/source/Meta/CMake/vcpkg/overlay-ports/"
   ```

   Weg A, eigener Patch: `mein.patch` in den Portordner legen und in `portfile.cmake` in der `PATCHES`-Liste
   (bei `vcpkg_extract_source_archive` bzw. `vcpkg_from_github`) ergaenzen.
   Weg B, eigenes Quellarchiv: das Archiv unter dem im Portfile genannten Dateinamen in
   `$work/source/Build/vcpkg-distribution/downloads/` legen und den `SHA512`-Wert im Portfile durch
   `sha512sum <archiv>` ersetzen. Die unveraenderten Archive aus `$r2/lgpl/` passen zu den eingetragenen SHA-512-Werten.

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
   `pkgs/ladybird/README.md`, `--fetch`), dazu das ply-Wheel fuer den Port `angle` (oben). Mit Netz im ersten Lauf (ohne `--network=none`)
   laedt vcpkg beides selbst.

6. Nachweis, im selben Builder (`$work` unter `/work`, `pkgs/ladybird` unter `/recipe`):
   `python3 /recipe/check-lgpl-relink.py /work/build /work/relink` linkt jedes betroffene Programm mit einer Ersatzkopie jeder
   LGPL-Bibliothek und prueft per `nm`, dass die Ersatzkopie wirkt; `bash /recipe/check-headless.sh /work` schreibt das Lizenzinventar.
   Beide liefen am Bauplatz fuer den ausgelieferten Bau ohne Fehler (`build/relink.txt`: elf Programme, `build/elf-und-lizenzen.txt`).
   `build/nr3/linkline-<Programm>.txt` enthaelt je Programm die Linkzeile des ausgelieferten Baus; alle 13 sind bytegleich mit r2 und r3.

7. Paketinhalt zusammenstellen (strippt Kopien der Programme, legt Ressourcen, ZehOS-Seiten und Lizenztexte ab):

   ```sh
   python3 ../rezept/paketieren.py --zehos . --bin "$work/build/bin" --source "$work/source" \
       --vcpkg-share "$work/build/vcpkg_installed/x64-linux/share" out/pakete
   ```

   Beim ausgelieferten Paket kamen `copyright` der Ports und pdf.js nicht aus diesem Ordner, sondern wie in `SOURCES.txt` beschrieben.

8. Signieren und installieren: `python3 scripts/build-package.py keygen <ordner>` erzeugt einen eigenen Schluessel. Danach je Paket
   `scripts/package2.py package --key <ordner>/private.pem --repo <repo> --spec out/pakete/<id>/manifest.toml <Datei>=<Pfad im Paket> ...`
   und zuletzt `scripts/package2.py catalog --key ... --repo <repo> --generation <n>`; die uebrigen Pakete des Katalogs muessen mit demselben
   Schluessel signiert im Repo liegen. Ein ZehOS-Kernel mit `-p:ZehOSPackageKeyPath=<eigener public.b64>` nimmt dieses Repo an
   (`pkg source`, `pkg update`, `pkg install ladybird`).
