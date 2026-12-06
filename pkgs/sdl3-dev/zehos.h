/* SPDX-License-Identifier: LGPL-2.1-or-later */
/* zehos/zehos.h: C-Schnittstelle zu /dev/zehos (Fenster, Bild, Eingabe) fuer native ZehOS-Programme.
 * Vertrag: docs/superpowers/plans/2026-12-01-ladybird-n5-plan.md, Abschnitt "Vertrag libzehos".
 * Die Funktionen bilden zehos_v1 der Wasm-Apps eins zu eins nach; Fehler kommen als -errno zurueck, nie ueber errno. */
#ifndef ZEHOS_ZEHOS_H
#define ZEHOS_ZEHOS_H

#include <stddef.h>
#include <stdint.h>
#include <sys/ioctl.h>

#ifdef __cplusplus
extern "C" {
#endif

#define ZEHOS_API_VERSION 2 /* 2: Zwischenablage und Vollbild (#831 Paket 6) */

/* Ereignis wie poll_event in zehos_v1: vier Little-Endian-i32, Typen siehe docs/PAKETE_ERSTELLEN.md. */
typedef struct { int32_t type, code, x, y; } zehos_event;

enum {
    ZEHOS_EV_KEY_DOWN = 1,
    ZEHOS_EV_KEY_UP = 2,
    ZEHOS_EV_TEXT = 3,
    ZEHOS_EV_POINTER_MOVE = 4,
    ZEHOS_EV_BUTTON_DOWN = 5,
    ZEHOS_EV_BUTTON_UP = 6,
    ZEHOS_EV_WHEEL = 7,
    ZEHOS_EV_RESET = 8,
    ZEHOS_EV_POINTER_DELTA = 9,
    ZEHOS_EV_RESIZE = 10,
    /* Bild gezeigt (nur /dev/zehos): code = Folgenummer des PRESENT (1, 2, ... je Fenster, nur erfolgreiche), x/y = dessen Groesse.
     * Kommt beim ersten gezeigten Bild und bei jeder Groessenaenderung des gezeigten Bildes; Zeigerkoordinaten davor gehoeren
     * zum vorher gezeigten Bild, danach zu diesem. */
    ZEHOS_EV_FRAME = 11,
    /* API 2: Vollbild an (code = 1) oder aus (code = 0). Kommt bei jeder Aenderung, auch wenn ZehOS das Vollbild beendet
     * (Esc/F4 zur Textshell, anderes Fenster aktiv, Sitzungswechsel); danach folgt ZEHOS_EV_RESIZE mit der neuen Groesse. */
    ZEHOS_EV_FULLSCREEN = 12
};

/* Grenzen des Geraets: Wunschgroesse und Bildgroesse wie present, Zeilenlaenge des Bildes im memfd. */
#define ZEHOS_MAX_WIDTH 1920
#define ZEHOS_MAX_HEIGHT 1200
#define ZEHOS_MAX_STRIDE_PX 4096 /* Grenze von zehos_frame.stride_px beim direkten ioctl */
#define ZEHOS_MAX_WINDOWS 4
#define ZEHOS_TITLE_MAX 64

/* Bildformate fuer struct zehos_frame.format. */
#define ZEHOS_FORMAT_XRGB8888 1u
#define ZEHOS_FORMAT_INDEXED8 2u

/* Geraeteschnittstelle (ioctl); Programme nutzen normalerweise nur die Funktionen unten. */
struct zehos_create {
    uint32_t width, height;       /* 1..1920 / 1..1200 */
    char title[ZEHOS_TITLE_MAX];  /* UTF-8, mit NUL */
};

struct zehos_frame {
    int32_t memfd;                /* memfd_create des Programms, der Kernel kopiert daraus */
    uint32_t format;              /* ZEHOS_FORMAT_* */
    uint64_t offset;              /* Bildanfang im memfd */
    uint32_t width, height, stride_px;
    uint32_t palette_offset;      /* nur INDEXED8: 256 x u32 0x00RRGGBB im selben memfd */
};

#define ZEHOS_IOC_CREATE _IOW('Z', 1, struct zehos_create)
#define ZEHOS_IOC_PRESENT _IOW('Z', 2, struct zehos_frame)
#define ZEHOS_IOC_POINTER_CAPTURE _IOW('Z', 3, uint32_t)

/* API 2: systemweite Zwischenablage (nur Text, UTF-8 ohne NUL) und Vollbild. */
#define ZEHOS_CLIP_MAX 65536
struct zehos_clip {
    uint64_t data;                /* Zeiger auf den Text (SET) bzw. den Puffer (GET) */
    uint32_t length;              /* SET: Laenge in Bytes (<= ZEHOS_CLIP_MAX); GET: Groesse des Puffers */
    uint32_t reserved;            /* 0 */
};
#define ZEHOS_IOC_CLIP_SET _IOW('Z', 5, struct zehos_clip)
#define ZEHOS_IOC_CLIP_GET _IOWR('Z', 6, struct zehos_clip)
#define ZEHOS_IOC_FULLSCREEN _IOW('Z', 7, uint32_t)

#if defined(__cplusplus)
static_assert(sizeof(zehos_event) == 16, "zehos_event");
static_assert(sizeof(struct zehos_create) == 72, "zehos_create");
static_assert(sizeof(struct zehos_frame) == 32, "zehos_frame");
static_assert(sizeof(struct zehos_clip) == 16, "zehos_clip");
#else
_Static_assert(sizeof(zehos_event) == 16, "zehos_event");
_Static_assert(sizeof(struct zehos_create) == 72, "zehos_create");
_Static_assert(sizeof(struct zehos_frame) == 32, "zehos_frame");
_Static_assert(sizeof(struct zehos_clip) == 16, "zehos_clip");
#endif

/* Fenster anlegen (open von /dev/zehos plus ZEHOS_IOC_CREATE); fd >= 0 oder -errno. Der fd ist O_NONBLOCK und O_CLOEXEC.
 * Den fd nur mit zehos_close schliessen: close(2) liesse den Eintrag der Bibliothek stehen, und ein spaeter unter
 * derselben Nummer geoeffneter fd wuerde fuer dieses Fenster gehalten. Kopien (dup, fork, geerbte fds) kennt die
 * Bibliothek nicht; sie liefert dafuer -EBADF. */
int  zehos_open(const char *title, int width, int height);
/* 32-Bit-Bild 0x00RRGGBB, stride_px in Pixeln (>= w); 0 oder -errno. Blockiert bei verdecktem oder inaktivem Fenster;
 * ein Signal bricht mit -EINTR ab (beide present-Funktionen), das Programm prueft sein Flag und ruft erneut auf. */
int  zehos_present(int fd, const uint32_t *pixels, int w, int h, int stride_px);
/* 8-Bit-Bild mit 256-Farben-Palette (0x00RRGGBB), Zeilen dicht (stride = w); 0 oder -errno. */
int  zehos_present_indexed(int fd, const uint8_t *idx, const uint32_t pal[256], int w, int h);
/* 1 Ereignis in *ev, 0 ohne Ereignis, -errno bei Fehler. Wartet nie. */
int  zehos_poll_event(int fd, zehos_event *ev);
/* Zeiger einfangen (1) oder freigeben (0); 0 oder -errno (-EAGAIN ohne Fokus). */
int  zehos_pointer_capture(int fd, int on);
/* 1, sobald das Fenster geschlossen wurde; das Programm muss dann zuegig enden (5 s, dann SIGTERM). */
int  zehos_should_exit(int fd);
/* API 2. Zwischenablage setzen (UTF-8, ungueltige Folgen ersetzt der Kernel); 0 oder -errno: -E2BIG ueber ZEHOS_CLIP_MAX,
 * -EAGAIN, wenn das Fenster nicht aktiv ist (die Ablage gilt nur fuer das aktive Fenster), -ENOTTY auf einem Kernel vor API 2. */
int  zehos_clipboard_set(int fd, const char *utf8, size_t length);
/* API 2. Kopiert hoechstens capacity Bytes der Ablage nach buf (ohne NUL) und liefert die volle Laenge, auch wenn sie groesser
 * als capacity ist (dann mit groesserem Puffer erneut rufen; buf = NULL, capacity = 0 fragt nur die Laenge ab); sonst -errno wie oben. */
int  zehos_clipboard_get(int fd, char *buf, size_t capacity);
/* API 2. Vollbild an (1) oder aus (0); 0 oder -errno (-EAGAIN fuer 1 ohne Fokus oder vor dem ersten Bild). Wirkt asynchron:
 * massgeblich ist ZEHOS_EV_FULLSCREEN, danach ZEHOS_EV_RESIZE. */
int  zehos_fullscreen(int fd, int on);
/* Fenster schliessen und Puffer freigeben. */
void zehos_close(int fd);

#ifdef __cplusplus
}
#endif

#endif
