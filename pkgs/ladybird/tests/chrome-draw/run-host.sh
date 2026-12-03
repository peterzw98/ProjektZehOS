#!/bin/sh
# Hosttest und Hostmessung fuer ChromeDraw.h (N7-B1). Der Header wird aus ui-zehos-5-leiste.patch gezogen,
# damit Test und Ladybird-Bau dieselbe Quelle haben. Aufruf: run-host.sh [bench-runden]
set -eu
here=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
git -C "$tmp" init -q
git -C "$tmp" apply --include='UI/ZehOS/ChromeDraw.h' "$here/../../patches/ui-zehos-5-leiste.patch"
cxx=${CXX:-g++}
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test.cpp" -o "$tmp/test"
"$tmp/test"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/bench.cpp" -o "$tmp/bench"
"$tmp/bench" - "${1:-200}"
