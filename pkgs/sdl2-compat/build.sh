#!/bin/sh
# ZehOS-Pakete sdl2-compat und sdl2-compat-dev: sdl2-compat 2.32.74 (SDL3-Plan, SDL-3).
# sdl2-compat linkt nicht gegen SDL3, sondern laedt libSDL3.so.0 zur Laufzeit mit dlopen("libSDL3.so.0", RTLD_LOCAL|RTLD_NOW)
# (src/sdl2_compat.c, SDL3_LIBNAME): ein Name ohne Schraegstrich, also sucht musl LD_LIBRARY_PATH, /etc/ld-musl-x86_64.path und
# dann /lib:/usr/local/lib:/usr/lib; /usr/lib/libSDL3.so.0 aus dem Paket sdl3 wird so ohne eigene Konfiguration gefunden.
# Beim Bau braucht es nur die SDL3-Header; sie kommen aus dem gepinnten SDL3-Tarball (zweite Quelle).
# Dieselbe Datei liegt in pkgs/sdl2-compat und pkgs/sdl2-compat-dev (ein Rezept sieht nur sich selbst; scripts/tests/test_sdl2_compat_pkg.py
# prueft Gleichheit); welcher Teil ins Paket kommt, entscheidet die id in /recipe/manifest.toml.
set -eu

id=$(awk -F'"' '/^id = / { print $2 }' /recipe/manifest.toml)
case $id in
    sdl2-compat|sdl2-compat-dev) ;;
    *) echo "Baufehler: unbekannte Paket-id '$id'." >&2; exit 1 ;;
esac

cd /tmp
tar -xzf /sources/sdl2-compat-2.32.74.tar.gz
tar -xzf /sources/SDL3-3.4.22.tar.gz
# X11 aus: das Image hat kein X11. Tests aus, statische Bibliothek aus (nur die .so wird ausgeliefert).
cmake -G Ninja -S sdl2-compat-2.32.74 -B /tmp/b -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=/usr -DCMAKE_INSTALL_LIBDIR=lib \
    "-DCMAKE_C_FLAGS=-g0 -ffile-prefix-map=/tmp/sdl2-compat-2.32.74=/sdl2-compat-src -ffile-prefix-map=/tmp/SDL3-3.4.22=/sdl3-src" \
    -DSDL3_INCLUDE_DIRS=/tmp/SDL3-3.4.22/include \
    -DSDL2COMPAT_X11=OFF -DSDL2COMPAT_TESTS=OFF -DSDL2COMPAT_STATIC=OFF -DSDL2COMPAT_INSTALL=ON -DSDL2COMPAT_INSTALL_CPACK=OFF
cmake --build /tmp/b
DESTDIR=/tmp/stage cmake --install /tmp/b >/dev/null

lib=/tmp/stage/usr/lib/libSDL2-2.0.so.0.3200.74
[ -f "$lib" ] || { echo "Baufehler: $lib fehlt; Bauausgabe: $(cd /tmp/stage && find . -type f -o -type l | sort | tr '\n' ' ')" >&2; exit 1; }
readelf -d "$lib" | grep -q 'SONAME.*\[libSDL2-2.0.so.0\]' || { echo 'Baufehler: SONAME libSDL2-2.0.so.0 fehlt.' >&2; exit 1; }
# Nur musl: libSDL3 wird per dlopen geladen und darf nicht als NEEDED eingetragen sein (sonst fehlte sie ohne Paket sdl3 schon beim Start).
needed=$(readelf -d "$lib" | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 " ] || { echo "Baufehler: NEEDED '$needed', erwartet nur musl." >&2; exit 1; }

out=/output/files
mkdir -p "$out/usr/lib" "$out/usr/share/licenses/$id"
cp sdl2-compat-2.32.74/LICENSE.txt "$out/usr/share/licenses/$id/LICENSE.txt"
if [ "$id" = sdl2-compat ]; then
    cp "$lib" "$out/usr/lib/libSDL2-2.0.so.0.3200.74"
else
    # Die Links (libSDL2-2.0.so.0, libSDL2.so) stehen im Manifest; die Bauausgabe hat nur regulaere Dateien.
    cp -R /tmp/stage/usr/include "$out/usr/"
    mkdir -p "$out/usr/bin" "$out/usr/lib/pkgconfig" "$out/usr/lib/cmake" "$out/usr/share/aclocal"
    cp /tmp/stage/usr/bin/sdl2-config "$out/usr/bin/"
    # pkg-config sucht "sdl2" als sdl2.pc; sdl2-compat nennt die Datei sdl2-compat.pc (Provides: sdl2), also beide Namen.
    cp /tmp/stage/usr/lib/pkgconfig/sdl2-compat.pc "$out/usr/lib/pkgconfig/sdl2-compat.pc"
    cp /tmp/stage/usr/lib/pkgconfig/sdl2-compat.pc "$out/usr/lib/pkgconfig/sdl2.pc"
    cp -R /tmp/stage/usr/lib/cmake/SDL2 "$out/usr/lib/cmake/"
    cp /tmp/stage/usr/share/aclocal/sdl2.m4 "$out/usr/share/aclocal/"
    cp /tmp/stage/usr/lib/libSDL2main.a /tmp/stage/usr/lib/libSDL2_test.a "$out/usr/lib/"
    # libSDL2_test.a enthaelt src/test/SDL_test_md5.c (RSA-MD5-Referenzcode); dessen Hinweis muss in Kopien und Binaerdateien
    # erhalten bleiben und steht nicht in LICENSE.txt, deshalb als eigene Datei (Kommentarblock Z. 30-52).
    sed -n '30,52p' sdl2-compat-2.32.74/src/test/SDL_test_md5.c > "$out/usr/share/licenses/$id/md5-NOTICE"
    grep -q 'These notices must be retained' "$out/usr/share/licenses/$id/md5-NOTICE" || { echo 'Baufehler: MD5-Hinweis fehlt.' >&2; exit 1; }
fi
