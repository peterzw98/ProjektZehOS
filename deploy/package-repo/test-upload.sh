#!/bin/sh
# Rauchtest des Upload-Zugangs gegen einen LOKALEN Testserver mit Test-CAs (nie gegen packages.pjoter.de, nie mit Produktionsschluesseln).
# Startet nginx (Host-Binary mit dav und ssl) mit upload-nginx.conf und nginx.conf, Pfade auf ein Temp-Verzeichnis umgeschrieben.
#   test-upload.sh [--nginx <binary>] [--docker]
# Jeder Fall ist ein eigener Ausgang; scheitert einer, scheitert das Skript. Der Schreibschutz von blobs/ im Container wird nur mit
# --docker geprueft (braucht Docker und das Image nginx:1.28-alpine); ohne die Option steht er als "uebersprungen" im Ergebnis.
set -u
here=$(cd "$(dirname "$0")" && pwd -P)
nginx=nginx docker=0
while [ $# -gt 0 ]; do
    case $1 in
        --nginx) nginx=$2; shift 2 ;;
        --docker) docker=1; shift ;;
        *) echo 'Aufruf: test-upload.sh [--nginx <binary>] [--docker]' >&2; exit 2 ;;
    esac
done
tmp=$(mktemp -d) || exit 1
chmod 700 "$tmp"
up_port=${UPLOAD_TEST_PORT:-18443} pub_port=${UPLOAD_TEST_PUBLIC_PORT:-18080}
pids=
cleanup() { for p in $pids; do kill "$p" 2>/dev/null; done; rm -rf -- "$tmp"; }
trap cleanup 0
trap 'exit 1' HUP INT TERM
fail=0
ok() { echo "OK      $1"; }
bad() { echo "FEHLER  $1"; fail=$((fail + 1)); }
skip() { echo "UEBERSPRUNGEN  $1"; }

mkdir -p "$tmp/incoming/.tmp" "$tmp/blobs" "$tmp/tls" "$tmp/current" "$tmp/files"
printf 'pw\n' > "$tmp/pw"
export UPLOAD_CA_PASSFILE=$tmp/pw UPLOAD_CLIENT_PASSFILE=$tmp/pw
certs="sh $here/upload-certs.sh"
setup_ca() { # <ordner>
    UPLOAD_CA_DIR=$1 $certs ca-init >/dev/null 2>&1 || { echo "ca-init fehlgeschlagen"; exit 1; }
}
issue() { # <ca-ordner> <name> -> Ordner mit client.crt und client.key (ohne Passphrase)
    d=$(UPLOAD_CA_DIR=$1 $certs issue "$2" 2>/dev/null | sed -n 's|^Zertifikat fuer .*: \(.*\)/client\.crt, .*|\1|p') || exit 1
    openssl pkey -in "$d/client.key" -passin "file:$tmp/pw" -out "$d/client.plain.key" || exit 1
    echo "$d"
}
setup_ca "$tmp/ca1"; setup_ca "$tmp/ca2"
good=$(issue "$tmp/ca1" good)
foreign=$(issue "$tmp/ca2" foreign)
revoked=$(issue "$tmp/ca1" revoked)
UPLOAD_CA_DIR=$tmp/ca1 $certs revoke revoked >/dev/null 2>&1
# Abgelaufen: mit dem CA-Ordner direkt ausgestellt (upload-certs.sh stellt nur 1 bis 90 Tage aus).
expired=$tmp/expired; mkdir "$expired"
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$expired/client.plain.key" 2>/dev/null
openssl req -new -key "$expired/client.plain.key" -subj /CN=expired -out "$expired/c.csr"
CA_DIR=$tmp/ca1 openssl ca -batch -config "$tmp/ca1/openssl.cnf" -extensions v3_client -startdate 20200101000000Z -enddate 20200102000000Z \
    -notext -passin "file:$tmp/pw" -in "$expired/c.csr" -out "$expired/client.crt" >/dev/null 2>&1
cp "$tmp/ca1/ca.crt" "$tmp/tls/upload-ca.crt"; cp "$tmp/ca1/ca.crl" "$tmp/tls/upload-ca.crl"
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 2 -subj /CN=localhost \
    -addext 'subjectAltName=DNS:localhost,IP:127.0.0.1' -keyout "$tmp/tls/server.key" -out "$tmp/tls/server.crt" 2>/dev/null

