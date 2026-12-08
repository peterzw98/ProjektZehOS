# Ladybird 0.0.0-r5 neu bauen, auch mit geaenderter LGPL-Bibliothek

Ladybird 0.0.0-r5 bindet wie 0.0.0-r2 bis r4 FFmpeg n9.0.2 (LGPL-2.1-or-later), libidn2 2.3.7 und libunistring 1.2 (LGPL-3.0-or-later)
statisch ein. Die Anleitung braucht zwei Ordner dieses Repositorys nebeneinander: diesen (`rezept/`, `build/`) und
`../ladybird-0.0.0-r2/` mit den unveraenderten Quellen (`lgpl/`, `ports/`, `ladybird/`). Anwendungscode liegt in Quellform bei
(LGPL-2.1 Abschnitt 6a, LGPL-3.0 Abschnitt 4d0), nicht als Objektdateien. Hintergrund zu jedem Schritt steht in
`pkgs/ladybird/README.md` und `deploy/native-builder/README.md` (in den Archiven).

Bau-Kopf: ZehOS `02797dfa00c47116d2ac2fdbfbf693f6038c7399` (https://github.com/peterzw98/ProjektZehOS).

## Wie der ausgelieferte Bau entstand

Die Programme wurden am 8.12.2026 aus einem sauberen Checkout des Bau-Kopfs gebaut, aus genau den Archiven unter `rezept/` und nach den Schritten
unten: Patches 0001 bis 0009 und ui-zehos-1 bis 19 in Versionsreihenfolge (`sort -V`), `ZEHOS_JS_JIT=1`, `N6_WITH_ZEHOS_FRONTEND=1`, 12 Jobs. Anders
als bei r4 wurde alles von Grund auf neu gebaut: beide Builder-Images aus den Containerfiles (Schritt 1, ohne Cache), die Laufzeitpakete des Sysroots
(Schritt 2) und alle 67 vcpkg-Ports (Schritt 5, ohne Binaercache, netzlos). Quellen wurden neu geladen und gegen die gepinnten Pruefsummen geprueft;
die Ladybird-Quelle kam aus `../ladybird-0.0.0-r2/ladybird/` (SHA-256 geprueft).

- Laufzeit war Docker statt podman. Unterschiede: `docker build -f <Ordner>/Containerfile`, kein `--userns=keep-id`,
  `scripts/build-native-package.py --runtime docker`, Digest aus `docker image inspect --format '{{index .RepoDigests 0}}'` (containerd-Image-Speicher).
- Die Laufzeitpakete musl, libcxx, openssl, libcurl, ca-certificates, libzehos und musl-dev sind bytegleich mit denen im Katalog.
- `musl.libc.org` war am Bautag nicht erreichbar. Das Archiv `musl-1.2.6.tar.gz` (Rezepte musl und musl-dev) kam deshalb aus diesem Repository
  (`../sdl3-3.4.22-r1/quellen/`), mit derselben im Rezept gepinnten SHA-256. Geaendert war dafuer nur die URL in der Arbeitskopie der beiden `package.toml`.
- Das Cargo-Vendor-Archiv entstand mit Cargo 1.99.0 (SHA-256 `a7b10775a6510c30f273b959495f12d89a8dd6221939a34876cba0d7cfb765df`); es ist nicht bytegleich mit dem
  in `pkgs/ladybird/README.md` genannten aus Cargo 1.96.1. Den Inhalt sichern die Pruefsummen der beiden Lockdateien (`--locked`).
- Die Anleitung zu r4 liess drei Dinge aus, die ein Neubau von Grund auf braucht; sie stehen jetzt in den Schritten 3 und 5: der vcpkg-Bootstrap
  (`ladybird.py` holt ihn bei richtigem Commit nicht nach), das ply-Wheel mit Ablageort und zwei Quellen des Ports `angle`, die `deps --fetch` nicht laedt.
- Vergleich mit r4: Zehn Programme (alle ausser Hub, WebContent und ladybird-zehos) haben dieselbe Groesse und unterscheiden sich gestrippt nur in der Build-ID und
  in der Bauzeit, die mimalloc einbettet; bei RequestServer kommt die Dateizeit der Public-Suffix-Liste hinzu, die libpsl einsetzt.
- WebContent weicht ab, obwohl kein Patch seit r4 seine Quellen aendert: Laut Unwind-Daten ist nur der Konstruktor `MediaControlsDOM` anders gross. Wahrscheinliche
  Ursache ist `Meta/Generators/generate_dom_tree.py`, das ein Python-`set` ungeordnet ausgibt (Reihenfolge je nach `PYTHONHASHSEED`); der erzeugte Header von r4 fehlt
  zum Vergleich.

## Plattform und Werkzeuge

- Linux x86_64 mit podman (Docker geht mit den Hinweisen in `deploy/native-builder/README.md`). Netz nur fuer die
  Vorbereitung (Schritte 1 und 3), der Bau selbst laeuft mit `--network=none`.
- Builder: Alpine 3.24.4 mit gcc/g++ 15.2.0-r5, musl-dev 1.2.6-r3, binutils 2.45.1-r1, linux-headers 7.0.0-r1,
  cmake 4.2.3, ninja 1.13.2, Rust 1.98.0 (Angaben aus den Containerfiles; GCC und Rust stehen so auch in den Programmen).
- Der ausgelieferte Bau lief im lokalen Image `localhost/zehos-ladybird-builder` mit dem Digest aus `build/builder-image.txt` (zweite Zeile: das Image
  `zehos-native-builder` darunter); beide wurden fuer r5 aus den Containerfiles gebaut. Sie sind **nicht veroeffentlicht**; Schritt 1 baut sie nach. Das ergibt
  dieselben Werkzeugversionen, solange Alpine sie anbietet (die Containerfiles pinnen Paketversionen und das Alpine-Basisimage per Digest). Der Digest
  wird dabei ein anderer sein. Bytegleiche Programme sind nicht zugesichert.

## Schritte

Alle Befehle aus diesem Ordner; `work` ist der absolute Pfad eines leeren Arbeitsordners, `r2` der des Nachbarordners:
`r2=$(realpath ../ladybird-0.0.0-r2)`.

1. Archive auspacken und Builder bauen (mit Netz), Digests festhalten:

   ```sh
   tar -xzf rezept/zehos-werkzeuge-02797dfa0.tar.gz && tar -xzf rezept/pkgs-02797dfa0.tar.gz
   cd zehos-02797dfa0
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
   for p in $(ls "$PWD"/pkgs/ladybird/patches/*.patch | sort -V); do GIT_CEILING_DIRECTORIES="$work" git -C "$work/source" apply "$p" || break; done   # sort -V: ui-zehos-10 bis 19 kommen nach 9
   git clone https://github.com/microsoft/vcpkg "$work/source/Build/vcpkg-distribution"
   git -C "$work/source/Build/vcpkg-distribution" checkout "$(cat ../build/vcpkg-commit.txt)"
   # vcpkg-Programm laden (bootstrap.sh prueft die SHA-512); musl-Fassung fuer den Alpine-Builder
   podman run --rm --pull=never --userns=keep-id --user "$(id -u):$(id -g)" --tmpfs /tmp:rw,exec --volume "$work:/work:rw" \
       --env HOME=/work/host-home --workdir /work/source --entrypoint /bin/sh "$image" \
       Build/vcpkg-distribution/bootstrap-vcpkg.sh -disableMetrics -musl
   # ply fuer den Port angle: genau dieses Wheel, Ablage in work/wheels (Schritt 5 setzt PIP_FIND_LINKS)
   mkdir -p "$work/wheels" && ply=ply-3.11-py2.py3-none-any.whl
   curl -fsSL -o "$work/wheels/$ply" https://files.pythonhosted.org/packages/a3/58/35da89ee790598a0700ea49b2a66594140f44dec458c07e8e3d4979137fc/$ply
   echo "096f9b8350b65ebd2fd1346b12452efe5b9607f7482813ffca50c22722a807ce  $work/wheels/$ply" | sha256sum -c -
   bash pkgs/ladybird/prepare-cargo-vendor.sh "$work/source" "$work/cargo-vendor.tar.gz"
   mkdir -p "$work/vendor-bundle" && tar -xzf "$work/cargo-vendor.tar.gz" -C "$work/vendor-bundle"
   # build-headless.sh liest die Toolchain-Datei aus work/project/deploy/native-builder/
   mkdir -p "$work/project" && cp -r deploy "$work/project/"
   # "ladybird.py deps" legt vcpkg_installed unter Build/distribution ab, build-headless.sh sucht es unter /work/build (Pfade im Container)
   ln -s /work/build "$work/source/Build/distribution"
   ln -s /work/cache "$work/source/Build/caches"
   ```

   Quellarchive der Ports laden: den ersten Befehl aus Schritt 5 ohne `--network=none` mit angehaengtem `--fetch` ausfuehren. Danach fehlen noch zwei
   Quellen des Ports `angle`, weil `--fetch` sein Portfile vorher anhaelt. Beide gehoeren nach `$work/source/Build/vcpkg-distribution/downloads/`:

   ```sh
   d="$work/source/Build/vcpkg-distribution/downloads"; z=4028ebf8710ee39d2286cb0f847f9b95c59f84d8
   # vcpkg prueft die SHA-512 dieser Datei beim Bau
   curl -fsSL -o "$d/include_CMakeLists.txt" \
       https://github.com/WebKit/WebKit/raw/0742522b24152262b04913242cb0b3c48de92ba0/Source/ThirdParty/ANGLE/include/CMakeLists.txt
   git init -q "$work/zlib-git" && git -C "$work/zlib-git" fetch https://chromium.googlesource.com/chromium/src/third_party/zlib $z --depth 1 -n
   git -C "$work/zlib-git" archive $z -o "$d/angle-$z.tar.gz"   # so legt vcpkg_from_git die Quelle ab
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
       --env PIP_NO_INDEX=1 --env PIP_FIND_LINKS=/work/wheels \
       --entrypoint /usr/bin/python3 "$image" \
       Meta/ladybird.py deps --preset Distribution --cc gcc --cxx g++ --jobs 2
   podman run --rm --pull=never --network=none --read-only --userns=keep-id --user "$(id -u):$(id -g)" \
       --tmpfs /tmp:rw,exec,nosuid,nodev --volume "$work:/work:rw" \
       --volume "$PWD/pkgs/ladybird/build-headless.sh:/build-headless.sh:ro" \
       --env N6_WITH_ZEHOS_FRONTEND=1 --env ZEHOS_JS_JIT=1 \
       --entrypoint /bin/bash "$image" /build-headless.sh /work 2
   ```

   Der erste Lauf baut die vcpkg-Ports neu, also auch die geaenderte Bibliothek; der zweite linkt alle Programme neu.
   Die Quellarchive der Ports und das ply-Wheel liegen aus Schritt 3 bereit. Wer statt der Archive die Quellen beim Bau laden will, laesst
   `--network=none` im ersten Lauf weg. `--jobs 2` und die `2` am Ende sind die Zahl der Baujobs (beim ausgelieferten Bau 12).

6. Nachweis, im selben Builder (`$work` unter `/work`, `pkgs/ladybird` unter `/recipe`):
   `python3 /recipe/check-lgpl-relink.py /work/build /work/relink` linkt jedes betroffene Programm mit einer Ersatzkopie jeder
   LGPL-Bibliothek und prueft per `nm`, dass die Ersatzkopie wirkt; `bash /recipe/check-headless.sh /work` schreibt das Lizenzinventar.
   Beide liefen am Bauplatz fuer den ausgelieferten Bau ohne Fehler (`build/relink.txt`: elf Programme, `build/elf-und-lizenzen.txt`).
   `build/nr3/linkline-<Programm>.txt` enthaelt je Programm die Linkzeile des ausgelieferten Baus; zwoelf sind bytegleich mit r2 bis r4, bei
   `ladybird-zehos` kommt `lib/liblagom-database.a` (Verlauf, SQLite) hinzu.

7. Paketinhalt zusammenstellen (strippt Kopien der Programme, legt Ressourcen, ZehOS-Seiten und Lizenztexte ab):

   ```sh
   python3 ../rezept/paketieren.py --zehos . --bin "$work/build/bin" --source "$work/source" \
       --vcpkg-share "$work/build/vcpkg_installed/x64-linux/share" out/pakete
   ```

   So entstand auch das ausgelieferte Paket. `rezept/inventar.py` schreibt danach `build/paket-inventar.txt`.

8. Signieren und installieren: `python3 scripts/build-package.py keygen <ordner>` erzeugt einen eigenen Schluessel. Danach je Paket
   `scripts/package2.py package --key <ordner>/private.pem --repo <repo> --spec out/pakete/<id>/manifest.toml <Datei>=<Pfad im Paket> ...`
   und zuletzt `scripts/package2.py catalog --key ... --repo <repo> --generation <n>`; die uebrigen Pakete des Katalogs muessen mit demselben
   Schluessel signiert im Repo liegen. Ein ZehOS-Kernel mit `-p:ZehOSPackageKeyPath=<eigener public.b64>` nimmt dieses Repo an
   (`pkg source`, `pkg update`, `pkg install ladybird`).
