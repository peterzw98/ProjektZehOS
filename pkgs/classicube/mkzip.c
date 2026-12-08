/* mkzip: legt texpacks/default.zip (N5-F) und audio/default.zip (AUD-9) fuer ClassiCube an. Der Builder hat weder zip noch Python; ClassiCube liest
   ungepackte Eintraege (Methode 0, Deflate.c). Feste Zeitstempel halten das Archiv bytegleich.
   Aufruf: mkzip <ziel.zip> <datei>...; Eintragsname ist der Dateiname ohne Ordner.
   SPDX-License-Identifier: GPL-2.0-or-later */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define MAX_FILES 64 /* audio/default.zip (AUD-9) hat 36 Eintraege; ClassiCube liest bis zu 128 je Archiv */
#define DOS_TIME 0x0000u /* 00:00:00 */
#define DOS_DATE 0x5D70u /* 16.11.2026 wie build.py der Wasm-Fassung */

static uint32_t crc_table[256];

static void crc_init(void) {
    for (uint32_t n = 0; n < 256; n++) {
        uint32_t c = n;
        for (int k = 0; k < 8; k++) c = c & 1 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        crc_table[n] = c;
    }
}

static uint32_t crc32(const unsigned char* data, size_t length) {
    uint32_t c = 0xFFFFFFFFu;
    for (size_t i = 0; i < length; i++) c = crc_table[(c ^ data[i]) & 0xFF] ^ (c >> 8);
    return c ^ 0xFFFFFFFFu;
}

static void put16(FILE* f, unsigned v) { fputc(v & 0xFF, f); fputc((v >> 8) & 0xFF, f); }
static void put32(FILE* f, uint32_t v) { put16(f, v & 0xFFFF); put16(f, v >> 16); }

static void fail(const char* what, const char* name) {
    fprintf(stderr, "mkzip: %s: %s\n", what, name);
    exit(1);
}

int main(int argc, char** argv) {
    const char* names[MAX_FILES];
    uint32_t crcs[MAX_FILES], sizes[MAX_FILES], offsets[MAX_FILES];
    int count = argc - 2;
    if (count < 1 || count > MAX_FILES) { fprintf(stderr, "Aufruf: mkzip <ziel.zip> <datei>...\n"); return 2; }
    crc_init();

    FILE* out = fopen(argv[1], "wb");
    if (!out) fail("kann nicht schreiben", argv[1]);

    for (int i = 0; i < count; i++) {
        const char* path = argv[i + 2];
        const char* slash = strrchr(path, '/');
        names[i] = slash ? slash + 1 : path;

        FILE* in = fopen(path, "rb");
        if (!in || fseek(in, 0, SEEK_END) || ftell(in) < 0) fail("kann nicht lesen", path);
        long size = ftell(in);
        unsigned char* data = malloc(size ? (size_t)size : 1);
        rewind(in);
        if (!data || fread(data, 1, (size_t)size, in) != (size_t)size) fail("kann nicht lesen", path);
        fclose(in);

        crcs[i] = crc32(data, (size_t)size);
        sizes[i] = (uint32_t)size;
        offsets[i] = (uint32_t)ftell(out);
        put32(out, 0x04034b50u); put16(out, 10); put16(out, 0); put16(out, 0);
        put16(out, DOS_TIME); put16(out, DOS_DATE);
        put32(out, crcs[i]); put32(out, sizes[i]); put32(out, sizes[i]);
        put16(out, (unsigned)strlen(names[i])); put16(out, 0);
        fwrite(names[i], 1, strlen(names[i]), out);
        fwrite(data, 1, (size_t)size, out);
        free(data);
    }

    uint32_t directory = (uint32_t)ftell(out);
    for (int i = 0; i < count; i++) {
        put32(out, 0x02014b50u); put16(out, 10); put16(out, 10); put16(out, 0); put16(out, 0);
        put16(out, DOS_TIME); put16(out, DOS_DATE);
        put32(out, crcs[i]); put32(out, sizes[i]); put32(out, sizes[i]);
        put16(out, (unsigned)strlen(names[i])); put16(out, 0); put16(out, 0); put16(out, 0); put16(out, 0);
        put32(out, 0); put32(out, offsets[i]);
        fwrite(names[i], 1, strlen(names[i]), out);
    }
    uint32_t end = (uint32_t)ftell(out);
    put32(out, 0x06054b50u); put16(out, 0); put16(out, 0); put16(out, (unsigned)count); put16(out, (unsigned)count);
    put32(out, end - directory); put32(out, directory); put16(out, 0);
    if (fclose(out)) fail("Schreibfehler", argv[1]);
    return 0;
}
