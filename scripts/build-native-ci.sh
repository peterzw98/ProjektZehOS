#!/bin/sh
# CI-Bau eines nativen Pakets (N5-K, K1-c): baut das Builder-Image im Lauf, traegt dessen lokalen Digest in eine
# Rezeptkopie ein und baut das Paket mit scripts/build-native-package.py. Nichts wird veroeffentlicht oder signiert.
# Lokal gebaute Images sind nicht bytegleich reproduzierbar; der Digest gilt deshalb nur fuer diesen Lauf und die
# eingecheckten Rezepte bleiben unveraendert (rechner: Platzhalter, netsurf: Digest des abgenommenen Baus).
# Aufruf: scripts/build-native-ci.sh <rechner|netsurf> <neuer Arbeitsordner>   (Podman, Arbeitsordner ohne Doppelpunkt)
# Ergebnis: <Arbeitsordner>/out (files/, manifest.toml, build-info.json) und <Arbeitsordner>/image.txt.
set -eu

[ $# -eq 2 ] || { echo "Aufruf: $0 <rechner|netsurf> <arbeitsordner>" >&2; exit 2; }
pkg=$1
work=$2
case $pkg in
    rechner|netsurf) ;;
    *) echo "Unbekanntes Paket: $pkg (rechner oder netsurf)" >&2; exit 2 ;;
esac
root=$(cd "$(dirname "$0")/.." && pwd)
[ ! -e "$work" ] || { echo "Arbeitsordner $work existiert schon." >&2; exit 2; }
mkdir -p "$work"
work=$(cd "$work" && pwd)

# Tag :ci, damit lokale Tags anderer Bauten (z. B. :n5f) nicht ueberschrieben werden.
digest_of() {
    d=$(podman image inspect --format '{{.Digest}}' "$1")
    printf '%s' "$d" | grep -Eqx 'sha256:[a-f0-9]{64}' || { echo "Kein Digest fuer $1: '$d'" >&2; exit 1; }
    printf '%s' "$d"
}

podman build --tag localhost/zehos-native-builder:ci "$root/deploy/native-builder"
image="localhost/zehos-native-builder@$(digest_of localhost/zehos-native-builder:ci)"
if [ "$pkg" = netsurf ]; then
    # Abgeleitetes Image (pkgs/netsurf/Containerfile) auf genau dem eben gebauten Basis-Image.
    podman build --pull=never --build-arg "ZEHOS_BUILDER_IMAGE=$image" \
        --tag localhost/zehos-netsurf-builder:ci "$root/pkgs/netsurf"
    image="localhost/zehos-netsurf-builder@$(digest_of localhost/zehos-netsurf-builder:ci)"
fi

# Rezeptkopie mit eigenem Digest; genau eine image-Zeile wird ersetzt.
cp -R "$root/pkgs/$pkg" "$work/recipe"
[ "$(grep -c '^image = ' "$work/recipe/package.toml")" = 1 ] || { echo "package.toml: genau eine image-Zeile erwartet." >&2; exit 1; }
sed -i "s|^image = .*|image = \"$image\"|" "$work/recipe/package.toml"
grep -qx "image = \"$image\"" "$work/recipe/package.toml" || { echo "Digest nicht eingetragen." >&2; exit 1; }
printf '%s\n' "$image" > "$work/image.txt"

python3 "$root/scripts/build-native-package.py" "$work/recipe" -o "$work/out" --runtime podman
echo "Paket $pkg gebaut mit $image"
