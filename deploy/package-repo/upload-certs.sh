#!/bin/sh
# Upload-CA und Clientzertifikate fuer den Blob-Upload (publish.sh). Laeuft NUR lokal bei Peter oder Lars und fasst den Server nie an.
# Der private CA-Schluessel und die Clientschluessel liegen im CA-Ordner (UPLOAD_CA_DIR, Standard ~/.zehos-upload-ca), nie im Repository:
# Der Ordner darf nicht in einem Git-Arbeitsverzeichnis liegen. Schluessel sind passwortgeschuetzt; ohne UPLOAD_CA_PASSFILE bzw.
# UPLOAD_CLIENT_PASSFILE (Datei mit der Passphrase, nur fuer Automatisierung) fragt openssl am Terminal.
#   upload-certs.sh ca-init [--days <n>]      CA anlegen (Standard 3650, hoechstens 5475 Tage)
#   upload-certs.sh issue <name> [--days <n>] Clientzertifikat ausstellen (Standard und Hoechstwert 90 Tage), neuer Schluessel
#   upload-certs.sh revoke <name>             alle gueltigen Zertifikate des Namens sperren, Sperrliste neu erzeugen
#   upload-certs.sh list                      Name, Seriennummer, Ablauf, Restlaufzeit
set -eu
dir=${UPLOAD_CA_DIR:-$HOME/.zehos-upload-ca}
usage() { echo 'Aufruf: upload-certs.sh ca-init [--days n] | issue <name> [--days n] | revoke <name> | list' >&2; exit 2; }
[ $# -ge 1 ] || usage
cmd=$1; shift

# Vom naechsten vorhandenen Ordner aus pruefen: Fehlt $dir noch, scheitert git -C sonst und der Schutz greift nicht.
chk=$dir
while [ ! -d "$chk" ]; do chk=$(dirname "$chk"); done
if git -C "$chk" rev-parse --is-inside-work-tree >/dev/null 2>&1; then
    echo "Der CA-Ordner $dir liegt in einem Git-Arbeitsverzeichnis; das ist verboten (UPLOAD_CA_DIR aendern)." >&2; exit 1
fi
mkdir -p "$dir"
chmod 700 "$dir"
dir=$(cd "$dir" && pwd -P)
export CA_DIR=$dir
cnf=$dir/openssl.cnf

number() { # <wert> <min> <max> -> Exit 1 bei Verstoss
    case $1 in ''|*[!0-9]*) return 1 ;; esac
    [ "$1" -ge "$2" ] && [ "$1" -le "$3" ]
}
days_arg() { # liest "--days n" aus den restlichen Argumenten, setzt $days
    days=$1; shift
    case $# in 0) ;; 2) [ "$1" = --days ] || usage; days=$2 ;; *) usage ;; esac
}
need_ca() { [ -f "$dir/ca.crt" ] && [ -f "$dir/ca.key" ] || { echo "Keine CA in $dir (zuerst ca-init)." >&2; exit 1; }; }
gen_crl() {
    if [ -n "${UPLOAD_CA_PASSFILE:-}" ]; then
        openssl ca -batch -config "$cnf" -gencrl -passin "file:$UPLOAD_CA_PASSFILE" -out "$dir/ca.crl"
    else
        openssl ca -batch -config "$cnf" -gencrl -out "$dir/ca.crl"
    fi
}

case $cmd in
ca-init)
    days_arg 3650 "$@"
    number "$days" 1 5475 || { echo 'Laufzeit der CA: 1 bis 5475 Tage.' >&2; exit 1; }
    [ ! -e "$dir/ca.key" ] || { echo 'Hier gibt es schon eine CA.' >&2; exit 1; }
    mkdir -p "$dir/newcerts" "$dir/clients"
    : > "$dir/index.txt"
    echo 01 > "$dir/crlnumber"
    openssl rand -hex 8 > "$dir/serial"
    cat > "$cnf" <<'CNF'
[ca]
default_ca = upload_ca
[upload_ca]
dir = $ENV::CA_DIR
database = $dir/index.txt
new_certs_dir = $dir/newcerts
serial = $dir/serial
crlnumber = $dir/crlnumber
certificate = $dir/ca.crt
private_key = $dir/ca.key
default_md = sha256
default_crl_days = 3650
policy = pol
unique_subject = no
copy_extensions = none
[pol]
commonName = supplied
[req]
distinguished_name = dn
prompt = no
[dn]
CN = ZehOS Upload CA
[v3_ca]
basicConstraints = critical,CA:TRUE,pathlen:0
keyUsage = critical,keyCertSign,cRLSign
subjectKeyIdentifier = hash
[v3_client]
basicConstraints = critical,CA:FALSE
keyUsage = critical,digitalSignature
extendedKeyUsage = clientAuth
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid
CNF
    umask 077
    if [ -n "${UPLOAD_CA_PASSFILE:-}" ]; then
        openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-384 -aes256 -pass "file:$UPLOAD_CA_PASSFILE" -out "$dir/ca.key"
        openssl req -new -x509 -config "$cnf" -extensions v3_ca -key "$dir/ca.key" -passin "file:$UPLOAD_CA_PASSFILE" -days "$days" -out "$dir/ca.crt"
    else
        openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-384 -aes256 -out "$dir/ca.key"
        openssl req -new -x509 -config "$cnf" -extensions v3_ca -key "$dir/ca.key" -days "$days" -out "$dir/ca.crt"
    fi
    gen_crl
    chmod 644 "$dir/ca.crt" "$dir/ca.crl"
    echo "CA angelegt: $dir/ca.crt (oeffentlich, auf den Server) und $dir/ca.crl (Sperrliste, auf den Server). ca.key bleibt hier."
    ;;
