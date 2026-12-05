#!/bin/bash
set -euo pipefail

if [[ $# != 2 || ! "$2" =~ ^[1-9][0-9]*$ ]]; then
    echo "Aufruf: $0 <vorbereiteter Arbeitsordner> <Baujobs>" >&2
    exit 2
fi

work=$(realpath -- "$1")
jobs=$2
src="$work/source"
build="$work/build"
toolchain="$work/project/deploy/native-builder/zehos-x86_64-linux-musl.cmake"
sysroot="$work/sysroot"
export HOME="$work/host-home"
export LADYBIRD_SOURCE_DIR="$src" LADYBIRD_MAIN_SOURCE_DIR="$src"
export VCPKG_ROOT="$src/Build/vcpkg-distribution" VCPKG_FORCE_SYSTEM_BINARIES=1
export CARGO_HOME="$work/vendor-bundle/.cargo" CARGO_NET_OFFLINE=true CARGO_BUILD_JOBS="$jobs"
export CARGO_TARGET_X86_64_UNKNOWN_LINUX_MUSL_LINKER=gcc
export RUSTFLAGS="-C link-arg=--sysroot=$sysroot -C link-arg=-B$sysroot/usr/lib -C link-arg=-L$sysroot/usr/lib"
export ZEHOS_SYSROOT="$sysroot"

frontend=OFF
jit=OFF
case ${ZEHOS_JS_JIT:-0} in
    0) ;;
    1) jit=ON ;;
    *) echo 'ZEHOS_JS_JIT muss 0 oder 1 sein.' >&2; exit 2 ;;
esac
targets=(AudioServer Compositor Hub ImageDecoder MediaServer RequestServer SystemProbe
    VideoDecoderServer WebContent WebDriver WebRTCClient js)
if [[ ${N6_WITH_ZEHOS_FRONTEND:-0} == 1 ]]; then
    frontend=ON
    targets+=(ladybird-zehos)
fi

mkdir -p "$build"
# Der Cache allein belegt nach einer reinen Konfiguration keinen erfolgreichen Bau.
mode_file="$build/zehos-js-jit-mode"
mode_temp=$(mktemp "$mode_file.XXXXXX")
printf '%s\n' pending > "$mode_temp"
mv -f -- "$mode_temp" "$mode_file"

cd "$src"
cmake --preset Distribution -S "$src" -B "$build" \
    -DVCPKG_MANIFEST_INSTALL=OFF -DVCPKG_TARGET_TRIPLET=x64-linux -DVCPKG_HOST_TRIPLET=x64-linux \
    -DVCPKG_INSTALLED_DIR="$build/vcpkg_installed" -DVCPKG_CHAINLOAD_TOOLCHAIN_FILE="$toolchain" \
    -DZEHOS_SYSROOT="$sysroot" -DLADYBIRD_CACHE_DIR="$work/cache" -DENABLE_NETWORK_DOWNLOADS=OFF \
    -DENABLE_GUI_TARGETS=ON -DENABLE_QT_FRONTEND=OFF -DENABLE_JS_JIT="$jit" -DBUILD_TESTING=OFF \
    -DENABLE_ZEHOS_FRONTEND="$frontend" \
    -DLADYBIRD_ENABLE_CCACHE=OFF -DLADYBIRD_ENABLE_LTO=OFF -DLADYBIRD_GENERATE_SYMBOL_FILES=OFF \
    -DLADYBIRD_ENABLE_CPPTRACE=OFF -DENABLE_INSTALL_FREEDESKTOP_FILES=OFF \
    -DBUILD_SHARED_LIBS=OFF -DCMAKE_SKIP_RPATH=ON \
    -DCMAKE_C_FLAGS_RELEASE='-O3 -DNDEBUG -ffunction-sections -fdata-sections' \
    -DCMAKE_CXX_FLAGS_RELEASE='-O3 -DNDEBUG -ffunction-sections -fdata-sections' \
    -DCMAKE_EXE_LINKER_FLAGS_RELEASE='-fuse-ld=gold -Wl,--gc-sections -Wl,--icf=safe' \
    -DLAGOM_LIBC_SUPPORTS_PACKED_RELATIVE_RELOCS=OFF \
    -Dpkgcfg_lib_LIBEDIT_ncurses:FILEPATH=/usr/lib/libncursesw.a \
    -DOPENSSL_SSL_LIBRARY:FILEPATH="$sysroot/usr/lib/libssl.so.3" \
    -DOPENSSL_CRYPTO_LIBRARY:FILEPATH="$sysroot/usr/lib/libcrypto.so.3" \
    -DOPENSSL_INCLUDE_DIR:PATH="$sysroot/usr/include"

# Das Linkziel prüfen, da vcpkg beim normalen find_package seine eigene curl-Bibliothek liefert.
link=$(ninja -C "$build" -t commands RequestServer | tail -n 1)
if [[ "$link" != *"$sysroot/usr/lib/libcurl.so.4"* || "$link" == *libcurl.a* ]]; then
    echo 'RequestServer muss die gemeinsame N5-C-libcurl linken.' >&2
    exit 1
fi

# N6-Größe: --gc-sections muss auf der WebContent-Linkzeile stehen (spart ca. 12 MiB, ABNAHME.md).
if [[ "$(ninja -C "$build" -t commands WebContent | tail -n 1)" != *--gc-sections* ]]; then
    echo 'WebContent-Linkzeile ohne --gc-sections.' >&2
    exit 1
fi
# Größenstufe 1 (SIZE-PLAN.md): Gold mit ICF und Function-Sections müssen wirklich greifen.
web_link=$(ninja -C "$build" -t commands WebContent | tail -n 1)
if [[ "$web_link" != *-fuse-ld=gold* || "$web_link" != *--icf=safe* ]]; then
    echo 'WebContent-Linkzeile ohne Gold und --icf=safe.' >&2
    exit 1
fi
# Im statischen Bau gibt es kein Ziel LibJS (ninja: unknown target), also eine LibJS-Objektdatei nehmen.
# Ziel-Liste erst in eine Variable, dann sed mit Here-String: keine Pipe, kein SIGPIPE unter pipefail.
js_targets=$(ninja -C "$build" -t targets all)
js_object=$(sed -nE '/^(.*LibJS(Objects)?\.dir\/.*\.cpp\.o): .*$/{s//\1/p;q}' <<<"$js_targets")
if [[ -z "$js_object" ]]; then
    echo 'Keine LibJS-Objektdatei im Ninja-Graphen gefunden.' >&2
    exit 1
fi
js_commands=$(ninja -C "$build" -t commands "$js_object")
if [[ "$js_commands" != *-ffunction-sections* ]]; then
    echo 'LibJS-Compilezeilen ohne -ffunction-sections.' >&2
    exit 1
fi

if [[ ${N6_CONFIGURE_ONLY:-0} == 1 ]]; then
    exit 0
fi

# Einzelprozess-Spitze und, falls verfügbar, Speichermaximum des Containers protokollieren.
rc=0
/usr/bin/time -v cmake --build "$build" --parallel "$jobs" --target "${targets[@]}" || rc=$?
if [[ -r /sys/fs/cgroup/memory.peak ]]; then
    cat /sys/fs/cgroup/memory.peak > "$build/memory-peak-bytes.txt"
fi
if [[ $rc == 0 ]]; then
    mode_temp=$(mktemp "$mode_file.XXXXXX")
    printf '%s\n' "$jit" > "$mode_temp"
    mv -f -- "$mode_temp" "$mode_file"
fi
exit "$rc"
