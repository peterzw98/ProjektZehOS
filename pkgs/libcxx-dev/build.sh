#!/bin/sh
# ZehOS-Paket libcxx-dev: libstdc++-Header aus GCC 15.2.0 im Builder-Image (N3-D, Entscheidung 2).
set -eu

# Gemeinsamer Teil (in jedes Rezept kopiert, weil build.sh nur das eigene Rezept sieht).
# Prueft die apk-Version im Image und kopiert Dateien eines apk-Pakets nach /output/files.
DB=/lib/apk/db/installed
OUT=/output/files

pruefe_version() {
    have=$(awk -v p="$1" '/^P:/ { n = substr($0, 3) } /^V:/ { if (n == p) print substr($0, 3) }' "$DB")
    if [ "$have" != "$2" ]; then
        echo "Baufehler: erwartet $1 $2, Image hat '${have}'" >&2
        exit 1
    fi
}

# kopiere_paket <apk> <Muster>...: alle regulaeren Dateien des Pakets, deren Pfad auf ein Muster passt.
# Symbolische Links uebernimmt das Manifest ([link]); die Bauausgabe darf nur regulaere Dateien enthalten.
kopiere_paket() {
    paket=$1
    shift
    awk -v p="$paket" '/^P:/ { n = substr($0, 3) } /^F:/ { d = substr($0, 3) } /^R:/ { if (n == p) print d "/" substr($0, 3) }' "$DB" |
    while IFS= read -r datei; do
        [ -L "/$datei" ] && continue
        for muster in "$@"; do
            # Muster sind absichtlich Globs (Aufrufargumente)
            # shellcheck disable=SC2254
            case "$datei" in
                $muster)
                    mkdir -p "$OUT/$(dirname "$datei")"
                    cp "/$datei" "$OUT/$datei"
                    break ;;
            esac
        done
    done
}

pruefe_version libstdc++-dev 15.2.0-r5
# Statische Archive (libstdc++.a, libsupc++.a, ...) bleiben draussen: das Sysroot linkt dynamisch.
kopiere_paket libstdc++-dev "usr/include/c++/*"
test -f "$OUT/usr/include/c++/15.2.0/vector"

# Lizenztexte aus der GCC-Quelle (Pruefsumme in package.toml): GPL-3.0 und GCC Runtime Library Exception 3.1.
# Entpacken ueber xz-utils wie im Containerfile (BusyBox tar -J scheitert an manchen Archiven).
mkdir -p "$OUT/usr/share/licenses/libcxx-dev"
xz -dc /sources/gcc-15.2.0.tar.xz | tar -xf - -C /tmp gcc-15.2.0/COPYING3 gcc-15.2.0/COPYING.RUNTIME
cp /tmp/gcc-15.2.0/COPYING3 /tmp/gcc-15.2.0/COPYING.RUNTIME "$OUT/usr/share/licenses/libcxx-dev/"
test -s "$OUT/usr/share/licenses/libcxx-dev/COPYING3" && test -s "$OUT/usr/share/licenses/libcxx-dev/COPYING.RUNTIME"
