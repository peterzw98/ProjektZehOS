#!/bin/sh
# Laedt grosse Inhaltsdateien eines lokalen Paketrepositorys per HTTPS mit Clientzertifikat (mTLS) auf den Paketserver:
#   publish.sh <lokales-repo> <https://upload-url> --cert <datei> --key <datei> --cacert <datei> [--min-bytes <n>] [--dry-run]
# Die Dateien landen unter blobs/<sha256>; der Server uebernimmt sie nach Pruefung (ingest.sh). Der Branch "packages" behaelt Katalog,
# Manifeste und Signaturen; die hochgeladenen Pfade stehen danach in <repo>/.uploaded und gehoeren NICHT in den Branch.
# Der private Herausgeberschluessel wird hier nie gebraucht (signiert ist vorher, lokal). Die Schluesseldatei (--key) wird nur an
# curl uebergeben, nie ausgegeben. Ist sie passwortgeschuetzt, fragt curl am Terminal oder liest UPLOAD_KEY_PASSFILE (nicht im Prozessaufruf).
set -eu
usage() { echo 'Aufruf: publish.sh <lokales-repo> <https://upload-url> --cert <datei> --key <datei> --cacert <datei> [--min-bytes <n>] [--dry-run]' >&2; exit 2; }
[ $# -ge 2 ] || usage
repo=$1 url=$2; shift 2
cert="" key="" cacert="" min=52428800 dry=0
while [ $# -gt 0 ]; do
    case $1 in
        --cert) [ $# -ge 2 ] || usage; cert=$2; shift 2 ;;
        --key) [ $# -ge 2 ] || usage; key=$2; shift 2 ;;
        --cacert) [ $# -ge 2 ] || usage; cacert=$2; shift 2 ;;
        --min-bytes) [ $# -ge 2 ] || usage; min=$2; shift 2 ;;
        --dry-run) dry=1; shift ;;
        *) usage ;;
    esac
done
case $min in ''|*[!0-9]*) usage ;; esac
[ -d "$repo" ] || { echo "Kein Verzeichnis: $repo" >&2; exit 2; }
repo=$(cd "$repo" && pwd -P)
case $url in https://*) url=${url%/} ;; *) echo 'Der Upload-Zugang muss mit https:// beginnen.' >&2; exit 2 ;; esac

if [ -n "$cert" ]; then
    # Ein abgelaufenes Zertifikat endet sonst im Handshake ohne verstaendliche Meldung.
    [ -f "$cert" ] || { echo "Zertifikat fehlt: $cert" >&2; exit 2; }
    if ! openssl x509 -in "$cert" -noout -checkend 0 >/dev/null; then
        echo "Das Clientzertifikat ist abgelaufen ($(openssl x509 -in "$cert" -noout -enddate | cut -d= -f2)). Ein neues stellen Peter oder Lars aus (upload-certs.sh issue <name>)." >&2
        exit 1
    fi
    openssl x509 -in "$cert" -noout -checkend 1209600 >/dev/null ||
        echo "Warnung: Das Clientzertifikat laeuft in weniger als 14 Tagen ab ($(openssl x509 -in "$cert" -noout -enddate | cut -d= -f2)); rechtzeitig ein neues holen." >&2
fi
if [ "$dry" = 0 ]; then
    [ -n "$cert" ] && [ -n "$key" ] && [ -n "$cacert" ] || usage
    [ -f "$key" ] && [ -f "$cacert" ] || { echo 'Schluessel- oder CA-Datei fehlt.' >&2; exit 2; }
fi

