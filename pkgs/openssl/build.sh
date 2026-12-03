#!/bin/sh
set -eu

/sbin/apk verify /sources/perl-5.42.3-r0.apk
mkdir /tmp/perl
/sbin/apk extract --no-chown --destination /tmp/perl /sources/perl-5.42.3-r0.apk
export PATH="/tmp/perl/usr/bin:$PATH"
export PERL5LIB=/tmp/perl/usr/lib/perl5/core_perl:/tmp/perl/usr/share/perl5/core_perl
export LD_LIBRARY_PATH=/tmp/perl/usr/lib/perl5/core_perl/CORE

tar -xzf /sources/openssl-3.5.9.tar.gz
cd openssl-3.5.9
# Dieselben Korrekturen und dieselbe Reihenfolge wie im Alpine-Rezept.
for patch_name in /sources/[0-9][0-9]-*.patch; do
    patch -p1 < "$patch_name"
done
./Configure linux-x86_64 shared no-apps no-tests --prefix=/usr --libdir=lib --openssldir=/etc/ssl
make -j4
make DESTDIR=/tmp/stage install_sw

out=/output/files
install -D -m 0644 /tmp/stage/usr/lib/libcrypto.so.3 "$out/usr/lib/libcrypto.so.3"
install -D -m 0644 /tmp/stage/usr/lib/libssl.so.3 "$out/usr/lib/libssl.so.3"
mkdir -p "$out/usr/include" "$out/usr/lib/pkgconfig"
cp -R /tmp/stage/usr/include/openssl "$out/usr/include/"
cp /tmp/stage/usr/lib/pkgconfig/*.pc "$out/usr/lib/pkgconfig/"
install -D -m 0644 LICENSE.txt "$out/usr/share/licenses/openssl/LICENSE.txt"
