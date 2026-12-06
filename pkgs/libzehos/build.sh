#!/bin/sh
# ZehOS-Paket libzehos: libzehos.so.1 aus eigener Quelle (N3-D, Vertrag im N5-Plan).
set -eu
mkdir -p /tmp/b/zehos
cp /recipe/zehos.h /tmp/b/zehos/zehos.h
# libzehos.c bindet "zehos.h" neben sich ein (wie im Rezept), Programme <zehos/zehos.h>.
cp /recipe/zehos.h /recipe/libzehos.c /tmp/b/
cd /tmp/b
# Nur die zehn zehos_*-Funktionen (API 2) sind sichtbar (-fvisibility=hidden, API-Makro in libzehos.c).
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -fPIC -fvisibility=hidden -I. -c libzehos.c -o libzehos.o
gcc -shared -Wl,-soname,libzehos.so.1 -Wl,--as-needed -Wl,-z,relro,-z,now -o libzehos.so.1 libzehos.o
strip --strip-unneeded libzehos.so.1

readelf -d libzehos.so.1 | grep -q 'SONAME.*\[libzehos.so.1\]' || { echo 'Baufehler: SONAME fehlt.' >&2; exit 1; }
needed=$(readelf -d libzehos.so.1 | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 " ] || { echo "Baufehler: NEEDED '$needed', erwartet nur musl." >&2; exit 1; }
# _init/_fini kommen aus crti.o von musl.
symbols=$(nm -D --defined-only libzehos.so.1 | awk '$3 != "_init" && $3 != "_fini" { print $3 }' | sort | tr '\n' ' ')
[ "$symbols" = "zehos_clipboard_get zehos_clipboard_set zehos_close zehos_fullscreen zehos_open zehos_pointer_capture zehos_poll_event zehos_present zehos_present_indexed zehos_should_exit " ] ||
    { echo "Baufehler: exportierte Symbole '$symbols'." >&2; exit 1; }

mkdir -p /output/files/usr/lib
cp libzehos.so.1 /output/files/usr/lib/libzehos.so.1
# Lizenztext (LGPL-2.1, Text aus Debian /usr/share/common-licenses/LGPL-2.1); COPYING (scripts/tests/test_libzehos.py).
mkdir -p /output/files/usr/share/licenses/libzehos
cp /recipe/COPYING /output/files/usr/share/licenses/libzehos/COPYING
