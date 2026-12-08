#!/bin/sh
# ZehOS-Paket classicube 2.1.0 (N5-F, Ton AUD-9): ClassiCube nativ, SoftGPU im Prozess, dynamisch gegen musl, libzehos eingebunden.
set -eu
CC_COMMIT=2b01bee867fe81331d0a898e7ad40a71882131de
# Nur fuer Gastpruefungen und Messung (N5-I): Rezeptkopie mit TEST=1 baut Measure_ZehOS.c (Anzeige im Chat), feste
# Welt (Seed 1) und die Speicherzeile ZEHOS_MEM (Platform_ZehOS.c) ein. Veroeffentlichte Pakete bauen mit TEST=0.
TEST=0

mkdir -p /tmp/b
cd /tmp/b
tar -xzf /sources/classicube-$CC_COMMIT.tar.gz
src=/tmp/b/ClassiCube-$CC_COMMIT
# Zeilenenden angleichen: ClassiCube hat teils CRLF, die Patches im Rezept sind LF (wie build.py der Wasm-Fassung).
find "$src/src" -type f -exec sed -i 's/\r$//' {} +
for p in /recipe/patches/*.patch; do
    sed 's/\r$//' "$p" | patch -d "$src" -p1 --no-backup-if-mismatch -s || { echo "Baufehler: Patch $p passt nicht." >&2; exit 1; }
done

mkdir -p /tmp/b/zehos
cp /recipe/zehos.h /tmp/b/zehos/zehos.h
cp /recipe/zehos.h "$src/src/zehos.h"
cp /recipe/Platform_ZehOS.c /recipe/Window_ZehOS.c /recipe/libzehos.c /recipe/Measure_ZehOS.c /recipe/Audio_ZehOS.c "$src/src/"

extra=""
if [ "$TEST" = 1 ]; then
    extra="Measure_ZehOS.c -DZEHOS_WORLD_SEED=1 -DZEHOS_MEMORY_PROBE -Wl,--wrap=Gfx_DrawVb_IndexedTris_Range,--wrap=Gfx_DrawVb_IndexedTris"
    extra="$extra,--wrap=Gfx_DrawIndexedTris_T2fC4b,--wrap=Gfx_ClearBuffers,--wrap=Gfx_EndFrame,--wrap=Builder_MakeChunk"
    extra="$extra,--wrap=Gen_Start,--wrap=Gen_IsDone"
fi

cd "$src/src"
# Upstream-Quellen ohne -Werror (Warnungen des Upstreams sind nicht Teil dieses Pakets); -fvisibility=hidden, weil nichts
# exportiert werden soll. -ffile-prefix-map haelt Baupfade aus dem Programm.
quellen=""
for q in *.c; do
    [ "$q" = Measure_ZehOS.c ] || quellen="$quellen $q"
done
# $quellen und $extra sind absichtlich Wortlisten (Dateinamen ohne Leerzeichen)
# shellcheck disable=SC2086
gcc -std=gnu99 -O2 -g0 -pipe -fno-math-errno -fvisibility=hidden -w -D__ZEHOS__ \
    -DCC_GFX_BACKEND=CC_GFX_BACKEND_SOFTGPU -I. -I/tmp/b -ffile-prefix-map=/tmp/b=/classicube \
    $quellen $extra -lm -Wl,-z,relro,-z,now -o /tmp/b/classicube
strip --strip-unneeded /tmp/b/classicube

readelf -l /tmp/b/classicube | grep -q 'Requesting program interpreter: /lib/ld-musl-x86_64.so.1' || {
    echo 'Baufehler: classicube ist nicht dynamisch gegen ld-musl gelinkt.' >&2
    exit 1
}
needed=$(readelf -d /tmp/b/classicube | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 " ] || { echo "Baufehler: NEEDED '$needed', erwartet nur musl." >&2; exit 1; }
# SoftGPU ist gewollt (N5-F); kein Aufruf der Wasm-Rasterfunktion darf hineinrutschen.
if nm -D /tmp/b/classicube | grep -q ZehOS_Raster; then echo 'Baufehler: ZehOS_Raster* im Programm.' >&2; exit 1; fi

gcc -std=c11 -O2 -Wall -Wextra -Werror /recipe/mkzip.c -o /tmp/b/mkzip
mkdir -p /output/files/usr/bin /output/files/usr/share/classicube/texpacks
cp /tmp/b/classicube /output/files/usr/bin/classicube
# Reihenfolge wie build.py der Wasm-Fassung (sortiert).
/tmp/b/mkzip /output/files/usr/share/classicube/texpacks/default.zip \
    /recipe/char.png /recipe/default.png /recipe/gui.png /recipe/icons.png /recipe/terrain.png
# Geraeusche (AUD-8/AUD-9): ClassiCube sucht audio/default.zip im Arbeitsordner; Reihenfolge sortiert (Glob im C-Locale).
mkdir -p /output/files/usr/share/classicube/audio
LC_ALL=C
export LC_ALL
set -- /recipe/audio/*.wav
[ "$#" -ge 18 ] && [ -f "$1" ] || { echo "Baufehler: Geraeusche in /recipe/audio fehlen." >&2; exit 1; }
/tmp/b/mkzip /output/files/usr/share/classicube/audio/default.zip "$@"

lic=/output/files/usr/share/licenses/classicube
mkdir -p "$lic"
cp /recipe/COPYING "$lic/COPYING"
cp "$src/license.txt" "$lic/classicube-license.txt"
cp /recipe/TEXTURES.txt "$lic/texpack-TEXTURES.txt"
cp /recipe/CC-BY-SA-3.0.txt "$lic/texpack-CC-BY-SA-3.0.txt"
# Geraeusche: Herkunft je Datei in SOUNDS.txt; Lizenzen CC0 1.0, CC BY 3.0 und CC BY-SA 3.0 (Text wie beim Texturpaket).
cp /recipe/SOUNDS.txt "$lic/audio-SOUNDS.txt"
cp /recipe/CC0-1.0.txt "$lic/audio-CC0-1.0.txt"
cp /recipe/CC-BY-SA-3.0.txt "$lic/audio-CC-BY-SA-3.0.txt"
printf '%s\n' 'ZehOS ClassiCube (native, N5-F, sounds AUD-9)' '' \
    "ClassiCube: https://github.com/ClassiCube/ClassiCube commit $CC_COMMIT (BSD-3-Clause)" \
    'Recipe: pkgs/classicube in https://github.com/peterzw98/ProjektZehOS (patches/, Platform_ZehOS.c, Window_ZehOS.c, Audio_ZehOS.c)' \
    'Sounds: audio/default.zip from Minetest Game commit 9e895af6e9feb98332fa1a778001442f5669bc20 (CC0-1.0, CC-BY-3.0, CC-BY-SA-3.0), see audio-SOUNDS.txt' \
    'libzehos: pkgs/libzehos (GPL-2.0-or-later); the combined program is distributed under GPL-2.0-or-later.' \
    > "$lic/SOURCES.txt"
