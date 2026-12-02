#!/bin/sh
# musl-gcc-Ersatz fuer --cc: ruft gcc (Alpine, musl-nativ) im Builder-Image netzlos auf.
# Das Arbeitsverzeichnis wird nach /w eingehaengt; Argumente muessen relativ dazu sein (so ruft sie
# test-package2-dyn-guest.py). Image ueber ZEHOS_BUILDER_IMAGE aenderbar.
exec podman run --rm --network=none --userns=keep-id --volume "$PWD:/w:rw" --workdir /w \
  --entrypoint gcc "${ZEHOS_BUILDER_IMAGE:-localhost/zehos-native-builder:n5f}" "$@"
