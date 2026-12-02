#!/bin/sh
# ZehOS-Paket doom 2.0.0 (N5-E): doomgeneric (Commit e257a09) mit der Plattformschicht doomgeneric_native.c auf libzehos,
# dynamisch gegen musl, libzehos eingebunden; Freedoom-WAD aus dem Quellarchiv.
set -eu
mkdir -p /tmp/b/zehos /tmp/s
cp /recipe/zehos.h /tmp/b/zehos/zehos.h
cp /recipe/zehos.h /recipe/libzehos.c /recipe/doomgeneric_native.c /tmp/b/
cd /tmp/s
tar -xzf /sources/doomgeneric-e257a09.tar.gz
unzip -q /sources/freedoom-0.13.0.zip
src=/tmp/s/doomgeneric-e257a09527062bfb986b6e5e0780839b6cbd5b71/doomgeneric
wad=/tmp/s/freedoom-0.13.0/freedoom1.wad
[ -f "$src/doomgeneric.c" ] && [ -f "$wad" ] || { echo 'Baufehler: Quellarchive haben nicht die erwartete Gestalt.' >&2; exit 1; }

# Spielquellen wie in experiments/Wasm.DoomProbe/build.py (SOURCES); scripts/tests/test_doom_pkg.py prueft die Gleichheit der Listen.
SOURCES="dummy am_map doomdef doomstat dstrings d_event d_items d_iwad d_loop d_main d_mode d_net f_finale
f_wipe g_game hu_lib hu_stuff info i_cdmus i_endoom i_joystick i_scale i_sound i_system i_timer memio m_argv
m_bbox m_cheat m_config m_controls m_fixed m_menu m_misc m_random p_ceilng p_doors p_enemy p_floor p_inter
p_lights p_map p_maputl p_mobj p_plats p_pspr p_saveg p_setup p_sight p_spec p_switch p_telept p_tick p_user
r_bsp r_data r_draw r_main r_plane r_segs r_sky r_things sha1 sounds statdump st_lib st_stuff s_sound tables
v_video wi_stuff w_checksum w_file w_main w_wad z_zone w_file_stdc i_input i_video doomgeneric"
files=""
for name in $SOURCES; do files="$files $src/$name.c"; done

cd /tmp/b
# Fremde Quellen ohne Warnungen (wie der Wasm-Bau); die eigene Datei strenger.
# -fvisibility=hidden: nichts davon soll exportiert werden. Der Bau ist deterministisch (feste Pfade, Prefix-Map).
gcc -std=gnu11 -O2 -g0 -fvisibility=hidden -w -D_DEFAULT_SOURCE -DCMAP256 -DDOOMGENERIC_RESX=320 -DDOOMGENERIC_RESY=200 \
    -I"$src" -I. -ffile-prefix-map="$src"=/doomgeneric -ffile-prefix-map=/tmp/b=/doom \
    -c $files
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -fvisibility=hidden -D_DEFAULT_SOURCE -DCMAP256 -DDOOMGENERIC_RESX=320 -DDOOMGENERIC_RESY=200 \
    -I"$src" -I. -ffile-prefix-map="$src"=/doomgeneric -ffile-prefix-map=/tmp/b=/doom \
    -c doomgeneric_native.c libzehos.c
gcc *.o -lm -Wl,-z,relro,-z,now -Wl,--wrap=I_Quit,--wrap=I_Error -o doom
strip --strip-unneeded doom

readelf -l doom | grep -q 'Requesting program interpreter: /lib/ld-musl-x86_64.so.1' || {
    echo 'Baufehler: doom ist nicht dynamisch gegen ld-musl gelinkt.' >&2
    exit 1
}
needed=$(readelf -d doom | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 " ] || { echo "Baufehler: NEEDED '$needed', erwartet nur musl." >&2; exit 1; }

mkdir -p /output/files/usr/bin /output/files/usr/share/doom /output/files/usr/share/licenses/doom
cp doom /output/files/usr/bin/doom
cp "$wad" /output/files/usr/share/doom/freedoom1.wad
cp "$src/../LICENSE" /output/files/usr/share/licenses/doom/LICENSE-doomgeneric.txt
cp /tmp/s/freedoom-0.13.0/COPYING.txt /output/files/usr/share/licenses/doom/COPYING-freedoom.txt
cp /recipe/COPYING /output/files/usr/share/licenses/doom/COPYING-zehos
