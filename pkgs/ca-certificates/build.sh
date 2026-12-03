#!/bin/sh
set -eu

# Das signierte Alpine-Bundle übernimmt die Trust-Auswahl aus Mozilla NSS.
apk verify /sources/ca-certificates-bundle-20261020-r0.apk
mkdir /tmp/alpine-ca
apk extract --no-chown --destination /tmp/alpine-ca /sources/ca-certificates-bundle-20261020-r0.apk
install -D -m 0644 /tmp/alpine-ca/etc/ssl/certs/ca-certificates.crt /output/files/etc/ssl/certs/ca-certificates.crt
install -D -m 0644 /sources/MPL-2.0.txt /output/files/usr/share/licenses/ca-certificates/MPL-2.0.txt
