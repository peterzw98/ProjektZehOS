#!/bin/sh
# ZehOS-Paket musl-dev: Header und Startdateien aus dem Builder-Image (N3-D, Entscheidung 3).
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

pruefe_version musl-dev 1.2.6-r3
# libc.a bleibt draussen: das Sysroot linkt dynamisch gegen ld-musl.
kopiere_paket musl-dev "usr/include/*" "usr/lib/*.o" "usr/lib/libssp_nonshared.a" \
    "usr/lib/libcrypt.a" "usr/lib/libdl.a" "usr/lib/libm.a" "usr/lib/libpthread.a" \
    "usr/lib/libresolv.a" "usr/lib/librt.a" "usr/lib/libutil.a" "usr/lib/libxnet.a"
test -f "$OUT/usr/include/stdio.h" && test -f "$OUT/usr/lib/Scrt1.o"

# Lizenztext aus der Quelle (Pruefsumme in package.toml), nicht aus dem Image: Alpine liefert ihn nicht mit.
mkdir -p "$OUT/usr/share/licenses/musl-dev"
tar -xzf /sources/musl-1.2.6.tar.gz -O musl-1.2.6/COPYRIGHT > "$OUT/usr/share/licenses/musl-dev/COPYRIGHT"
test -s "$OUT/usr/share/licenses/musl-dev/COPYRIGHT"
