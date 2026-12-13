#!/bin/sh
# Uebernahme hochgeladener Blobs: prueft jede Datei aus INCOMING_DIR und legt sie unter blobs/<sha256> ab.
# Laeuft getrennt von nginx (Sicherheitsanforderung S4/S5/S10 in docs/superpowers/plans/2026-12-09-pakete-ap-p1-grosse-dateien-server.md):
# nginx darf nur in INCOMING_DIR schreiben, nur dieses Programm schreibt nach blobs/. Ein vorhandener Blob wird nie ueberschrieben.
set -eu
case "$#:${1:-}" in
    0:|1:--once) ;;
    *) echo 'Aufruf: ingest.sh [--once]' >&2; exit 2 ;;
esac
root=${PACKAGES_ROOT:-/srv/zehos-packages}
incoming=${INCOMING_DIR:-$root/blobs/.incoming}
max=${UPLOAD_MAX_BYTES:-1181116006}
min_age=${INGEST_MIN_AGE_SECONDS:-5}
stale=${INGEST_STALE_SECONDS:-86400}
interval=${INGEST_INTERVAL_SECONDS:-10}
for n in "$max" "$min_age" "$stale" "$interval"; do
    case $n in ''|*[!0-9]*) echo 'Ungueltige Zahl in der Umgebung.' >&2; exit 2 ;; esac
done
mkdir -p "$root/blobs" "$incoming"
blobs=$(cd "$root/blobs" && pwd -P)

log() { echo "ingest: $*" >&2; }

# Alter in Sekunden nach ctime (%Z, BusyBox und GNU): Die mtime setzt nginx-dav aus dem Date-Header des Clients, die ctime nicht.
# Ein negatives Alter (Uhr zurueckgestellt) gilt als sehr alt, damit nichts dauerhaft im RAM-tmpfs liegen bleibt.
age() { a=$(( $(date +%s) - $(stat -c %Z -- "$1") )); [ "$a" -ge 0 ] || a=$((stale + 1)); echo "$a"; }

take() {
    f=$1 name=$(basename "$1")
    if [ -L "$f" ] || [ ! -f "$f" ]; then rm -f -- "$f"; log "keine gewoehnliche Datei, geloescht: $name"; return 0; fi
    a=$(age "$f") || return 0
    if [ "$a" -gt "$stale" ]; then rm -f -- "$f"; log "aelter als ${stale}s, geloescht: $name"; return 0; fi
    # Noch im Wachstum oder gerade fertig: spaeter wieder ansehen.
    if [ "$a" -lt "$min_age" ]; then return 0; fi
    case $name in *[!0-9a-f]*) name= ;; esac
    if [ ${#name} -ne 64 ]; then rm -f -- "$f"; log "Name ist kein SHA-256, geloescht"; return 0; fi
    # Zuerst auf das Volume der Blobs kopieren und die Kopie pruefen: Was geprueft wird, ist auch das, was abgelegt wird.
    tmp=$(mktemp "$blobs/.ingest.XXXXXX") || return 1
    if ! cp -- "$f" "$tmp"; then rm -f -- "$tmp"; log "Kopieren fehlgeschlagen: $name"; return 1; fi
    size=$(wc -c < "$tmp")
    if [ "$size" -gt "$max" ]; then rm -f -- "$tmp" "$f"; log "zu gross ($size Bytes), geloescht: $name"; return 0; fi
    sum=$(sha256sum < "$tmp" | cut -d' ' -f1)
    if [ "$sum" != "$name" ]; then rm -f -- "$tmp" "$f"; log "Hash passt nicht zum Namen, geloescht: $name"; return 0; fi
    chmod 0444 "$tmp"
    # ln ueberschreibt nie: Ein vorhandener Blob bleibt unberuehrt.
    if ln "$tmp" "$blobs/$name" 2>/dev/null; then log "uebernommen: $name ($size Bytes)"
    elif [ -f "$blobs/$name" ]; then log "Blob war schon da: $name"
    else rm -f -- "$tmp"; log "Ablegen fehlgeschlagen, Datei bleibt: $name"; return 1; fi
    rm -f -- "$tmp" "$f"
}

run_once() {
    # Reste abgebrochener Uebernahmen und alte nginx-Zwischendateien.
    find "$blobs" -maxdepth 1 -name '.ingest.*' -type f -mmin +60 -exec rm -f -- {} + 2>/dev/null || true
    find "$incoming/.tmp" -type f -mmin +$((stale / 60)) -exec rm -f -- {} + 2>/dev/null || true
    list=$(mktemp "$blobs/.ingest-list.XXXXXX") || return 1
    find "$incoming" -mindepth 1 -maxdepth 1 ! -type d > "$list" || { rm -f -- "$list"; return 1; }
    rc=0
    while IFS= read -r f; do take "$f" || rc=1; done < "$list"
    rm -f -- "$list"
    return $rc
}

while true; do
    rc=0
    run_once || rc=1
    [ "${1:-}" != --once ] || exit $rc
    sleep "$interval"
done
