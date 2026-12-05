#!/bin/sh
# ZehOS-Paket libzehos-dev: Header zehos/zehos.h und libzehos.a (N3-D, Vertrag im N5-Plan).
set -eu
mkdir -p /tmp/b/zehos
cp /recipe/zehos.h /tmp/b/zehos/zehos.h
# libzehos.c bindet "zehos.h" neben sich ein (wie im Rezept), Programme <zehos/zehos.h>.
cp /recipe/zehos.h /recipe/libzehos.c /tmp/b/
cd /tmp/b
# -fPIC, damit das Archiv auch in gemeinsame Bibliotheken (Ladybird-Dienste) gelinkt werden kann.
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -fPIC -fvisibility=hidden -I. -c libzehos.c -o libzehos.o
# Deterministisch (SOURCE_DATE_EPOCH, keine Zeitstempel und UIDs im Archiv).
ar rcD libzehos.a libzehos.o
# Header muss allein, als C und als C++, uebersetzen.
printf '#include <zehos/zehos.h>\nint main(void) { return ZEHOS_API_VERSION - 1; }\n' > h.c
gcc -std=c11 -Wall -Wextra -Werror -I. -c h.c -o h.o
g++ -std=c++17 -Wall -Wextra -Werror -I. -x c++ -c h.c -o hpp.o

mkdir -p /output/files/usr/include/zehos /output/files/usr/lib
cp zehos/zehos.h /output/files/usr/include/zehos/zehos.h
cp libzehos.a /output/files/usr/lib/libzehos.a
# Lizenztext (LGPL-2.1, Text aus Debian /usr/share/common-licenses/LGPL-2.1); COPYING (scripts/tests/test_libzehos.py).
mkdir -p /output/files/usr/share/licenses/libzehos-dev
cp /recipe/COPYING /output/files/usr/share/licenses/libzehos-dev/COPYING
