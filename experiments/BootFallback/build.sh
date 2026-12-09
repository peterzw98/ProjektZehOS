#!/usr/bin/env bash
# Baut das Vorschaltprogramm N4. Aufruf: build.sh <ausgabe.efi> [-DN4_TIMER] [-DN4_TCO] [-DN4_PER_SLOT] [-DN4_NO_FIRMWARE_WATCHDOG] [-DN4_SECONDS=<s>]
# Braucht nur clang und lld-link (keine gnu-efi, keine libc).
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
out=$1; shift
object=$(mktemp --suffix=.obj); trap 'rm -f "$object"' EXIT
seconds=-DN4_SECONDS=120; for o in "$@"; do case $o in -DN4_SECONDS=*) seconds=$o;; esac; done
options=(); for o in "$@"; do case $o in -DN4_SECONDS=*) ;; *) options+=("$o");; esac; done
clang --target=x86_64-unknown-windows -std=c17 -O2 -Wall -Wextra -Werror -Wno-unused-function -ffreestanding -fshort-wchar -mno-red-zone \
  -mno-stack-arg-probe -fno-stack-protector "$seconds" "${options[@]}" -c "$here/bootfallback.c" -o "$object"
# /Brepro: ohne Zeitstempel, zwei Bauten sind bytegleich
lld-link /subsystem:efi_application /entry:efi_main /nodefaultlib /Brepro /out:"$out" "$object"
