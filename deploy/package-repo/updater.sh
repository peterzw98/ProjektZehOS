#!/bin/sh
# Haelt das ausgelieferte Paketrepository auf dem Stand eines Git-Branches mit signierten Paketen (Layout wie von
# scripts/build-package.py). Jeder Stand wird vollstaendig in releases/<commit> ausgepackt und erst dann ueber den
# Symlink "current" veroeffentlicht, den nginx ausliefert. Zwei Abrufe koennen einen Wechsel ueberschneiden.
# ZehOS prueft Signaturen selbst. Der vorige Stand bleibt auf der Platte.
set -eu
: "${PACKAGES_GIT_URL:?PACKAGES_GIT_URL fehlt (siehe .env.example)}"
branch=${PACKAGES_BRANCH:-packages}
interval=${PACKAGES_INTERVAL_SECONDS:-300}
case "$#:${1:-}" in
    0:|1:--once) ;;
    *) echo 'Aufruf: updater.sh [--once]' >&2; exit 2 ;;
esac
root=${PACKAGES_ROOT:-/srv/zehos-packages}
mkdir -p "$root"
# blobs/ gehoert dem Benutzer 101 von ingest und nginx (Container "upload"); nur der updater legt es als root an.
mkdir -p "$root/blobs"; chown 101:101 "$root/blobs" 2>/dev/null || true
root=$(cd "$root" && pwd -P)
[ "$root" != / ] || { echo 'Ungueltiges Paketverzeichnis: /' >&2; exit 2; }
clone=$root/.git-clone
releases=$root/releases

