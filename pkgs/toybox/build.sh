#!/bin/sh
# ZehOS-Paket toybox 0.8.15: aus der Quelle, defconfig, dynamisch gegen musl (N3-D, Entscheidung 4).
set -eu

cd /tmp
tar -xzf /sources/toybox-0.8.15.tar.gz
cd toybox-0.8.15
# Die toybox-Skripte brauchen bash (im Image fest eingetragen).
make defconfig
make -j"$(nproc)" toybox

# Dynamisch gegen ld-musl, nicht statisch: sonst laedt der Gast eine zweite libc.
readelf -l toybox | grep -q 'Requesting program interpreter: /lib/ld-musl-x86_64.so.1' || {
    echo 'Baufehler: toybox ist nicht dynamisch gegen ld-musl gelinkt.' >&2
    exit 1
}

# Die Links im Manifest stammen aus commands.txt; weicht der Bau ab, muessen beide gemeinsam nachgezogen werden.
./toybox | tr ' ' '\n' | grep -v '^$' | sort > /tmp/gebaut.txt
tr -d '\r' < /recipe/commands.txt | grep -v '^$' | sort > /tmp/erwartet.txt
if ! cmp -s /tmp/gebaut.txt /tmp/erwartet.txt; then
    echo 'Baufehler: Befehlsliste weicht von commands.txt ab (- erwartet, + gebaut):' >&2
    diff /tmp/erwartet.txt /tmp/gebaut.txt >&2 || true
    exit 1
fi

mkdir -p /output/files/usr/bin
cp toybox /output/files/usr/bin/toybox
# Lizenztext (0BSD) aus derselben Quelle, Pruefsumme in package.toml.
mkdir -p /output/files/usr/share/licenses/toybox
cp LICENSE /output/files/usr/share/licenses/toybox/LICENSE
