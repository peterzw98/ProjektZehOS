/* SPDX-License-Identifier: LGPL-2.1-or-later */
/* libzehos: duenne Bibliothek ueber /dev/zehos (Vertrag in docs/superpowers/plans/2026-12-01-ladybird-n5-plan.md).
 * Je Fenster ein memfd, in den zehos_present das Bild kopiert; der Kernel kopiert es mit ZEHOS_IOC_PRESENT weiter (N3).
 * Gebaut in pkgs/libzehos (libzehos.so.1) und pkgs/libzehos-dev (libzehos.a) aus derselben Datei. */
#define _GNU_SOURCE
#include "zehos.h"

#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <pthread.h>
#include <stddef.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>

#define API __attribute__((visibility("default")))

/* Die Bibliothek kopiert Bilder dicht (stride = Breite) in den memfd; das Geraet nimmt stride_px bis
 * ZEHOS_MAX_STRIDE_PX, also muss jede erlaubte Breite darunter liegen. */
_Static_assert(ZEHOS_MAX_WIDTH <= ZEHOS_MAX_STRIDE_PX, "dichtes Bild ueberschreitet die Zeilenlaenge des Geraets");

/* Fenster je Prozess sind auf 4 begrenzt; die Tabelle ist groesser, damit geerbte fds nach fork oder Fenster
 * mehrerer Threads nicht an der Tabelle scheitern, sondern am Kernel (-EMFILE). */
#define SLOTS 16

struct window {
    int fd;          /* -1 = frei */
    int memfd;
    void *map;       /* MAP_SHARED auf memfd, Groesse cap */
    size_t cap;
    int closed;      /* Fenster geschlossen erkannt (read == 0, POLLHUP oder -EPIPE) */
};

static struct window windows[SLOTS] = {
    [0 ... SLOTS - 1] = { .fd = -1, .memfd = -1 }
};
/* Schuetzt nur Belegen und Freigeben der Tabelle. Ein fd darf nicht gleichzeitig in zehos_close und einem anderen
 * Aufruf stecken (wie bei close(2) selbst); Aufrufe fuer verschiedene Fenster laufen ohne Sperre nebeneinander. */
static pthread_mutex_t table_lock = PTHREAD_MUTEX_INITIALIZER;

static struct window *find(int fd)
{
    if (fd < 0)
        return NULL;
    pthread_mutex_lock(&table_lock);
    struct window *found = NULL;
    for (int i = 0; i < SLOTS; i++) {
        if (windows[i].fd == fd) {
            found = &windows[i];
            break;
        }
    }
    pthread_mutex_unlock(&table_lock);
    return found;
}

static size_t page_round(size_t n)
{
    size_t page = (size_t)sysconf(_SC_PAGESIZE);
    return (n + page - 1) / page * page;
}

/* Vergroessert memfd und Abbildung auf mindestens need Bytes. Der Puffer waechst nur (Typ 10 kann die Groesse wechseln). */
static int reserve(struct window *w, size_t need)
{
    if (need <= w->cap)
        return 0;
    size_t cap = page_round(need);
    if (ftruncate(w->memfd, (off_t)cap) != 0)
        return -errno;
    void *map = mmap(NULL, cap, PROT_READ | PROT_WRITE, MAP_SHARED, w->memfd, 0);
    if (map == MAP_FAILED)
        return -errno;
    if (w->map)
        munmap(w->map, w->cap);
    w->map = map;
    w->cap = cap;
    return 0;
}

static int present_frame(struct window *w, uint32_t format, uint32_t width, uint32_t height, uint32_t palette_offset)
{
    struct zehos_frame frame = {
        .memfd = w->memfd, .format = format, .offset = 0,
        .width = width, .height = height, .stride_px = width, .palette_offset = palette_offset,
    };
    /* Kein Wiederholen bei EINTR: PRESENT blockiert bei verdecktem Fenster beliebig lange, und ein Programm mit
     * Signal-Flag (etwa SIGTERM) muss es nach dem Handler pruefen koennen. -EINTR geht an den Aufrufer, der das
     * idempotente Bild erneut zeigen darf. */
    if (ioctl(w->fd, ZEHOS_IOC_PRESENT, &frame) == 0)
        return 0;
    if (errno == EPIPE)
        w->closed = 1;
    return -errno;
}

