#!/bin/bash
# Prueft den LibJS-Flagblock aus build-headless.sh gegen ein Fake-ninja:
# statischer Bau ohne Ziel LibJS, Flags aus einer Objektdatei.
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
# Block = Kommentar bis zum zweiten fi (beide Pruefungen)
block=$(awk '/^# Im statischen Bau gibt es kein Ziel LibJS/{p=1} p{print} p&&/^fi$/{n++; if(n==2) exit}' "$here/build-headless.sh")
[[ -n "$block" ]] || { echo 'Block nicht gefunden' >&2; exit 1; }
mkdir "$tmp/bin"
cat > "$tmp/bin/ninja" <<'N'
#!/bin/bash
case "$*" in
  *"-t targets all") printf '%s\n' "Libraries/LibJS/CMakeFiles/${FAKE_DIR:-LibJSObjects}.dir/Runtime/Value.cpp.o: CXX_COMPILER" 'Libraries/LibJS/CMakeFiles/LibJSObjects.dir/Console.cpp.o: CXX_COMPILER' 'libjs.a: CXX_STATIC_LIBRARY_LINKER' ;;
  *"-t commands LibJS") echo 'ninja: error: unknown target LibJS' >&2; exit 1 ;;
  "-C "*" -t commands Libraries/LibJS/CMakeFiles/${FAKE_DIR:-LibJSObjects}.dir/Runtime/Value.cpp.o") echo "c++ ${FAKE_FLAGS:--ffunction-sections} -c x.cpp" ;;
  *"-t targets all"*) ;;
esac
N
chmod +x "$tmp/bin/ninja"
run() { PATH="$tmp/bin:$PATH" bash -c "set -euo pipefail; build=/x; $block"; }
run
FAKE_DIR=LibJS run
if FAKE_FLAGS=-O2 run 2>/dev/null; then echo 'FAIL: fehlende Flags nicht erkannt' >&2; exit 1; fi
echo 'libjs-flags-test: ok'
