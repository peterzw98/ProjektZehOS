/* Hosttest fuer pkgs/libzehos/libzehos.c (glibc, gcc): /dev/zehos wird per --wrap=open/--wrap=ioctl durch ein
 * Socketpaar und eine Aufzeichnung der ioctls ersetzt. Prueft Vertrag (Groessen, ioctl-Nummern) und Bibliothekslogik. */
#define _GNU_SOURCE
#include "zehos.h"

#include <errno.h>
#include <fcntl.h>
#include <stdarg.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/socket.h>
#include <unistd.h>

static int peer = -1;             /* Kernelseite des Socketpaars */
static struct zehos_create last_create;
static unsigned char frame_copy[1920 * 1200 * 4 + 4096];
static struct zehos_frame last_frame;
static uint32_t last_capture = 99;
static int present_errno;         /* != 0: naechstes PRESENT scheitert damit */
static char clip_store[ZEHOS_CLIP_MAX];  /* nachgebildete Ablage des Kernels */
static uint32_t clip_length;
static struct zehos_clip last_clip;
static uint32_t last_fullscreen = 99;

int __real_open(const char *path, int flags, ...);
int __wrap_open(const char *path, int flags, ...)
{
    if (strcmp(path, "/dev/zehos") != 0) {
        va_list ap;
        va_start(ap, flags);
        int mode = va_arg(ap, int);
        va_end(ap);
        return __real_open(path, flags, mode);
    }
    if (!(flags & O_NONBLOCK) || !(flags & O_CLOEXEC) || (flags & O_ACCMODE) != O_RDWR) {
        errno = EINVAL;
        return -1;
    }
    int sv[2];
    if (socketpair(AF_UNIX, SOCK_SEQPACKET | SOCK_NONBLOCK, 0, sv) != 0)
        return -1;
    peer = sv[1];
    return sv[0];
}

int __real_ioctl(int fd, unsigned long req, ...);
int __wrap_ioctl(int fd, unsigned long req, ...)
{
    va_list ap;
    va_start(ap, req);
    void *arg = va_arg(ap, void *);
    va_end(ap);
    (void)fd;
    if (req == ZEHOS_IOC_CREATE) {
        memcpy(&last_create, arg, sizeof last_create);
        return 0;
    }
    if (req == ZEHOS_IOC_PRESENT) {
        if (present_errno) {
            errno = present_errno;
            present_errno = 0;
            return -1;
        }
        memcpy(&last_frame, arg, sizeof last_frame);
        size_t bytes = last_frame.format == 1 ? (size_t)last_frame.stride_px * last_frame.height * 4
                                              : (size_t)last_frame.palette_offset + 1024;
        if (pread(last_frame.memfd, frame_copy, bytes, (off_t)last_frame.offset) != (ssize_t)bytes) {
            errno = EFAULT;
            return -1;
        }
        return 0;
    }
    if (req == ZEHOS_IOC_POINTER_CAPTURE) {
        last_capture = *(uint32_t *)arg;
        return 0;
    }
    if (req == ZEHOS_IOC_CLIP_SET) {
        memcpy(&last_clip, arg, sizeof last_clip);
        memcpy(clip_store, (const void *)(uintptr_t)last_clip.data, last_clip.length);
        clip_length = last_clip.length;
        return 0;
    }
    if (req == ZEHOS_IOC_CLIP_GET) {
        memcpy(&last_clip, arg, sizeof last_clip);
        uint32_t n = last_clip.length < clip_length ? last_clip.length : clip_length;
        if (n)
            memcpy((void *)(uintptr_t)last_clip.data, clip_store, n);
        return (int)clip_length;
    }
    if (req == ZEHOS_IOC_FULLSCREEN) {
        last_fullscreen = *(uint32_t *)arg;
        return 0;
    }
    errno = ENOTTY;
    return -1;
}

#define CHECK(c) do { if (!(c)) { fprintf(stderr, "FEHLER %s:%d: %s\n", __FILE__, __LINE__, #c); return 1; } } while (0)

