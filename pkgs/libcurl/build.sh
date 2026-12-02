#!/bin/sh
set -eu

# Die OpenSSL-Header und Linkbibliotheken entsprechen dem gepinnten Alpine-Stand.
set -- /sources/libcrypto3-3.5.9-r2.apk /sources/libssl3-3.5.9-r2.apk /sources/openssl-dev-3.5.9-r2.apk
/sbin/apk verify "$@"
mkdir /tmp/openssl
/sbin/apk extract --no-chown --destination /tmp/openssl "$@"

tar -xJf /sources/curl-8.23.0.tar.xz
cd curl-8.23.0
PKG_CONFIG_SYSROOT_DIR=/tmp/openssl PKG_CONFIG_LIBDIR=/tmp/openssl/usr/lib/pkgconfig \
    ./configure --enable-option-checking=fatal --prefix=/usr --libdir=/usr/lib --enable-shared --disable-static \
    --enable-http --enable-websockets --enable-ipv6 --enable-threaded-resolver --disable-docs --disable-manual \
    --with-openssl=/tmp/openssl/usr --with-ca-bundle=/etc/ssl/certs/ca-certificates.crt --without-ca-path \
    --without-libpsl --without-libidn2 --without-zlib --without-brotli --without-zstd \
    --without-nghttp2 --without-nghttp3 --without-libssh2 --without-libssh \
    --disable-dict --disable-file --disable-ftp --disable-gopher --disable-imap --disable-ipfs \
    --disable-ldap --disable-ldaps --disable-mqtt --disable-pop3 --disable-rtsp --disable-smtp \
    --disable-telnet --disable-tftp
make -j4 -C lib
make DESTDIR=/tmp/stage -C lib install
make DESTDIR=/tmp/stage -C include install

out=/output/files
install -D -m 0644 /tmp/stage/usr/lib/libcurl.so.4 "$out/usr/lib/libcurl.so.4"
mkdir -p "$out/usr/include"
cp -R /tmp/stage/usr/include/curl "$out/usr/include/"
install -D -m 0644 libcurl.pc "$out/usr/lib/pkgconfig/libcurl.pc"
install -D -m 0644 COPYING "$out/usr/share/licenses/libcurl/COPYING"
