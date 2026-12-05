# TLS-Pakete für den nativen Sysroot

OpenSSL liefert die beiden Bibliotheken und ihre Header. libcurl verwendet seit #821 mbedTLS 3.6.8 (statisch eingebunden, Apache-2.0 OR GPL-2.0-or-later, damit GPL-2.0-only-Programme wie NetSurf es verwenden können) für HTTPS und WSS; das Paket `openssl` bleibt für Programme, die es selbst brauchen (Ladybird) und unterstützt auch HTTP und WS. Das CA-Paket enthält das signierte Alpine-Bundle unter `/etc/ssl/certs/ca-certificates.crt`. Der Pfad `/etc/ssl/cert.pem` verweist darauf. OpenSSL enthält die Korrekturen aus dem gepinnten Alpine-Rezept. Der libcurl-Bau baut mbedTLS aus dem mit SHA-256 gepinnten Quelltarball.

OpenSSL und libcurl wurden mit dem Containerfile aus N3-D bei `cee052589` gebaut. Der Digest in den Rezepten bezeichnet dieses konkrete lokale Image. Ein Neubau kann einen anderen Manifest-Digest erzeugen. Verwende dann Rezeptkopien und trage dort den lokal ermittelten Digest ein. Das CA-Paket nutzt direkt das gepinnte Alpine-Basisimage. Der Paketbauer bezieht die mit SHA-256 festgeschriebenen Eingaben vor dem Start des Containers und baut anschließend ohne Netzwerk.

```sh
set -eu
git fetch origin task/lb-n3-sysroot
work=$(mktemp -d)
mkdir "$work/builder"
git show cee052589:deploy/native-builder/Containerfile > "$work/builder/Containerfile"
podman build -t localhost/zehos-native-builder:n5 "$work/builder"
digest=$(podman image inspect --format '{{.Digest}}' localhost/zehos-native-builder:n5)
cp -R pkgs "$work/recipes"
for p in openssl libcurl; do
    sed -i "s/@sha256:[a-f0-9]\{64\}/@$digest/" "$work/recipes/$p/package.toml"
done
podman pull docker.io/library/alpine@sha256:0f49f331d9212aff11b932863be4eb01cdf962969aa86dab7d1ee21ac6f5f52b
for p in openssl libcurl ca-certificates; do
    python3 scripts/build-native-package.py "$work/recipes/$p" -o "$work/a/$p"
    python3 scripts/build-native-package.py "$work/recipes/$p" -o "$work/b/$p"
    diff -r "$work/a/$p" "$work/b/$p"
done
```

Zur [lokalen Testablage](../docs/PACKAGE_FORMAT.md) gehören die drei TLS-Pakete und `musl` aus N3-D. Dort ist auch beschrieben, wie man die Build-Ausgaben mit einem separaten Testschlüssel signiert und einen Katalog erstellt.
