#!/bin/sh
# ZehOS-Paket netsurf 2.0.0 (N5-G): NetSurf 3.11 mit Framebuffer-Frontend (libnsfb-Flaeche zehos_native.c auf libzehos),
# NetSurfs curl-Fetcher gegen libcurl/mbedTLS (N5-C), dynamisch gegen musl; libzehos und zlib sind statisch eingebunden.
set -eu
INST=/tmp/inst/usr
mkdir -p /tmp/inst /tmp/s /tmp/b/zehos
export PATH="$INST/bin:$PATH" PERL_HASH_SEED=0 PERL_PERTURB_KEYS=0 PYTHONHASHSEED=0 SOURCE_DATE_EPOCH=1794700800
export PKG_CONFIG_PATH="$INST/lib/pkgconfig" PKG_CONFIG_LIBDIR="$INST/lib/pkgconfig"
JOBS=4

cd /tmp/s
# mbedTLS 3.6.8 (LTS, Apache-2.0 OR GPL-2.0-or-later) statisch mit -fPIC; nur zum Linken, nicht im Paket (#821).
tar -xjf /sources/mbedtls-3.6.8.tar.bz2
cmake -S mbedtls-3.6.8 -B /tmp/mbed-build -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$INST" \
    -DUSE_SHARED_MBEDTLS_LIBRARY=OFF -DUSE_STATIC_MBEDTLS_LIBRARY=ON -DENABLE_PROGRAMS=OFF -DENABLE_TESTING=OFF \
    -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_INSTALL_LIBDIR=lib \
    "-DCMAKE_C_FLAGS=-O2 -g0 -ffile-prefix-map=$PWD=/mbedtls-src" >/dev/null
cmake --build /tmp/mbed-build -j4 >/dev/null
cmake --install /tmp/mbed-build >/dev/null
tar -xzf /sources/zlib-1.3.1.tar.gz
(cd zlib-1.3.1 && ./configure --static --prefix="$INST" >/dev/null && make -j$JOBS libz.a >/dev/null && make install >/dev/null)

tar -xJf /sources/curl-8.23.0.tar.xz
(cd curl-8.23.0 && ./configure --enable-option-checking=fatal --prefix="$INST" --libdir="$INST/lib" --enable-shared --disable-static \
    --enable-http --enable-websockets --enable-ipv6 --enable-threaded-resolver --disable-docs --disable-manual \
    --with-mbedtls="$INST" --without-openssl --with-ca-bundle=/etc/ssl/certs/ca-certificates.crt --without-ca-path \
    --without-libpsl --without-libidn2 --without-zlib --without-brotli --without-zstd \
    --without-nghttp2 --without-nghttp3 --without-libssh2 --without-libssh \
    --disable-dict --disable-file --disable-ftp --disable-gopher --disable-imap --disable-ipfs \
    --disable-ldap --disable-ldaps --disable-mqtt --disable-pop3 --disable-rtsp --disable-smtp \
    --disable-telnet --disable-tftp >/dev/null && make -j$JOBS -C lib >/dev/null && make -C lib install >/dev/null && make -C include install >/dev/null && make install-pkgconfigDATA >/dev/null)