# Konfigurationen: Pfade und Ports umschreiben, Limit klein, Logs in Dateien.
sed -e "s|/tmp/nginx.pid|@T@/up.pid|; s|/tmp/|@T@/|g" \
    -e "s|/srv/incoming|$tmp/incoming|g; s|/srv/zehos-packages/blobs|$tmp/blobs|g; s|/etc/nginx/upload-tls|$tmp/tls|g; s|listen 8443|listen 127.0.0.1:$up_port|; s|1100m|1m|; s|error_log stderr|error_log $tmp/up-error.log|; s|/dev/stdout|$tmp/up-access.log|; s|@T@|$tmp|g" \
    "$here/upload-nginx.conf" > "$tmp/upload.conf"
sed -e "s|/tmp/nginx.pid|$tmp/pub.pid|; s|/srv/zehos-packages/current|$tmp/current|; s|listen 8080|listen 127.0.0.1:$pub_port|" \
    -e "s|error_log stderr|error_log $tmp/pub-error.log|; s|/dev/stdout|$tmp/pub-access.log|" "$here/nginx.conf" > "$tmp/public.conf"
mkdir -p "$tmp/proxy"
"$nginx" -p "$tmp" -c "$tmp/upload.conf" -e "$tmp/up-start.log" -g 'daemon off;' > "$tmp/up-out.log" 2>&1 &
pids="$pids $!"
"$nginx" -p "$tmp" -c "$tmp/public.conf" -e "$tmp/pub-start.log" -g 'daemon off;' > "$tmp/pub-out.log" 2>&1 &
pids="$pids $!"
i=0
until curl -s -o /dev/null "http://127.0.0.1:$pub_port/" || [ $i -ge 20 ]; do i=$((i + 1)); sleep 0.5; done
nginx_pid=$(cat "$tmp/up.pid" 2>/dev/null || true)
[ -n "$nginx_pid" ] || { echo 'Upload-nginx startet nicht:'; cat "$tmp/up-out.log" "$tmp/up-start.log"; exit 1; }

printf 'Inhalt des Testblobs\n' > "$tmp/files/blob"
sha=$(sha256sum < "$tmp/files/blob" | cut -d' ' -f1)
base=https://localhost:$up_port
# put <zertifikatsordner|-> [curl-Optionen...] -- <pfad> [datei]: gibt HTTP-Status oder "000" bei Abbruch aus
req() { # <ordner|-> <methode> <pfad> [datei] [curl-Optionen]
    o=$1 m=$2 p=$3 f=${4:-} ; [ $# -le 4 ] && shift $# || shift 4
    if [ "$o" = - ]; then auth=; else auth="--cert $o/client.crt --key $o/client.plain.key"; fi
    case $m in
        PUT) curl -s -o /dev/null -w '%{http_code}' --path-as-is --tlsv1.3 --cacert "$tmp/tls/server.crt" $auth "$@" -T "$f" "$base$p" ;;
        *) curl -s -o /dev/null -w '%{http_code}' --path-as-is --tlsv1.3 --cacert "$tmp/tls/server.crt" $auth "$@" -X "$m" "$base$p" ;;
    esac
}
nothing_written() { [ -z "$(find "$tmp/incoming" "$tmp/blobs" -type f 2>/dev/null)" ]; }
refused() { # <name> <code>: Handshake oder Anfrage scheitert (kein 2xx), nichts geschrieben
    case $2 in 2??) bad "$1: Antwort $2" ;; *) nothing_written && ok "$1" || bad "$1: etwas geschrieben" ;; esac
}

refused 'PUT ohne Clientzertifikat' "$(req - PUT "/blobs/$sha" "$tmp/files/blob")"
refused 'PUT mit Zertifikat einer fremden CA' "$(req "$foreign" PUT "/blobs/$sha" "$tmp/files/blob")"
refused 'PUT mit abgelaufenem Zertifikat' "$(req "$expired" PUT "/blobs/$sha" "$tmp/files/blob")"
refused 'PUT mit gesperrtem Zertifikat' "$(req "$revoked" PUT "/blobs/$sha" "$tmp/files/blob")"
refused 'PUT mit TLS 1.2' "$(req "$good" PUT "/blobs/$sha" "$tmp/files/blob" --tls-max 1.2 2>/dev/null)"
code=$(req "$good" GET "/blobs/$sha"); [ "$code" = 405 ] && ok 'GET auf dem Upload-Zugang: 405' || bad "GET auf dem Upload-Zugang: $code"
upper=$(echo "$sha" | tr a-f A-F)
for p in "/blobs/../$sha" "//blobs/$sha" "/blobs/$upper" "/blobs/$sha/x" "/blobs/abc" "/$sha" "/blobs/"; do
    code=$(req "$good" PUT "$p" "$tmp/files/blob"); [ "$code" = 404 ] && nothing_written && ok "PUT $p: 404" || bad "PUT $p: $code"
