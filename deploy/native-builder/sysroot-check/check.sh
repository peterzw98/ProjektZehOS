#!/bin/sh
# N3-D-Abnahme: baut ein unveraendertes CMake- und ein unveraendertes Cargo-Projekt gegen /sysroot,
# prueft per Linker-Map, dass jede Eingabe aus Sysroot, Compiler oder Rust-Toolchain stammt, startet beide
# mit ld-musl und den Bibliotheken des Sysroots und schreibt das Protokoll nach /out/protokoll.txt.
# Start (netzlos, schreibgeschuetzt) siehe deploy/native-builder/README.md.
set -eu
S=/sysroot
P=/out/protokoll.txt
GCCDIR=/usr/lib/gcc/x86_64-alpine-linux-musl/15.2.0
exec 3>"$P"
log() { printf '%s\n' "$*" >&3; }

# Jede Linker-Eingabe muss aus dem Sysroot, aus GCCs eigenem Verzeichnis (crtbegin, libgcc.a), der Rust-Toolchain
# oder dem Bauordner kommen; eine Bibliothek aus /usr/lib oder /lib des Images waere ein Loch im Sysroot.
pruefe_map() {
    log "== Linker-Eingaben $1"
    grep '^LOAD ' "$2" | while read -r _ pfad; do
        # Relative Eingaben (CMake-Objekte) beziehen sich auf den Bauordner ($3).
        case "$pfad" in /*) ;; *) pfad="${3:-/tmp}/$pfad" ;; esac
        # rustc loescht seine Hilfsobjekte (symbols.o) nach dem Linken; sie liegen im Bauordner unter /tmp.
        if [ ! -e "$pfad" ]; then
            case "$pfad" in /tmp/*) log "$pfad (temporaer, geloescht)"; continue ;; esac
        fi
        echht=$(readlink -f "$pfad") || { echo "Fehler: Linker-Eingabe nicht gefunden: $pfad" >&2; exit 1; }
        log "$pfad -> $echht"
        case "$echht" in
            "$S"/*|"$GCCDIR"/*|/opt/rust/lib/rustlib/*|/tmp/*) ;;
            *) echo "Fehler: Linker-Eingabe ausserhalb des Sysroots: $pfad ($echht)" >&2; exit 1 ;;
        esac
    done
}

log "== Werkzeuge"
gcc --version | head -n1 >&3
rustc -V >&3
cargo -V >&3
cmake --version | head -n1 >&3
log "== Sysroot-Bibliotheken (sha256)"
(cd "$S" && sha256sum lib/ld-musl-x86_64.so.1 usr/lib/libstdc++.so.6.0.34 usr/lib/libgcc_s.so.1 usr/lib/libzehos.so.1) >&3

cp -r /check/sysroot-check/cpp /check/sysroot-check/rust /tmp/

# CMake: Projekt unveraendert, nur Toolchain-Datei und Map-Datei als Aufrufparameter. Die Map ueber *_RELEASE,
# weil CMAKE_EXE_LINKER_FLAGS die Linkerflags der Toolchain-Datei (*_INIT) ersetzen wuerde.
cmake -G Ninja -S /tmp/cpp -B /tmp/cpp-build -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_TOOLCHAIN_FILE=/check/zehos-x86_64-linux-musl.cmake -DZEHOS_SYSROOT="$S" \
    -DCMAKE_EXE_LINKER_FLAGS_RELEASE="-Wl,-Map=/tmp/cpp.map"
cmake --build /tmp/cpp-build -v
log "== C++-Suchpfade"
echo | g++ --sysroot="$S" -nostdinc++ -isystem "$S/usr/include/c++/15.2.0" \
    -isystem "$S/usr/include/c++/15.2.0/x86_64-alpine-linux-musl" -xc++ -E -v - 2>&1 >/dev/null |
    sed -n '/search starts here/,/End of search list/p' >&3
pruefe_map cpp /tmp/cpp.map /tmp/cpp-build

# Cargo: Projekt unveraendert, Ziel und Linker nur ueber die Umgebung.
export CARGO_TARGET_X86_64_UNKNOWN_LINUX_MUSL_LINKER=gcc
export RUSTFLAGS="-C target-feature=-crt-static -C link-self-contained=no -C link-arg=--sysroot=$S -C link-arg=-B$S/usr/lib -C link-arg=-L$S/usr/lib -C link-arg=-L$S/lib -C link-arg=-Wl,-Map=/tmp/rust.map"
(cd /tmp/rust && cargo build --release --offline --target x86_64-unknown-linux-musl)
pruefe_map rust /tmp/rust.map

# C gegen libzehos: Header aus usr/include/zehos, Bibliothek ueber den Linkernamen libzehos.so (Paket libzehos-dev).
gcc --sysroot="$S" -B"$S/usr/lib" -L"$S/usr/lib" -L"$S/lib" -Wl,-rpath-link,"$S/usr/lib" -O2 -Wall -Werror \
    -o /tmp/c-zehos /check/sysroot-check/c-zehos/main.c -lzehos -Wl,-Map=/tmp/c-zehos.map
pruefe_map c-zehos /tmp/c-zehos.map
readelf -d /tmp/c-zehos | grep -q 'NEEDED.*\[libzehos.so.1\]' || { echo 'Fehler: c-zehos braucht libzehos.so.1 nicht.' >&2; exit 1; }

for bin in /tmp/c-zehos /tmp/cpp-build/sysroot-check-cpp /tmp/rust/target/x86_64-unknown-linux-musl/release/sysroot-check-rust; do
    log "== $(basename "$bin")"
    readelf -l "$bin" | grep 'program interpreter' >&3
    readelf -d "$bin" | grep -E 'NEEDED|RPATH|RUNPATH' >&3 || true
    # Start ueber ld-musl des Sysroots mit dessen Bibliotheken, nicht ueber die des Images.
    "$S/lib/ld-musl-x86_64.so.1" --library-path "$S/usr/lib:$S/lib" "$bin" >&3
    sha256sum "$bin" >&3
done
log "== Ergebnis: bestanden"
echo "sysroot-check bestanden, Protokoll $P"