# Ergaenzt fehlende grosse Dateien aus blobs/<sha256> (siehe docs/PACKAGE_FORMAT.md, "Server und Prüfstand").
# Die Pfade stehen in Manifesten, die der Updater nicht prueft: Nur relative Pfade ohne "." und ".." sind erlaubt.
blob_path_ok() {
    case $1 in
        ''|/*|*//*|.|..|./*|../*|*/.|*/..|*/./*|*/../*) return 1 ;;
    esac
}

# Aufruf: add_blob <basis> <sha256> <bytes> <relativer-pfad>. Eine Datei, die der Branch enthaelt, gilt immer.
add_blob() (
    base=$1 sha=$2 bytes=$3 rel=$4
    if ! blob_path_ok "$rel"; then echo "Ungueltiger Pfad im Manifest: $rel" >&2; exit 1; fi
    case $sha in *[!0-9a-f]*) sha= ;; esac
    case $bytes in ''|*[!0-9]*) sha= ;; esac
    if [ ${#sha} -ne 64 ]; then echo "Ungueltige Blob-Zeile fuer $rel" >&2; exit 1; fi
    dest=$base/$rel
    if [ -e "$dest" ] || [ -L "$dest" ]; then exit 0; fi
    blob=$root/blobs/$sha
    if [ ! -f "$blob" ] || [ -L "$blob" ]; then echo "Blob fehlt: $sha ($rel)" >&2; exit 1; fi
    size=$(wc -c < "$blob") || exit 1
    if [ "$size" -ne "$bytes" ]; then echo "Blob $sha hat $size statt $bytes Bytes ($rel)" >&2; exit 1; fi
    mkdir -p "$(dirname "$dest")" || exit 1
    # Ein Symlink im ausgepackten Branch darf die Datei nicht aus dem Stand hinausleiten.
    real=$(cd "$(dirname "$dest")" && pwd -P) && realbase=$(cd "$base" && pwd -P) || exit 1
    case $real/ in "$realbase"/*) ;; *) echo "Pfad verlaesst den Stand: $rel" >&2; exit 1 ;; esac
    # Harter Link (gleiches Volume); sonst Kopie.
    ln "$blob" "$dest" 2>/dev/null || cp "$blob" "$dest" || exit 1
)

complete_blobs() {
    stage=$1 list=$2
    find "$stage" -mindepth 3 -maxdepth 3 -type f -name manifest ! -path "$stage/sources/*" > "$list" || return 1
    while IFS= read -r manifest; do
        while IFS=' ' read -r first bytes rel; do
            case $first in exec=*|file=*) add_blob "$(dirname "$manifest")/files" "${first#*=}" "$bytes" "$rel" || return 1 ;; esac
        done < "$manifest"
    done < "$list"
    [ -d "$stage/sources" ] || return 0
    find "$stage/sources" -mindepth 2 -maxdepth 2 -type f -name BLOBS > "$list" || return 1
    while IFS= read -r blobs; do
        while IFS=' ' read -r sha bytes rel; do
            [ -n "$sha" ] || continue
            add_blob "$(dirname "$blobs")" "$sha" "$bytes" "$rel" || return 1
        done < "$blobs"
    done < "$list"
}

publish_release() (
    commit=$1
    staging=$(mktemp -d "$root/.publish.XXXXXX") || exit 1
    trap 'rm -rf -- "$staging"' 0
    trap 'exit 1' HUP INT TERM
    mkdir "$staging/release" || exit 1
    # Beide Programme einzeln pruefen. Eine Pipeline ohne pipefail kann ein unvollstaendiges Archiv uebersehen.
    git -C "$clone" archive -o "$staging/archive.tar" "$commit" &&
        tar -xf "$staging/archive.tar" -C "$staging/release" || exit 1
    catalog=$staging/release/catalog2
    signature=$catalog.sig
    if [ -e "$catalog" ] || [ -L "$catalog" ] || [ -e "$signature" ] || [ -L "$signature" ]; then
        if [ ! -f "$catalog" ] || [ -L "$catalog" ] || [ ! -s "$catalog" ] ||
            [ ! -f "$signature" ] || [ -L "$signature" ] || [ ! -s "$signature" ]; then
            echo 'catalog2 und catalog2.sig muessen als nichtleeres Dateipaar vorliegen.' >&2
            exit 1
        fi
    elif [ -e "$root/current/catalog2" ] || [ -e "$root/current/catalog2.sig" ]; then
        echo 'Ein aktiver v2-Katalog darf nicht durch einen reinen v1-Stand ersetzt werden.' >&2
        exit 1
    fi
    complete_blobs "$staging/release" "$staging/blobs.list" || exit 1
    target=$releases/$commit
    [ -d "$target" ] || mv -T "$staging/release" "$target" || exit 1
    previous=$(readlink "$root/current" 2>/dev/null || true)
    # Beide Pfade liegen auf demselben Volume. mv -T ersetzt den Link ueber rename.
    ln -s "releases/$commit" "$staging/current" && mv -Tf "$staging/current" "$root/current" || exit 1
    echo "Paketrepository veroeffentlicht: $commit"
    for old in "$releases"/*; do
        name=releases/$(basename "$old")
        [ "$name" = "releases/$commit" ] || [ "$name" = "$previous" ] || rm -rf "$old"
    done
    git -C "$clone" gc -q --prune=now || true
)

sync_release() {
    # Je Repository laeuft ein Updater. SIGKILL kann den Trap des vorigen Versuchs umgehen.
    for orphan in "$root"/.publish.*; do
        [ -d "$orphan" ] && [ ! -L "$orphan" ] || continue
        rm -rf -- "$orphan" || return 1
    done
    if [ ! -d "$clone/.git" ]; then
        rm -rf "$clone"
        git clone -q --branch "$branch" --depth 1 "$PACKAGES_GIT_URL" "$clone" || return 1
    elif ! git -C "$clone" fetch -q --depth 1 origin "$branch" || ! git -C "$clone" reset -q --hard FETCH_HEAD; then
        return 1
    fi
    commit=$(git -C "$clone" rev-parse HEAD) || return 1
    [ "$(readlink "$root/current" 2>/dev/null || true)" = "releases/$commit" ] || publish_release "$commit"
}

mkdir -p "$releases"
while true; do
    if sync_release; then
        [ "${1:-}" != --once ] || exit 0
    else
        echo 'Paketrepository konnte nicht aktualisiert werden; bisheriger Stand bleibt.' >&2
        [ "${1:-}" != --once ] || exit 1
    fi
    sleep "$interval"
done
