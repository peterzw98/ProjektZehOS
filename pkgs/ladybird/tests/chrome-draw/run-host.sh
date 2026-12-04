#!/bin/sh
# Hosttest und Hostmessung fuer ChromeDraw.h, ChromeIcons.h und ChromeBar.h (N7-B1) und ChromeSearch.h (N7-B3). Die Header werden aus
# ui-zehos-5-leiste.patch, ui-zehos-6-seiten.patch (N7-B2b) und ui-zehos-6-suche.patch (N7-B3) gezogen, damit Test und Ladybird-Bau dieselbe Quelle haben. Aufruf: run-host.sh [bench-runden]
set -eu
here=$(cd "$(dirname "$0")" && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
git -C "$tmp" init -q
git -C "$tmp" apply --include='UI/ZehOS/ChromeDownloads.h' "$here/../../patches/ui-zehos-9-downloads.patch"
git -C "$tmp" apply --include='UI/ZehOS/ChromeDraw.h' --include='UI/ZehOS/ChromeIcons.h' --include='UI/ZehOS/ChromeBar.h' \
  "$here/../../patches/ui-zehos-5-leiste.patch"
git -C "$tmp" apply --include='UI/ZehOS/ChromeDraw.h' "$here/../../patches/ui-zehos-6-seiten.patch"
git -C "$tmp" apply --include='UI/ZehOS/ChromeSearch.h' "$here/../../patches/ui-zehos-6-suche.patch"
cxx=${CXX:-g++}
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-downloads.cpp" -o "$tmp/test-downloads"
"$tmp/test-downloads"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test.cpp" -o "$tmp/test"
"$tmp/test"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-bar.cpp" -o "$tmp/test-bar"
"$tmp/test-bar"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-search.cpp" -o "$tmp/test-search"
"$tmp/test-search"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/bench.cpp" -o "$tmp/bench"
"$tmp/bench" - "${1:-200}"