issue)
    [ $# -ge 1 ] || usage
    name=$1; shift
    case $name in ''|-*|.*|*[!A-Za-z0-9._-]*) echo 'Name: nur A-Z a-z 0-9 . _ - (nicht am Anfang - oder .)' >&2; exit 1 ;; esac
    [ ${#name} -le 64 ] || { echo 'Name: hoechstens 64 Zeichen.' >&2; exit 1; }
    days_arg 90 "$@"
    number "$days" 1 90 || { echo 'Laufzeit eines Clientzertifikats: 1 bis 90 Tage.' >&2; exit 1; }
    need_ca
    out=$dir/clients/$name.$(date -u +%Y%m%d%H%M%S)
    umask 077
    mkdir -p "$out"
    # Neuer Schluessel bei jeder Ausstellung (Erneuern ist Neuausstellen), passwortgeschuetzt.
    if [ -n "${UPLOAD_CLIENT_PASSFILE:-}" ]; then
        openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -aes256 -pass "file:$UPLOAD_CLIENT_PASSFILE" -out "$out/client.key"
        openssl req -new -key "$out/client.key" -passin "file:$UPLOAD_CLIENT_PASSFILE" -subj "/CN=$name" -out "$out/client.csr"
    else
        openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -aes256 -out "$out/client.key"
        openssl req -new -key "$out/client.key" -subj "/CN=$name" -out "$out/client.csr"
    fi
    if [ -n "${UPLOAD_CA_PASSFILE:-}" ]; then
        openssl ca -batch -config "$cnf" -extensions v3_client -days "$days" -notext -passin "file:$UPLOAD_CA_PASSFILE" -in "$out/client.csr" -out "$out/client.crt"
    else
        openssl ca -batch -config "$cnf" -extensions v3_client -days "$days" -notext -in "$out/client.csr" -out "$out/client.crt"
    fi
    rm -f "$out/client.csr"
    cp "$dir/ca.crt" "$out/ca.crt"
    echo "Zertifikat fuer $name ($days Tage): $out/client.crt, $out/client.key (Schluessel passwortgeschuetzt, nie weitergeben)"
    echo "Eintrag fuer deploy/package-repo/README.md (S8): $name, Seriennummer $(openssl x509 -in "$out/client.crt" -noout -serial | cut -d= -f2), Ablauf $(openssl x509 -in "$out/client.crt" -noout -enddate | cut -d= -f2)"
    ;;
revoke)
    [ $# -eq 1 ] || usage
    name=$1
    need_ca
    found=0
    for pem in "$dir"/newcerts/*.pem; do
        [ -f "$pem" ] || continue
        [ "$(openssl x509 -in "$pem" -noout -subject -nameopt multiline | sed -n 's/^ *commonName *= *//p')" = "$name" ] || continue
        serial=$(openssl x509 -in "$pem" -noout -serial | cut -d= -f2)
        grep -q "^R.*[[:space:]]${serial}[[:space:]]" "$dir/index.txt" && continue
        if [ -n "${UPLOAD_CA_PASSFILE:-}" ]; then
            openssl ca -batch -config "$cnf" -revoke "$pem" -passin "file:$UPLOAD_CA_PASSFILE"
        else
            openssl ca -batch -config "$cnf" -revoke "$pem"
        fi
        echo "gesperrt: $name Seriennummer $serial"
        found=1
    done
    [ "$found" = 1 ] || { echo "Kein gueltiges Zertifikat fuer $name." >&2; exit 1; }
    gen_crl
    echo "Sperrliste neu: $dir/ca.crl. Auf den Server kopieren und nginx neu laden (Peter oder Lars)."
    ;;
list)
    need_ca
    now=$(date -u +%s)
    for pem in "$dir"/newcerts/*.pem; do
        [ -f "$pem" ] || continue
        cn=$(openssl x509 -in "$pem" -noout -subject -nameopt multiline | sed -n 's/^ *commonName *= *//p')
        serial=$(openssl x509 -in "$pem" -noout -serial | cut -d= -f2)
        end=$(openssl x509 -in "$pem" -noout -enddate | cut -d= -f2)
        left=$(( ($(date -u -d "$end" +%s) - now) / 86400 ))
        state=gueltig
        grep -q "^R.*[[:space:]]${serial}[[:space:]]" "$dir/index.txt" && state=gesperrt
        [ "$left" -ge 0 ] || state="$state,abgelaufen"
        echo "$cn Seriennummer=$serial Ablauf=$end Restlaufzeit=${left}d $state"
    done
    ;;
*) usage ;;
esac