int main(void)
{
    /* Vertrag: ioctl-Nummern wie Linux _IOW('Z', n, T). */
    CHECK(ZEHOS_IOC_CREATE == 0x40485a01ul);
    CHECK(ZEHOS_IOC_PRESENT == 0x40205a02ul);
    CHECK(ZEHOS_IOC_POINTER_CAPTURE == 0x40045a03ul);
    /* API 2: _IOW/_IOWR('Z', 5..7); _IOWR hat Richtung 3 in Bit 30/31. */
    CHECK(ZEHOS_API_VERSION == 2);
    CHECK(ZEHOS_IOC_CLIP_SET == 0x40105a05ul);
    CHECK(ZEHOS_IOC_CLIP_GET == 0xc0105a06ul);
    CHECK(ZEHOS_IOC_FULLSCREEN == 0x40045a07ul);
    CHECK(offsetof(struct zehos_clip, length) == 8 && offsetof(struct zehos_clip, reserved) == 12);
    CHECK(offsetof(struct zehos_frame, offset) == 8 && offsetof(struct zehos_frame, palette_offset) == 28);

    CHECK(zehos_open("x", 0, 10) == -EINVAL);
    CHECK(zehos_open("x", 1921, 10) == -EINVAL);
    CHECK(zehos_present(42, (const uint32_t *)frame_copy, 1, 1, 1) == -EBADF);

    /* Titel ueber 63 Bytes: an der UTF-8-Grenze gekuerzt ("ä" = 2 Bytes an Byte 62/63). */
    char title[80];
    memset(title, 'a', sizeof title);
    memcpy(title + 62, "\xc3\xa4", 2);
    title[79] = 0;
    int fd = zehos_open(title, 320, 200);
    CHECK(fd >= 0);
    CHECK(last_create.width == 320 && last_create.height == 200);
    CHECK(strlen(last_create.title) == 62);

    /* 32 Bit mit stride > w: dicht im memfd. */
    static uint32_t px[4 * 3];
    for (int i = 0; i < 12; i++)
        px[i] = 0x00010000u * (uint32_t)i + 7;
    CHECK(zehos_present(fd, px, 3, 2, 4) == 0);
    CHECK(last_frame.format == 1 && last_frame.width == 3 && last_frame.height == 2 && last_frame.stride_px == 3);
    uint32_t got[6];
    memcpy(got, frame_copy, sizeof got);
    CHECK(got[0] == px[0] && got[2] == px[2] && got[3] == px[4] && got[5] == px[6]);
    CHECK(zehos_present(fd, px, 3, 2, 2) == -EINVAL);

    /* Groesseres Bild als das Fenster: Puffer waechst. */
    static uint32_t big[1920 * 1200];
    big[1920 * 1200 - 1] = 0x123456;
    CHECK(zehos_present(fd, big, 1920, 1200, 1920) == 0);
    CHECK(((uint32_t *)frame_copy)[1920 * 1200 - 1] == 0x123456);

    /* Indiziert: Palette auf 4 Bytes ausgerichtet hinter dem Bild. */
    uint8_t idx[5 * 3];
    uint32_t pal[256];
    for (int i = 0; i < 15; i++)
        idx[i] = (uint8_t)i;
    for (int i = 0; i < 256; i++)
        pal[i] = 0xff00u + (uint32_t)i;
    CHECK(zehos_present_indexed(fd, idx, pal, 5, 3) == 0);
    CHECK(last_frame.format == 2 && last_frame.palette_offset == 16 && last_frame.stride_px == 5);
    CHECK(frame_copy[14] == 14 && ((uint32_t *)(frame_copy + 16))[255] == 0xffffu);

    /* Ereignisse: keins -> 0, eins -> 1, Ende der Datei -> 0 und should_exit. */
    zehos_event ev;
    CHECK(zehos_poll_event(fd, &ev) == 0);
    CHECK(zehos_should_exit(fd) == 0);
    zehos_event in = { 4, 0, 10, 20 };
    CHECK(write(peer, &in, sizeof in) == (ssize_t)sizeof in);
    CHECK(zehos_poll_event(fd, &ev) == 1 && ev.type == 4 && ev.x == 10 && ev.y == 20);

    CHECK(zehos_pointer_capture(fd, 5) == 0 && last_capture == 1);
    CHECK(zehos_pointer_capture(fd, 0) == 0 && last_capture == 0);

    present_errno = EAGAIN;
    CHECK(zehos_present(fd, px, 1, 1, 1) == -EAGAIN);
    CHECK(zehos_should_exit(fd) == 0);

    shutdown(peer, SHUT_WR);
    CHECK(zehos_poll_event(fd, &ev) == 0);
    CHECK(zehos_should_exit(fd) == 1);
    zehos_close(fd);
    CHECK(zehos_poll_event(fd, &ev) == -EBADF);

    /* Ein Signal im blockierenden PRESENT kommt als -EINTR zurueck (kein stilles Wiederholen). */
    fd = zehos_open("eintr", 10, 10);
    CHECK(fd >= 0);
    present_errno = EINTR;
    CHECK(zehos_present(fd, px, 1, 1, 1) == -EINTR);
    CHECK(zehos_should_exit(fd) == 0);
    CHECK(zehos_present(fd, px, 1, 1, 1) == 0);
    zehos_close(fd);

    /* -EPIPE aus PRESENT zaehlt als geschlossen. */
    fd = zehos_open(NULL, 10, 10);
    CHECK(fd >= 0 && last_create.title[0] == 0);
    present_errno = EPIPE;
    CHECK(zehos_present(fd, px, 1, 1, 1) == -EPIPE);
    CHECK(zehos_should_exit(fd) == 1);
    zehos_close(fd);

    /* API 2: Ablage und Vollbild reichen Zeiger, Laenge und Wert unveraendert durch; Grenzen vor dem Kernel. */
    CHECK(zehos_clipboard_set(42, "x", 1) == -EBADF);
    CHECK(zehos_clipboard_get(42, NULL, 0) == -EBADF);
    CHECK(zehos_fullscreen(42, 1) == -EBADF);
    fd = zehos_open("clip", 10, 10);
    CHECK(fd >= 0);
    CHECK(zehos_clipboard_set(fd, "x", ZEHOS_CLIP_MAX + 1) == -E2BIG);
    CHECK(zehos_clipboard_set(fd, NULL, 1) == -EFAULT);
    CHECK(zehos_clipboard_set(fd, "Gr\xc3\xbc\xc3\x9f" "e", 7) == 0);
    CHECK(last_clip.length == 7 && last_clip.reserved == 0);
    CHECK(zehos_clipboard_get(fd, NULL, 0) == 7);
    char small[3];
    CHECK(zehos_clipboard_get(fd, small, sizeof small) == 7);
    CHECK(last_clip.length == 3 && memcmp(small, "Gr\xc3", 3) == 0);
    char whole[16];
    CHECK(zehos_clipboard_get(fd, whole, sizeof whole) == 7 && memcmp(whole, "Gr\xc3\xbc\xc3\x9f" "e", 7) == 0);
    CHECK(zehos_clipboard_get(fd, NULL, 4) == -EFAULT);
    CHECK(zehos_fullscreen(fd, 5) == 0 && last_fullscreen == 1);
    CHECK(zehos_fullscreen(fd, 0) == 0 && last_fullscreen == 0);
    zehos_close(fd);

    /* Tabelle: 16 Fenster in der Bibliothek, das 17. -EMFILE (die 4er-Grenze setzt der Kernel). */
    int fds[16];
    for (int i = 0; i < 16; i++)
        CHECK((fds[i] = zehos_open("t", 1, 1)) >= 0);
    CHECK(zehos_open("t", 1, 1) == -EMFILE);
    for (int i = 0; i < 16; i++)
        zehos_close(fds[i]);
    puts("libzehos-host ok");
    return 0;
}
