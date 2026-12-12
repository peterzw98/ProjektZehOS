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
git -C "$tmp" apply --include='UI/ZehOS/ChromeTabs.h' "$here/../../patches/ui-zehos-7-tabs.patch"
cxx=${CXX:-g++}
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-downloads.cpp" -o "$tmp/test-downloads"
"$tmp/test-downloads"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test.cpp" -o "$tmp/test"
"$tmp/test"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-bar.cpp" -o "$tmp/test-bar"
"$tmp/test-bar"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-search.cpp" -o "$tmp/test-search"
"$tmp/test-search"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-tabs.cpp" -o "$tmp/test-tabs"
"$tmp/test-tabs"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/bench.cpp" -o "$tmp/bench"
"$tmp/bench" - "${1:-200}"
git -C "$tmp" apply --include='UI/ZehOS/ChromeBookmarks.h' "$here/../../patches/ui-zehos-8-lesezeichen.patch"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-bookmarks.cpp" -o "$tmp/test-bookmarks"
"$tmp/test-bookmarks"
# N7-B Paket 1: Zoom-Pille und Dunkel-Schalter brauchen die ChromeBar.h nach allen Leisten-Patches.
git -C "$tmp" apply --include='UI/ZehOS/ChromeBar.h' "$here/../../patches/ui-zehos-6-suche.patch"
git -C "$tmp" apply --include='UI/ZehOS/ChromeBar.h' "$here/../../patches/ui-zehos-8-lesezeichen.patch"
git -C "$tmp" apply --include='UI/ZehOS/ChromeBar.h' "$here/../../patches/ui-zehos-9-downloads.patch"
git -C "$tmp" apply --include='UI/ZehOS/ChromeBar.h' "$here/../../patches/ui-zehos-10-zoom-dunkel-neuer-tab.patch"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-zoom.cpp" -o "$tmp/test-zoom"
"$tmp/test-zoom"
# N7-B Paket 6: Zwischenablage der Adresszeile und Vollbild-Ausblendung (ChromeBar.h nach Patch 11).
git -C "$tmp" apply --include='UI/ZehOS/ChromeBar.h' "$here/../../patches/ui-zehos-11-zwischenablage-vollbild.patch"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-clipboard.cpp" -o "$tmp/test-clipboard"
"$tmp/test-clipboard"
# N7-B Paket 3: Einstellungen (ChromeSettings.h) und Menue-Knopf (ChromeBar.h nach Patch 12).
git -C "$tmp" apply --include='UI/ZehOS/ChromeBar.h' --include='UI/ZehOS/ChromeSettings.h' "$here/../../patches/ui-zehos-12-einstellungen.patch"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-settings.cpp" -o "$tmp/test-settings"
"$tmp/test-settings"
# ui-zehos-14: Verlauf (ChromeHistoryRules.h); das Aufraeum-SQL laeuft gegen SQLite aus Python.
git -C "$tmp" apply --include='UI/ZehOS/ChromeHistoryRules.h' "$here/../../patches/ui-zehos-14-verlauf.patch"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" "$here/test-history.cpp" -o "$tmp/test-history"
"$tmp/test-history"
python3 "$here/test-history-prune.py" "$tmp/test-history"
# #1029: Eingabepuffer des Frontends (InputBatch.h aus Patch 20) mit dem zehos.h aus pkgs/libzehos.
git -C "$tmp" apply --include='UI/ZehOS/InputBatch.h' "$here/../../patches/ui-zehos-20-eingabe-rueckstau.patch"
mkdir -p "$tmp/include/zehos"
cp "$here/../../../libzehos/zehos.h" "$tmp/include/zehos/zehos.h"
"$cxx" -std=c++20 -O2 -Wall -Wextra -Werror -I"$tmp/UI/ZehOS" -I"$tmp/include" "$here/test-input.cpp" -o "$tmp/test-input"
"$tmp/test-input"
# #1173: Skalierung der Videoebenen (PlaneScaler.h aus Patch 22), mit und ohne SSSE3 dieselbe Pruefsumme.
git -C "$tmp" apply --include='Libraries/LibGfx/PlaneScaler.h' "$here/../../patches/ui-zehos-22-video-zielgroesse.patch"
for arch in x86-64 x86-64-v2; do
  "$cxx" -std=c++20 -O2 -march=$arch -Wall -Wextra -Werror -I"$tmp/Libraries/LibGfx" "$here/test-plane-scaler.cpp" -o "$tmp/test-plane-scaler"
  "$tmp/test-plane-scaler"
done