tmp=$(mktemp -d) && trap 'rm -rf -- "$tmp"' 0
trap 'exit 1' HUP INT TERM
# Kandidaten: Inhaltsdateien unter <id>/<version>/files/ und Quellen unter sources/<name>/ ab der Schwelle.
find "$repo" -path "$repo/.git" -prune -o -type f -size +$((min - 1))c -print | sort > "$tmp/all"
: > "$tmp/list"
while IFS= read -r f; do
    rel=${f#"$repo"/}
    case $rel in
        sources/*/BLOBS|.uploaded) ;;
        sources/*/*) echo "$rel" >> "$tmp/list" ;;
        */*/files/*) echo "$rel" >> "$tmp/list" ;;
    esac
done < "$tmp/all"

if [ "$dry" = 1 ]; then cat "$tmp/list"; exit 0; fi

curlu() {
    if [ -n "${UPLOAD_KEY_PASSFILE:-}" ]; then
        # Passphrase ueber stdin-Konfiguration, damit sie nie in der Prozessliste steht.
        pass=$(head -n1 "$UPLOAD_KEY_PASSFILE" | sed 's/\\/\\\\/g; s/"/\\"/g')
        printf 'pass = "%s"\n' "$pass" | curl -K - --silent --show-error --tlsv1.3 --proto =https --max-redirs 0 \
            --cert "$cert" --key "$key" --cacert "$cacert" "$@"
    else
        curl --silent --show-error --tlsv1.3 --proto =https --max-redirs 0 --cert "$cert" --key "$key" --cacert "$cacert" "$@"
    fi
}
# Gibt "<status> <laenge>" des Blobs auf dem Server aus.
blob_state() {
    h=$(curlu -I "$url/blobs/$1") || return 1
    code=$(printf '%s\n' "$h" | sed -n '1s/^HTTP[^ ]* \([0-9][0-9]*\).*/\1/p')
    len=$(printf '%s\n' "$h" | tr -d '\r' | sed -n 's/^[Cc]ontent-[Ll]ength: *//p')
    echo "${code:-0} ${len:-0}"
}

: > "$tmp/done"
while IFS= read -r rel; do
    f=$repo/$rel
    sha=$(sha256sum < "$f" | cut -d' ' -f1)
    size=$(wc -c < "$f")
    state=$(blob_state "$sha") || { echo "Verbindung zum Upload-Zugang fehlgeschlagen (Zertifikat, CA, Adresse pruefen)." >&2; exit 1; }
    if [ "${state% *}" = 200 ]; then
        [ "${state#* }" -eq "$size" ] || { echo "Blob $sha liegt mit anderer Groesse auf dem Server: $rel" >&2; exit 1; }
        echo "schon auf dem Server: $rel" >&2
    else
        echo "lade hoch: $rel ($size Bytes)" >&2
        code=$(curlu -o /dev/null -w '%{http_code}' -T "$f" "$url/blobs/$sha") || { echo "Upload fehlgeschlagen: $rel" >&2; exit 1; }
        case $code in 200|201|204) ;; *) echo "Upload abgelehnt (HTTP $code): $rel" >&2; exit 1 ;; esac
        # Die Uebernahme (ingest.sh) laeuft serverseitig kurz danach.
        ok=0 i=0
        while [ $i -lt 30 ]; do
            state=$(blob_state "$sha") || state='0 0'
            if [ "${state% *}" = 200 ] && [ "${state#* }" -eq "$size" ]; then ok=1; break; fi
            i=$((i + 1)); sleep 2
        done
        [ $ok = 1 ] || { echo "Der Server hat $rel nicht uebernommen (Hash oder Groesse abgelehnt?)." >&2; exit 1; }
    fi
    echo "$rel" >> "$tmp/done"
    case $rel in
        sources/*/*)
            rest=${rel#sources/*/} name=${rel%"/$rest"}
            list=$repo/$name/BLOBS
            { [ ! -f "$list" ] || awk -v p="$rest" '{ l = $0; sub(/^[^ ]+ [^ ]+ /, "", l); if (l != p) print }' "$list"
              echo "$sha $size $rest"; } | sort -k3 > "$tmp/blobs" && cp "$tmp/blobs" "$list" ;;
    esac
done < "$tmp/list"
cp "$tmp/done" "$repo/.uploaded"
cat "$tmp/done"