static int valid_size(int w, int h)
{
    return w >= 1 && w <= ZEHOS_MAX_WIDTH && h >= 1 && h <= ZEHOS_MAX_HEIGHT;
}

API int zehos_open(const char *title, int width, int height)
{
    if (!valid_size(width, height))
        return -EINVAL;
    struct zehos_create create = { .width = (uint32_t)width, .height = (uint32_t)height };
    if (title) {
        /* Auf 63 Bytes kuerzen, ohne eine UTF-8-Folge zu zerschneiden (Folgebytes 10xxxxxx). */
        size_t n = strnlen(title, ZEHOS_TITLE_MAX);
        if (n >= ZEHOS_TITLE_MAX) {
            n = ZEHOS_TITLE_MAX - 1;
            while (n > 0 && ((unsigned char)title[n] & 0xC0) == 0x80)
                n--;
        }
        memcpy(create.title, title, n);
    }

    pthread_mutex_lock(&table_lock);
    struct window *slot = NULL;
    for (int i = 0; i < SLOTS && !slot; i++) {
        if (windows[i].fd == -1)
            slot = &windows[i];
    }
    if (!slot) {
        pthread_mutex_unlock(&table_lock);
        return -EMFILE;
    }
    /* Platz reservieren, bis das Fenster steht; -2 ist nie ein gueltiger fd. */
    slot->fd = -2;
    pthread_mutex_unlock(&table_lock);

    int err;
    /* O_NONBLOCK, damit zehos_poll_event ohne poll(2) auf dem Geraet (N4) 0 liefern kann. */
    int fd = open("/dev/zehos", O_RDWR | O_NONBLOCK | O_CLOEXEC);
    if (fd < 0) {
        err = -errno;
        goto free_slot;
    }
    if (ioctl(fd, ZEHOS_IOC_CREATE, &create) != 0) {
        err = -errno;
        goto close_fd;
    }
    struct window w = { .fd = fd, .memfd = memfd_create("zehos-frame", MFD_CLOEXEC) };
    if (w.memfd < 0) {
        err = -errno;
        goto close_fd;
    }
    /* Startgroesse = Fenstergroesse in 32 Bit; spaetere groessere Bilder vergroessern den Puffer. */
    err = reserve(&w, (size_t)width * (size_t)height * 4);
    if (err) {
        close(w.memfd);
        goto close_fd;
    }
    pthread_mutex_lock(&table_lock);
    *slot = w;
    pthread_mutex_unlock(&table_lock);
    return fd;

close_fd:
    close(fd);
free_slot:
    pthread_mutex_lock(&table_lock);
    slot->fd = -1;
    pthread_mutex_unlock(&table_lock);
    return err;
}

API int zehos_present(int fd, const uint32_t *pixels, int w, int h, int stride_px)
{
    struct window *win = find(fd);
    if (!win)
        return -EBADF;
    if (!pixels || !valid_size(w, h) || stride_px < w)
        return -EINVAL;
    size_t row = (size_t)w * 4;
    int err = reserve(win, row * (size_t)h);
    if (err)
        return err;
    /* Dicht in den memfd kopieren (stride = w): stride_px des Programms darf groesser als 4096 sein. */
    unsigned char *dst = win->map;
    for (int y = 0; y < h; y++)
        memcpy(dst + (size_t)y * row, pixels + (size_t)y * (size_t)stride_px, row);
    return present_frame(win, ZEHOS_FORMAT_XRGB8888, (uint32_t)w, (uint32_t)h, 0);
}

API int zehos_present_indexed(int fd, const uint8_t *idx, const uint32_t pal[256], int w, int h)
{
    struct window *win = find(fd);
    if (!win)
        return -EBADF;
    if (!idx || !pal || !valid_size(w, h))
        return -EINVAL;
    size_t pixels = (size_t)w * (size_t)h;
    /* Palette auf 4 Bytes ausgerichtet hinter dem Bild. */
    size_t palette_offset = (pixels + 3) & ~(size_t)3;
    int err = reserve(win, palette_offset + 256 * 4);
    if (err)
        return err;
    unsigned char *dst = win->map;
    memcpy(dst, idx, pixels);
    memcpy(dst + palette_offset, pal, 256 * 4);
    return present_frame(win, ZEHOS_FORMAT_INDEXED8, (uint32_t)w, (uint32_t)h, (uint32_t)palette_offset);
}

