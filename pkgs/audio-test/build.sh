#!/bin/sh
# ZehOS-Paket audio-test 1.0.0 (AUD-4): dsptone, statisch gegen musl.
set -eu
cp /recipe/dsptone.c /tmp/
cd /tmp
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -static -ffile-prefix-map=/tmp=/audio-test dsptone.c -lm -o dsptone
strip --strip-unneeded dsptone
mkdir -p /output/files/usr/bin /output/files/usr/share/licenses/audio-test
cp dsptone /output/files/usr/bin/dsptone
cp /recipe/COPYING /output/files/usr/share/licenses/audio-test/COPYING
