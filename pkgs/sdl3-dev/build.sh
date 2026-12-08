#!/bin/sh
# ZehOS-Pakete sdl3 und sdl3-dev: SDL 3.4.22 mit OSS- und Dummy-Audio, ohne externe Grafik-, Joystick- und Kamera-Backends (SDL3-Plan, SDL-0).
# Eingebaut bleibt die Linux-Eingabe ueber evdev und die Konsole (SDL_INPUT_LINUXEV/LINUXKD, Videotreiber "evdev"), weil
# linux/input.h im Image liegt; sie oeffnet /dev/input erst, wenn ein Programm diesen Treiber waehlt.
# Dieselbe Datei liegt in pkgs/sdl3 und pkgs/sdl3-dev (ein Rezept sieht nur sich selbst; scripts/tests/test_sdl3_pkg.py
# prueft Gleichheit); welcher Teil ins Paket kommt, entscheidet die id in /recipe/manifest.toml.
set -eu

id=$(awk -F'"' '/^id = / { print $2 }' /recipe/manifest.toml)
case $id in
    sdl3|sdl3-dev) ;;
    *) echo "Baufehler: unbekannte Paket-id '$id'." >&2; exit 1 ;;
esac

# libzehos fuer den Treiber zehos (SDL-1): Header und libzehos.so.1 aus den Kopien im Rezept, gebaut wie pkgs/libzehos.
# libSDL3 linkt dynamisch dagegen (NEEDED libzehos.so.1, Paket libzehos); ins Paket kommt davon nichts.
mkdir -p /tmp/zehos/include/zehos /tmp/zehos/lib /tmp/zehos/b
cp /recipe/zehos.h /tmp/zehos/include/zehos/zehos.h
cp /recipe/zehos.h /recipe/libzehos.c /tmp/zehos/b/
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -fPIC -fvisibility=hidden -I/tmp/zehos/b -c /tmp/zehos/b/libzehos.c -o /tmp/zehos/b/libzehos.o
gcc -shared -Wl,-soname,libzehos.so.1 -o /tmp/zehos/lib/libzehos.so.1 /tmp/zehos/b/libzehos.o
ln -s libzehos.so.1 /tmp/zehos/lib/libzehos.so

