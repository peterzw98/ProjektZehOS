#!/bin/sh
# ZehOS-Paket rechner 2.0.0 (N5-D): Hosttest der Rechenlogik, dann dynamisch gegen musl, libzehos eingebunden.
set -eu
mkdir -p /tmp/b/zehos
cp /recipe/zehos.h /tmp/b/zehos/zehos.h
cp /recipe/zehos.h /recipe/libzehos.c /recipe/calc.c /recipe/calc.h /recipe/calc_test.c /recipe/app_native.c /tmp/b/
cd /tmp/b

# Dieselben Rechenfaelle wie die Wasm-Version, nativ im Builder.
gcc -std=c11 -O2 -Wall -Wextra -Werror -I. calc.c calc_test.c -lm -o calc_test
./calc_test

# -fvisibility=hidden: libzehos.c wird hier nur intern genutzt, nichts davon soll exportiert werden.
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -fvisibility=hidden -I. -ffile-prefix-map=/tmp/b=/rechner \
    calc.c app_native.c libzehos.c -lm -Wl,-z,relro,-z,now -o rechner
strip --strip-unneeded rechner

readelf -l rechner | grep -q 'Requesting program interpreter: /lib/ld-musl-x86_64.so.1' || {
    echo 'Baufehler: rechner ist nicht dynamisch gegen ld-musl gelinkt.' >&2
    exit 1
}
needed=$(readelf -d rechner | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 " ] || { echo "Baufehler: NEEDED '$needed', erwartet nur musl." >&2; exit 1; }

mkdir -p /output/files/usr/bin
cp rechner /output/files/usr/bin/rechner
mkdir -p /output/files/usr/share/licenses/rechner
cp /recipe/COPYING /output/files/usr/share/licenses/rechner/COPYING
