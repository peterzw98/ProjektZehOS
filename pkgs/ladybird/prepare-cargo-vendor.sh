#!/bin/bash
set -euo pipefail
umask 022

if [[ $# != 2 ]]; then
    echo "Aufruf: $0 <Ladybird-Quellordner> <neues-vendor.tar.gz>" >&2
    exit 2
fi

source_dir=$(realpath -- "$1")
output_dir=$(realpath -- "$(dirname -- "$2")")
output="$output_dir/$(basename -- "$2")"
if [[ -e "$output" || -L "$output" ]]; then
    echo "Die Ausgabe existiert bereits: $output" >&2
    exit 2
fi
work=$(mktemp -d -- "$output_dir/.ladybird-vendor.XXXXXX")
trap 'rm -rf -- "$work"' EXIT

# Die zweite Lockdatei gehört zum eigenständigen Flap-Projekt.
(
    cd "$source_dir"
    sha256sum -c <<'HASHES'
f84d91350e7e10d32bdb3bf079126b7aae29f14ce72a96cf215f80c5f7b6e903  Cargo.lock
b0e2b2d496b04910992231329c1b764276baffc05456589d45f2182776c9821e  Libraries/LibJS/Flap/Cargo.lock
HASHES
)

cd "$work"
workspace="$source_dir/Cargo.toml"
flap="$source_dir/Libraries/LibJS/Flap/Cargo.toml"
mkdir .cargo
cargo vendor --locked --versioned-dirs --manifest-path "$workspace" --sync "$flap" vendor > .cargo/config.toml

# Der leere Cargo-Cache belegt, dass die Auflösung nur vendor/ verwendet.
for manifest in "$workspace" "$flap"; do
    CARGO_HOME="$work/empty-cargo-home" cargo --config "$work/.cargo/config.toml" metadata \
        --locked --offline --manifest-path "$manifest" --format-version 1 > /dev/null
done

tar --sort=name --mtime=@0 --owner=0 --group=0 --numeric-owner \
    --mode='u+rwX,go+rX,go-w' -cf - .cargo/config.toml vendor |
    gzip -n > vendor.tar.gz
ln -T -- vendor.tar.gz "$output"
sha256sum -- "$output"