cd /tmp
tar -xzf /sources/SDL3-3.4.22.tar.gz
# Patches in Namensreihenfolge (0001 Treiber zehos, SDL-1; 0002 Ereignisse, SDL-2).
for p in /recipe/patches/*.patch; do patch -d SDL3-3.4.22 -p1 --no-backup-if-mismatch < "$p"; done
# Alles, was X11, Wayland, weitere Audio-Bibliotheken, OpenGL, Vulkan, GPU, Joystick, Haptik, Kamera, D-Bus oder udev braeuchte, ist ausdruecklich
# aus: Das Image hat diese Bibliotheken nicht, und ausdruecklich aus heisst, ein spaeteres Image schaltet nichts still ein.
# Video bleibt an mit dem Treiber zehos (Patch 0001, vor dummy und offscreen, die nur auf Hinweis laufen); SDL_ZEHOS=ON
# ausdruecklich, damit ein fehlender Header den Bau abbricht. SDL_UNIX_CONSOLE_BUILD
# bestaetigt SDL, dass ohne X11 und Wayland gebaut werden soll (sonst bricht CMake ab).
# SDL_DEPS_SHARED=OFF: die abgeschalteten Backends laden nichts per dlopen nach. Tray (libappindicator) und die Dialoge
# (GTK) bleiben auf dem SDL-Standard und versuchen dlopen nur, wenn ein Programm sie aufruft (Entscheidung offen, Lead).
# SDL_STATIC=ON liefert libSDL3.a fuer sdl3-dev.
cmake -G Ninja -S SDL3-3.4.22 -B /tmp/b -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=/usr -DCMAKE_INSTALL_LIBDIR=lib \
    "-DCMAKE_C_FLAGS=-g0 -ffile-prefix-map=/tmp/SDL3-3.4.22=/sdl3-src -I/tmp/zehos/include" -DCMAKE_SHARED_LINKER_FLAGS=-L/tmp/zehos/lib \
    -DSDL_SHARED=ON -DSDL_STATIC=ON -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_INSTALL_DOCS=OFF \
    -DSDL_DEPS_SHARED=OFF -DSDL_RPATH=OFF \
    -DSDL_AUDIO=ON -DSDL_OSS=ON -DSDL_DUMMYAUDIO=ON -DSDL_DISKAUDIO=OFF \
    -DSDL_ALSA=OFF -DSDL_JACK=OFF -DSDL_PULSEAUDIO=OFF -DSDL_SNDIO=OFF \
    -DSDL_GPU=OFF -DSDL_CAMERA=OFF -DSDL_JOYSTICK=OFF -DSDL_HAPTIC=OFF -DSDL_HIDAPI=OFF \
    -DSDL_X11=OFF -DSDL_WAYLAND=OFF -DSDL_KMSDRM=OFF -DSDL_OPENGL=OFF -DSDL_OPENGLES=OFF -DSDL_VULKAN=OFF \
    -DSDL_PIPEWIRE=OFF -DSDL_DBUS=OFF -DSDL_IBUS=OFF -DSDL_LIBUDEV=OFF -DSDL_LIBURING=OFF \
    -DSDL_ZEHOS=ON -DSDL_DUMMYVIDEO=ON -DSDL_OFFSCREEN=ON -DSDL_UNIX_CONSOLE_BUILD=ON
grep -q '^#define SDL_AUDIO_DRIVER_OSS 1' /tmp/b/include-config-release/build_config/SDL_build_config.h ||
    { echo 'Baufehler: OSS-Audiotreiber fehlt; sys/soundcard.h aus musl-dev pruefen.' >&2; exit 1; }
cmake --build /tmp/b
DESTDIR=/tmp/stage cmake --install /tmp/b >/dev/null

lib=/tmp/stage/usr/lib/libSDL3.so.0.4.22
readelf -d "$lib" | grep -q 'SONAME.*\[libSDL3.so.0\]' || { echo 'Baufehler: SONAME libSDL3.so.0 fehlt.' >&2; exit 1; }
# Nur musl und libzehos als Abhaengigkeit (Pakete musl und libzehos): sonst fehlte dem Gast eine Bibliothek, die kein Paket
# liefert. libzehos.so.1 belegt zugleich, dass der Treiber zehos eingebaut ist.
needed=$(readelf -d "$lib" | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 libzehos.so.1 " ] || { echo "Baufehler: NEEDED '$needed', erwartet musl und libzehos." >&2; exit 1; }
grep -q '^#define SDL_VIDEO_DRIVER_ZEHOS 1' /tmp/b/include-config-release/build_config/SDL_build_config.h ||
    { echo 'Baufehler: Treiber zehos nicht eingeschaltet.' >&2; exit 1; }

out=/output/files
mkdir -p "$out/usr/lib" "$out/usr/share/licenses/$id"
cp SDL3-3.4.22/LICENSE.txt "$out/usr/share/licenses/$id/LICENSE.txt"
# src/video/yuv2rgb (BSD-3-Clause) steckt in libSDL3.so und libSDL3.a; die Lizenz verlangt den Hinweis bei Binaerdateien.
cp SDL3-3.4.22/src/video/yuv2rgb/LICENSE "$out/usr/share/licenses/$id/yuv2rgb-LICENSE"
if [ "$id" = sdl3 ]; then
    cp "$lib" "$out/usr/lib/libSDL3.so.0.4.22"
else
    # Die Links libSDL3.so.0 und libSDL3.so stehen in den Manifesten ([link]); die Bauausgabe hat nur regulaere Dateien.
    cp -R /tmp/stage/usr/include "$out/usr/"
    cp /tmp/stage/usr/lib/libSDL3.a "$out/usr/lib/"
    # src/libm (SunPro) steckt nur in libSDL3.a (die .so nimmt musls libm); SDL liefert keine Lizenzdatei dafuer,
    # deshalb der Hinweis aus e_exp.c, den die Lizenz zu erhalten verlangt.
    sed -n '3,9p' SDL3-3.4.22/src/libm/e_exp.c > "$out/usr/share/licenses/$id/libm-NOTICE"
    grep -q 'provided that this notice' "$out/usr/share/licenses/$id/libm-NOTICE" || { echo 'Baufehler: libm-Hinweis fehlt.' >&2; exit 1; }
    mkdir -p "$out/usr/lib/pkgconfig" "$out/usr/lib/cmake"
    cp /tmp/stage/usr/lib/pkgconfig/sdl3.pc "$out/usr/lib/pkgconfig/"
    # Die CMake-Config soll ueber den Soname-Link libSDL3.so.0 importieren statt ueber den vollen Dateinamen: depends kennt
    # nur >=, ein neueres sdl3 bringt eine andere libSDL3.so.0.x.y mit, behaelt aber den Soname. Genau zwei Stellen
    # (IMPORTED_LOCATION und Pruefliste); IMPORTED_SONAME bleibt libSDL3.so.0.
    targets=/tmp/stage/usr/lib/cmake/SDL3/SDL3sharedTargets-release.cmake
    [ "$(grep -c '/lib/libSDL3.so.0.4.22"' "$targets")" = 2 ] || { echo 'Baufehler: libSDL3.so.0.4.22 nicht wie erwartet in der CMake-Config.' >&2; exit 1; }
    sed -i 's|/lib/libSDL3\.so\.0\.4\.22"|/lib/libSDL3.so.0"|' "$targets"
    ! grep -q 'libSDL3.so.0.4.22' "$targets" || { echo 'Baufehler: libSDL3.so.0.4.22 bleibt in der CMake-Config.' >&2; exit 1; }
    cp -R /tmp/stage/usr/lib/cmake/SDL3 "$out/usr/lib/cmake/"
fi
