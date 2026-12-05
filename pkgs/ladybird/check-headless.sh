#!/bin/bash
set -euo pipefail

if [[ $# != 1 ]]; then
    echo "Aufruf: $0 <Ladybird-Arbeitsordner im Builder>" >&2
    exit 2
fi

work=$(realpath -- "$1")
build="$work/build"
sysroot="$work/sysroot"
vcpkg="$build/vcpkg_installed/x64-linux"
loader="$sysroot/lib/ld-musl-x86_64.so.1"
targets=(AudioServer Compositor Hub ImageDecoder MediaServer RequestServer SystemProbe
    VideoDecoderServer WebContent WebDriver WebRTCClient js)
# Das Fenster-Frontend entsteht nur mit N6_WITH_ZEHOS_FRONTEND=1 und linkt dieselben statischen Archive mit.
if grep -Eq '^ENABLE_ZEHOS_FRONTEND:[A-Z]+=ON$' "$build/CMakeCache.txt"; then
    targets+=(ladybird-zehos)
fi
tmp=$(mktemp -d)
trap 'rm -f -- "$tmp/archives" "$tmp/deps" "$tmp/ffmpeg" "$tmp/ffmpeg.o"; rmdir -- "$tmp"' EXIT
# musl zeigt für seine eigene libc den ELF-Interpreterpfad an. Beide Loader müssen bytegleich sein.
cmp "$loader" /lib/ld-musl-x86_64.so.1

for target in "${targets[@]}"; do
    elf="$build/bin/$target"
    printf '\n== %s ==\n' "$target"
    sha256sum "$elf"
    readelf -l "$elf" | grep -F '[Requesting program interpreter: /lib/ld-musl-x86_64.so.1]'
    dynamic=$(readelf -d "$elf")
    if grep -Eq 'RPATH|RUNPATH' <<< "$dynamic"; then
        echo "Unerwarteter ELF-Suchpfad: $target" >&2
        exit 1
    fi

    # Den musl-Loader aus dem Sysroot verwenden und auch seine Fallback-Pfade prüfen.
    dependencies=$("$loader" --library-path "$sysroot/usr/lib:$sysroot/lib" --list "$elf")
    printf '%s\n' "$dependencies"
    if grep -Eiq 'lib(Qt|dwarf|drm|vulkan|ncursesw)|not found|Error loading' <<< "$dependencies"; then
        echo "Unerwartete Laufzeitbibliothek: $target" >&2
        exit 1
    fi
    awk -v root="$sysroot/" '
        $1 == "libc.musl-x86_64.so.1" && $3 == "/lib/ld-musl-x86_64.so.1" { next }
        $2 == "=>" && index($3, root "usr/lib/") != 1 && index($3, root "lib/") != 1 {
            print "Abhaengigkeit ausserhalb Sysroot: " $0 > "/dev/stderr"; bad = 1
        }
        END { exit bad }
    ' <<< "$dependencies"
    if [[ "$target" == RequestServer ]]; then
        for library in libcurl.so.4 libssl.so.3 libcrypto.so.3; do
            grep -F "$library => $sysroot/usr/lib/$library" <<< "$dependencies"
        done
    fi

    link=$(ninja -C "$build" -t commands "$target" | tail -n 1)
    if [[ "$link" == *libdwarf.a* || "$link" == *libcpptrace.a* ]]; then
        echo "Unerwartetes statisches Archiv: $target" >&2
        exit 1
    fi
    tr ' ' '\n' <<< "$link" |
        awk -v target="$target" '
            /(^|\/)vcpkg_installed\/x64-linux\/.*\.a$/ {
                sub(/^.*vcpkg_installed\/x64-linux\//, "")
                print target "\t" $0
            }
        ' >> "$tmp/archives"
done

ninja -C "$build" -t deps > "$tmp/deps"
headers=$(awk '/\/curl\/curl\.h$/ { print $1 }' "$tmp/deps" | sort -u)
test "$headers" = "$sysroot/usr/include/curl/curl.h"
printf '\ncurl-Header %s\n' "$headers"
printf '\nELF-Ziele %s\n' "${#targets[@]}"
printf 'Statische vcpkg-Archive je Ziel\n'
sort -u "$tmp/archives"

python3 - "$work" "$tmp/archives" <<'PY'
from hashlib import sha256
from pathlib import Path
import sys
import tomllib

work = Path(sys.argv[1])
archives = {row.split("\t")[1] for row in Path(sys.argv[2]).read_text().splitlines()}
installed = work / "build/vcpkg_installed"
owners = {}
for metadata in sorted((installed / "vcpkg/info").glob("*_x64-linux.list")):
    port = metadata.name.split("_", 1)[0]
    for path in metadata.read_text().splitlines():
        if path.removeprefix("x64-linux/") in archives:
            owners[path.removeprefix("x64-linux/")] = port
if set(owners) != archives or not archives:
    raise SystemExit(f"Archive ohne vcpkg-Port: {sorted(archives - set(owners))}")
ports = sorted(set(owners.values()))
print(f"\n{len(archives)} statische vcpkg-Archive aus {len(ports)} Ports")
for port in ports:
    notice = installed / "x64-linux/share" / port / "copyright"
    print(port, sha256(notice.read_bytes()).hexdigest(), sep="\t")

crates = sorted((work / "vendor-bundle/vendor").glob("*/Cargo.toml"))
if not crates:
    raise SystemExit("Keine Cargo-Vendor-Daten")
print(f"\n{len(crates)} vendorte Crates mit Lizenzangaben")
for manifest in crates:
    package = tomllib.loads(manifest.read_text(encoding="utf-8"))["package"]
    license_info = package.get("license") or package.get("license-file")
    if not license_info:
        raise SystemExit(f"Lizenzangabe fehlt: {manifest.parent.name}")
    print(package["name"], package["version"], license_info, sep="\t")
PY

# Die konfigurierte Lizenz direkt aus dem Archiv lesen, das von Ladybird gelinkt wird.
cc -x c -I"$vcpkg/include" -c -o "$tmp/ffmpeg.o" - <<'C'
#include <libavutil/avutil.h>
#include <stdio.h>
int main(void)
{
    puts(avutil_license());
    puts(avutil_configuration());
    return 0;
}
C
cc -o "$tmp/ffmpeg" "$tmp/ffmpeg.o" "$vcpkg/lib/libavutil-ladybird.a" -lm -pthread
ffmpeg=$("$tmp/ffmpeg")
printf '\nFFmpeg-Lizenz und Konfiguration\n%s\n' "$ffmpeg"
grep -q '^LGPL version 2\.1 or later$' <<< "$ffmpeg"
grep -q -- '--disable-vulkan' <<< "$ffmpeg"
if grep -Eq -- '--enable-(gpl|version3|nonfree)([[:space:]]|$)' <<< "$ffmpeg"; then
    echo 'Unerwartete FFmpeg-Lizenzkonfiguration.' >&2
    exit 1
fi