done
code=$(curl -s -o /dev/null -w '%{http_code}' -T "$tmp/files/blob" "http://127.0.0.1:$pub_port/blobs/$sha")
case $code in 403|405) nothing_written && ok "PUT auf dem oeffentlichen Block: $code" || bad 'PUT oeffentlich: etwas geschrieben' ;; *) bad "PUT auf dem oeffentlichen Block: $code" ;; esac
head -c 2000000 /dev/zero > "$tmp/files/big"; bigsha=$(sha256sum < "$tmp/files/big" | cut -d' ' -f1)
code=$(req "$good" PUT "/blobs/$bigsha" "$tmp/files/big"); [ "$code" = 413 ] && nothing_written && ok 'PUT ueber dem Limit: 413' || bad "PUT ueber dem Limit: $code"

code=$(req "$good" PUT "/blobs/$sha" "$tmp/files/blob")
case $code in 200|201|204) [ -f "$tmp/incoming/$sha" ] && ok "gueltiges PUT: $code, liegt in incoming" || bad 'gueltiges PUT: nicht in incoming' ;; *) bad "gueltiges PUT: $code" ;; esac
[ "$(req "$good" HEAD "/blobs/$sha" "" --head)" != 200 ] || bad 'HEAD vor der Uebernahme liefert 200'
env PACKAGES_ROOT="$tmp" INCOMING_DIR="$tmp/incoming" INGEST_MIN_AGE_SECONDS=0 sh "$here/ingest.sh" --once 2>/dev/null
[ -f "$tmp/blobs/$sha" ] && [ -z "$(find "$tmp/incoming" -type f)" ] && ok 'nach ingest.sh unter blobs/' || bad 'ingest.sh hat den Blob nicht uebernommen'
code=$(curl -s -o /dev/null -w '%{http_code}' --tlsv1.3 --cacert "$tmp/tls/server.crt" --cert "$good/client.crt" --key "$good/client.plain.key" -I "$base/blobs/$sha")
[ "$code" = 200 ] && ok 'HEAD nach der Uebernahme: 200' || bad "HEAD nach der Uebernahme: $code"
wrong=$(printf 'x%.0s' 1 2 3 | sha256sum | cut -d' ' -f1)
code=$(req "$good" PUT "/blobs/$wrong" "$tmp/files/blob")
env PACKAGES_ROOT="$tmp" INCOMING_DIR="$tmp/incoming" INGEST_MIN_AGE_SECONDS=0 sh "$here/ingest.sh" --once 2>/dev/null
[ ! -e "$tmp/blobs/$wrong" ] && [ -z "$(find "$tmp/incoming" -type f)" ] && ok 'falscher Hash: nach ingest.sh geloescht' || bad 'falscher Hash wurde uebernommen'

# Sperrliste neu laden: ein gerade gesperrtes Zertifikat muss danach scheitern, ohne Neustart.
cp "$tmp/ca1/ca.crl" "$tmp/tls/upload-ca.crl"; UPLOAD_CA_DIR=$tmp/ca1 $certs revoke good >/dev/null 2>&1; cp "$tmp/ca1/ca.crl" "$tmp/tls/upload-ca.crl"
kill -HUP "$nginx_pid"; sleep 1
code=$(req "$good" HEAD "/blobs/$sha" "" --head); case $code in 2??) bad "Zertifikat nach Sperrung und Reload: $code" ;; *) ok 'Sperrung wirkt nach nginx-Reload' ;; esac

if [ $docker = 1 ]; then
    for sub in blobs releases; do
        mkdir -p "$tmp/ro/$sub"
        if docker run --rm --read-only -v "$tmp/ro/$sub:/srv/zehos-packages/$sub:ro" --entrypoint sh nginx:1.28-alpine -c "touch /srv/zehos-packages/$sub/x" 2>"$tmp/ro.err"; then
            bad "Schreiben nach $sub im Container gelang"
        else grep -q 'Read-only file system' "$tmp/ro.err" && ok "Schreiben nach $sub im Container: Read-only file system" || bad "Schreiben nach $sub: anderer Fehler: $(cat "$tmp/ro.err")"; fi
    done
else
    skip 'nginx-Container schreibt nach blobs/ oder releases/ (nur mit --docker)'
fi
[ $fail = 0 ] && { echo 'Alle ausgefuehrten Faelle bestanden.'; exit 0; } || { echo "$fail Fall/Faelle gescheitert."; exit 1; }
