#!/bin/sh
set -eu

# mbedTLS 3.6.8 (LTS, Apache-2.0 OR GPL-2.0-or-later) statisch mit -fPIC in libcurl.so (#821); kein OpenSSL.
tar -xjf /sources/mbedtls-3.6.8.tar.bz2
cmake -S mbedtls-3.6.8 -B /tmp/mbed-build -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=/tmp/mbed \
    -DUSE_SHARED_MBEDTLS_LIBRARY=OFF -DUSE_STATIC_MBEDTLS_LIBRARY=ON -DENABLE_PROGRAMS=OFF -DENABLE_TESTING=OFF \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_INSTALL_LIBDIR=lib \
    "-DCMAKE_C_FLAGS=-O2 -g0 -ffile-prefix-map=$PWD=/mbedtls-src" >/dev/null
cmake --build /tmp/mbed-build -j4 >/dev/null
cmake --install /tmp/mbed-build >/dev/null

tar -xJf /sources/curl-8.23.0.tar.xz
cd curl-8.23.0
./configure --enable-option-checking=fatal --prefix=/usr --libdir=/usr/lib --enable-shared --disable-static \
    --enable-http --enable-websockets --enable-ipv6 --enable-threaded-resolver --disable-docs --disable-manual \
    --with-mbedtls=/tmp/mbed --without-openssl --with-ca-bundle=/etc/ssl/certs/ca-certificates.crt --without-ca-path \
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
install -D -m 0644 ../mbedtls-3.6.8/LICENSE "$out/usr/share/licenses/libcurl/mbedtls-LICENSE"
# Kein OpenSSL im Paket: libcurl.so darf nur musl brauchen.
needed=$(readelf -d /tmp/stage/usr/lib/libcurl.so.4 | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 " ] || { echo "Baufehler: NEEDED '$needed' weicht ab." >&2; exit 1; }