API int zehos_poll_event(int fd, zehos_event *ev)
{
    struct window *win = find(fd);
    if (!win)
        return -EBADF;
    if (!ev)
        return -EINVAL;
    zehos_event e;
    ssize_t n;
    while ((n = read(fd, &e, sizeof e)) < 0 && errno == EINTR)
        ;
    if (n == (ssize_t)sizeof e) {
        *ev = e;
        return 1;
    }
    if (n == 0) {
        /* Ende der Datei: Fenster geschlossen und keine Ereignisse mehr. */
        win->closed = 1;
        return 0;
    }
    if (n > 0)
        return -EIO; /* das Geraet liefert nur ganze Ereignisse */
    if (errno == EAGAIN)
        return 0;
    return -errno;
}

API int zehos_pointer_capture(int fd, int on)
{
    if (!find(fd))
        return -EBADF;
    uint32_t value = on ? 1u : 0u;
    if (ioctl(fd, ZEHOS_IOC_POINTER_CAPTURE, &value) != 0)
        return -errno;
    return 0;
}

/* API 2: Zwischenablage. Laenge und Zeiger gehen unveraendert an den Kernel; er prueft Grenzen, Fokus und den Speicher (-EFAULT). */
API int zehos_clipboard_set(int fd, const char *utf8, size_t length)
{
    if (!find(fd))
        return -EBADF;
    if (length > ZEHOS_CLIP_MAX)
        return -E2BIG;
    if (length > 0 && !utf8)
        return -EFAULT;
    struct zehos_clip clip = { .data = (uint64_t)(uintptr_t)utf8, .length = (uint32_t)length, .reserved = 0 };
    if (ioctl(fd, ZEHOS_IOC_CLIP_SET, &clip) != 0)
        return -errno;
    return 0;
}

API int zehos_clipboard_get(int fd, char *buf, size_t capacity)
{
    if (!find(fd))
        return -EBADF;
    if (capacity > 0 && !buf)
        return -EFAULT;
    /* Mehr als ZEHOS_CLIP_MAX liefert der Kernel nie; ein groesserer Puffer wird nur bis dahin angeboten. */
    struct zehos_clip clip = { .data = (uint64_t)(uintptr_t)buf,
                               .length = (uint32_t)(capacity > ZEHOS_CLIP_MAX ? ZEHOS_CLIP_MAX : capacity), .reserved = 0 };
    int r = ioctl(fd, ZEHOS_IOC_CLIP_GET, &clip);
    return r < 0 ? -errno : r;
}

API int zehos_fullscreen(int fd, int on)
{
    if (!find(fd))
        return -EBADF;
    uint32_t value = on ? 1u : 0u;
    if (ioctl(fd, ZEHOS_IOC_FULLSCREEN, &value) != 0)
        return -errno;
    return 0;
}

API int zehos_should_exit(int fd)
{
    struct window *win = find(fd);
    if (!win)
        return 1;
    if (win->closed)
        return 1;
    /* POLLHUP nach dem Schliessen (Vertrag); ohne poll am Geraet (vor N4) bleibt es bei read == 0 und -EPIPE. */
    struct pollfd p = { .fd = fd, .events = 0 };
    if (poll(&p, 1, 0) == 1 && (p.revents & POLLHUP))
        win->closed = 1;
    return win->closed;
}

API void zehos_close(int fd)
{
    pthread_mutex_lock(&table_lock);
    for (int i = 0; i < SLOTS; i++) {
        struct window *w = &windows[i];
        if (w->fd != fd || fd < 0)
            continue;
        if (w->map)
            munmap(w->map, w->cap);
        close(w->memfd);
        *w = (struct window){ .fd = -1, .memfd = -1 };
        break;
    }
    pthread_mutex_unlock(&table_lock);
    if (fd >= 0)
        close(fd);
}