tar -xzf /sources/netsurf-all-3.11.tar.gz
src=/tmp/s/netsurf-all-3.11
for p in /recipe/patches/*.patch; do
    patch -d "$src" -p1 -s --no-backup-if-mismatch < "$p" || { echo "Baufehler: Patch $p passt nicht." >&2; exit 1; }
done
cp /recipe/zehos.h /tmp/b/zehos/zehos.h
cp /recipe/zehos_native.c "$src/libnsfb/src/surface/zehos.c"
cp /recipe/zehos.h /recipe/libzehos.c /tmp/b/
cp /recipe/Makefile.config "$src/netsurf/Makefile.config"
cp /recipe/warned_targets.h /recipe/zehos_warn.h "$src/netsurf/content/fetchers/"

# Pfadabbildung: keine Baupfade im Programm (der Bau ist wiederholbar).
CCMAP="-ffile-prefix-map=$src=/netsurf-src -ffile-prefix-map=/tmp/b=/netsurf-zehos -ffile-prefix-map=$INST=/usr"
export CFLAGS="$CCMAP -O2 -g0 -I/tmp/b" INSTALL=install
common="PREFIX=$INST NSSHARED=$src/buildsystem Q= DESTDIR= CC=gcc"
for library in buildsystem libnslog libwapcaplet libparserutils libcss libhubbub libdom libnsbmp libnsgif libnsutils libutf8proc libnspsl libnsfb; do
    make -C "$src/$library" install $common WARNFLAGS="-Wall -W -Wno-error" WITH_EXPAT_BINDING=no >/tmp/lib-$library.log 2>&1 \
        || { tail -40 /tmp/lib-$library.log >&2; echo "Baufehler: $library" >&2; exit 1; }
done
make -C "$src/nsgenbind" install $common WARNFLAGS="-Wall -W -Wno-error" >/tmp/lib-nsgenbind.log 2>&1 || { tail -40 /tmp/lib-nsgenbind.log >&2; exit 1; }

# libzehos.c wird mit der Fensterflaeche in nsfb gelinkt; nichts davon soll exportiert werden.
gcc -std=gnu11 -O2 -g0 -Wall -Wextra -Werror -fvisibility=hidden -I/tmp/b $CCMAP -c /tmp/b/libzehos.c -o /tmp/b/libzehos.o
export CFLAGS="$CCMAP -O2 -g0 -I$INST/include -I/tmp/b" LDFLAGS="-L$INST/lib /tmp/b/libzehos.o -l:libz.a -Wl,-z,relro,-z,now"
make -C "$src/netsurf" -j$JOBS TARGET=framebuffer $common BUILD_CC=gcc \
    >/tmp/netsurf.log 2>&1 \
    || { tail -60 /tmp/netsurf.log >&2; echo "Baufehler: netsurf" >&2; exit 1; }
cp "$src/netsurf/nsfb" /tmp/b/netsurf
strip --strip-unneeded /tmp/b/netsurf

readelf -l /tmp/b/netsurf | grep -q 'Requesting program interpreter: /lib/ld-musl-x86_64.so.1' || {
    echo 'Baufehler: netsurf ist nicht dynamisch gegen ld-musl gelinkt.' >&2; exit 1; }
needed=$(readelf -d /tmp/b/netsurf | awk '/NEEDED/ { print $NF }' | tr -d '[]' | sort | tr '\n' ' ')
[ "$needed" = "libc.musl-x86_64.so.1 libcurl.so.4 " ] || { echo "Baufehler: NEEDED '$needed' weicht ab." >&2; exit 1; }

out=/output/files
mkdir -p "$out/usr/bin" "$out/usr/share/netsurf/res" "$out/usr/share/netsurf/pages" "$out/usr/share/licenses/netsurf"
cp /tmp/b/netsurf "$out/usr/bin/netsurf"
res="$src/netsurf/frontends/framebuffer/res"
for name in Messages default.css quirks.css internal.css adblock.css welcome.html credits.html licence.html; do
    cp -L "$res/$name" "$out/usr/share/netsurf/res/$name"
done
cp /recipe/Choices "$out/usr/share/netsurf/res/Choices"
for name in index ziel formular lang; do cp "/recipe/$name.html" "$out/usr/share/netsurf/pages/$name.html"; done
lic="$out/usr/share/licenses/netsurf"
cp "$src/netsurf/COPYING" "$lic/netsurf-COPYING"
for library in libnslog libwapcaplet libparserutils libcss libhubbub libdom libnsbmp libnsgif libnsutils libutf8proc libnspsl libnsfb; do
    for name in COPYING LICENSE.md; do [ -f "$src/$library/$name" ] && cp "$src/$library/$name" "$lic/$library-$name"; done
done
cp /tmp/s/zlib-1.3.1/LICENSE "$lic/zlib-LICENSE"
cp /recipe/COPYING "$lic/COPYING-zehos"
cp /recipe/MPL-2.0.txt "$lic/MPL-2.0.txt"
# Duktape (MIT): Lizenz und Autoren stehen als Kommentarbloecke am Anfang von duktape.h.
header="$src/netsurf/content/handlers/javascript/duktape/duktape.h"
awk '/^\/\* LICENSE.txt \*\//{p=1;next} /^\/\* AUTHORS.rst \*\//{p=2;next} p&&/^ \*\/$/{if(p==2)exit} p' "$header" | sed 's/^ \*  //;s/^ \* \{0,1\}//' > "$lic/duktape-LICENSE.txt"
[ -s "$lic/duktape-LICENSE.txt" ] || { echo 'Baufehler: Duktape-Lizenz nicht gefunden.' >&2; exit 1; }
