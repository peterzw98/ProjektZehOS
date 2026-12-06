# libzehos und libzehos-dev 1.1.0-r1 neu bauen

Bau-Kopf: ZehOS `08ecae0d2e89e52566cae4bab197e7e7ca93be7a` (https://github.com/peterzw98/ProjektZehOS). Noetig sind Linux x86_64 und docker oder podman.

Der gelieferte Bau lief im lokalen, nicht veroeffentlichten Image `localhost/zehos-native-builder` mit der Image-ID
`sha256:4f5a0b847b44e0f6c76c39c8250e99fd35c96618aa53a6282482f2513f334c49`. Zwei Bauten damit waren bytegleich; bei einem
neu gebauten Image ist das nicht zugesichert.

```sh
tar -xzf rezept/zehos-werkzeuge-08ecae0d2.tar.gz && tar -xzf rezept/pkgs-08ecae0d2.tar.gz
cd zehos-08ecae0d2
docker build -f deploy/native-builder/Containerfile -t localhost/zehos-native-builder deploy/native-builder
image=localhost/zehos-native-builder@$(docker image inspect --format '{{.Id}}' localhost/zehos-native-builder)
sed -i "s|^image = .*|image = \"$image\"|" pkgs/*/package.toml
for p in libzehos libzehos-dev; do python3 scripts/build-native-package.py pkgs/$p -o out/$p --runtime docker; done
```

`zehos.h` und `libzehos.c` liegen in beiden Rezepten und muessen gleich bleiben. Die geaenderte Bibliothek liegt danach in
`out/libzehos/files/usr/lib/libzehos.so.1`; Programme, die dynamisch linken, brauchen keinen Neubau.
