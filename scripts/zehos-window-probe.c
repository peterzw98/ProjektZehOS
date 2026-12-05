/* Gastprobe N3-F: minimale native App ueber libzehos (/dev/zehos), gestartet aus dem Startmenue.
 * Gebaut von scripts/test-zehos-window-guest.py mit musl-gcc -static zusammen mit libzehos.c aus pkgs/libzehos.
 * Ausgaben gehen ohne Terminal als "LINUXRUN OUT" ins serielle Protokoll; das Skript liest daraus die Zeilen "ZPROBE ...".
 *   normal (ohne STUR): zeigt Bilder, meldet Tasten und Mausklicks, endet nach dem Schliessen des Fensters (should_exit).
 *         Nach dem ersten Klick zeigt es Bilder halber Groesse; Bildbestaetigungen (ZEHOS_EV_FRAME) meldet es als "ZPROBE shown ...".
 *   STUR: wie normal, startet aber einen Kindprozess und ignoriert danach should_exit und SIGTERM (beide Prozesse);
 *         der Kernel muss nach der Frist allen Prozessen des Laufs SIGTERM und dann SIGKILL schicken.
 *   NOWAIT (SDL-K): zwei Fenster A und B ueber ZEHOS_IOC_PRESENT_NOWAIT mit eigenem memfd. Erstes Bild -EAGAIN (macht sichtbar),
 *         POLLOUT, dann 0; B nimmt A den Fokus: A -EAGAIN ohne POLLOUT, ohne dass das Programm haengt. Nach dem Schliessen von B
 *         meldet A wieder POLLOUT und nimmt Bilder; danach endet es wie normal ueber X. */
#define _GNU_SOURCE
#include <zehos/zehos.h>

#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>
#include <unistd.h>
#ifdef NOWAIT
#include <errno.h>
#include <poll.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#endif

/* Fenster groesser als 800x560, damit der Desktop es mittig setzt: Lage und Schliessen-Feld haengen dann nicht von
 * frueher geoeffneten Fenstern ab (Desktop.OpenApplication). */
#define WIDTH 1000
#define HEIGHT 700
/* Fuellfarbe, die das Skript im Bildschirmfoto in der Fenstermitte sucht. */
#define COLOR 0x0030A050u

static uint32_t pixels[WIDTH * HEIGHT];

static void say(const char *text)
{
    /* Eine Zeile je write, damit die Zeile nicht mit Ausgaben des Kindes vermischt wird. */
    (void)!write(1, text, __builtin_strlen(text));
}

static void nap(long ms)
{
    struct timespec t = { ms / 1000, (ms % 1000) * 1000000L };
    nanosleep(&t, NULL);
}

#ifdef NOWAIT
/* Noch nicht in zehos.h (libzehos folgt getrennt): wie ZEHOS_IOC_PRESENT, wartet aber nie (-EAGAIN). */
#ifndef ZEHOS_IOC_PRESENT_NOWAIT
#define ZEHOS_IOC_PRESENT_NOWAIT _IOW('Z', 4, struct zehos_frame)
#endif

static int memfd = -1;

/* Bild in den eigenen memfd und NOWAIT; 0 oder -errno. */
static int present_nowait(int fd)
{
    struct zehos_frame f = { .memfd = memfd, .format = ZEHOS_FORMAT_XRGB8888, .width = WIDTH, .height = HEIGHT, .stride_px = WIDTH };
    return ioctl(fd, ZEHOS_IOC_PRESENT_NOWAIT, &f) == 0 ? 0 : -errno;
}

/* poll auf POLLOUT; liefert revents (0 nach der Frist). */
static int pollout(int fd, int ms)
{
    struct pollfd p = { .fd = fd, .events = POLLOUT };
    int n;
    while ((n = poll(&p, 1, ms)) < 0 && errno == EINTR)
        ;
    return n == 1 ? p.revents : 0;
}

static void report(const char *what, int value)
{
    char line[96];
    snprintf(line, sizeof line, "ZPROBE %s %d\n", what, value);
    say(line);
}

/* Erstes Bild eines Fensters: -EAGAIN, POLLOUT nach dem Aufstellen, dann 0. */
static int first_frames(int fd, const char *name)
{
    char what[48];
    int rc = present_nowait(fd);
    snprintf(what, sizeof what, "%s first", name);
    report(what, rc);
    int rev = pollout(fd, 20000);
    snprintf(what, sizeof what, "%s pollout", name);
    report(what, rev);
    rc = present_nowait(fd);
    snprintf(what, sizeof what, "%s ok", name);
    report(what, rc);
    return rc == 0 && (rev & POLLOUT) ? 0 : -1;
}

int main(void)
{
    memfd = memfd_create("znowait", MFD_CLOEXEC);
    size_t bytes = sizeof pixels;
    uint32_t *map = memfd < 0 || ftruncate(memfd, (off_t)bytes) != 0 ? MAP_FAILED
        : mmap(NULL, bytes, PROT_READ | PROT_WRITE, MAP_SHARED, memfd, 0);
    if (map == MAP_FAILED) {
        report("memfd", -errno);
        return 2;
    }
    for (int i = 0; i < WIDTH * HEIGHT; i++)
        map[i] = COLOR;
    int a = zehos_open("ZNoWait A", WIDTH, HEIGHT);
    if (a < 0 || first_frames(a, "a") != 0)
        return 2;
    say("ZPROBE frame\n");
    int b = zehos_open("ZNoWait B", WIDTH, HEIGHT);
    if (b < 0 || first_frames(b, "b") != 0)
        return 2;
    /* A ist jetzt inaktiv: NOWAIT darf nicht warten. Der Desktop zeichnet A erst im naechsten Durchlauf inaktiv; bis zu 2 s. */
    int rc = 0;
    for (int i = 0; i < 200 && (rc = present_nowait(a)) == 0; i++)
        nap(10);
    report("a inactive", rc);
    report("a inactive pollout", pollout(a, 0));
    /* B weiter zeigen, bis der Benutzer es schliesst. */
    while (!zehos_should_exit(b)) {
        (void)present_nowait(b);
        nap(16);
    }
    zehos_close(b);
    say("ZPROBE b closed\n");
    int rev = pollout(a, 20000);
    report("a pollout again", rev);
    report("a ok again", present_nowait(a));
    while (!zehos_should_exit(a)) {
        (void)present_nowait(a);
        nap(16);
    }
    zehos_close(a);
    say("ZPROBE exit\n");
    return 0;
}
#else
int main(void)
{
    char line[96];
    int fd = zehos_open("ZProbe", WIDTH, HEIGHT);
    if (fd < 0) {
        snprintf(line, sizeof line, "ZPROBE open %d\n", fd);
        say(line);
        return 2;
    }
    say("ZPROBE open ok\n");
    for (int i = 0; i < WIDTH * HEIGHT; i++)
        pixels[i] = COLOR;

    int frames = 0, width = WIDTH, height = HEIGHT;
#ifdef STUR
    int ignored = 0;
#endif
    for (;;) {
        int rc = zehos_present(fd, pixels, width, height, width);
        if (rc == 0 && frames++ == 0)
            say("ZPROBE frame\n");
        zehos_event ev;
        while ((rc = zehos_poll_event(fd, &ev)) == 1) {
            if (ev.type == ZEHOS_EV_KEY_DOWN) {
                snprintf(line, sizeof line, "ZPROBE key %d\n", (int)ev.code);
                say(line);
            } else if (ev.type == ZEHOS_EV_BUTTON_DOWN) {
                snprintf(line, sizeof line, "ZPROBE button %d %d %d\n", (int)ev.code, (int)ev.x, (int)ev.y);
                say(line);
                /* Groessenwechsel wie nach einem Resize: Klicks bis zur Bestaetigung gehoeren noch zum alten Bild. */
                width = WIDTH / 2;
                height = HEIGHT / 2;
            } else if (ev.type == ZEHOS_EV_FRAME) {
                snprintf(line, sizeof line, "ZPROBE shown %d %d %d\n", (int)ev.code, (int)ev.x, (int)ev.y);
                say(line);
            }
        }
        if (zehos_should_exit(fd)) {
#ifndef STUR
            zehos_close(fd);
            say("ZPROBE exit\n");
            return 0;
#else
            if (!ignored) {
                ignored = 1;
                /* Beide Prozesse ignorieren SIGTERM; erst SIGKILL an alle Prozesse des Laufs beendet den Lauf. */
                signal(SIGTERM, SIG_IGN);
                pid_t child = fork();
                if (child == 0) {
                    for (;;)
                        nap(1000);
                }
                snprintf(line, sizeof line, "ZPROBE ignore child=%d\n", (int)child);
                say(line);
            }
#endif
        }
        /* Nach dem Schliessen liefert present sofort -EPIPE; ohne Pause liefe die Schleife heiss. */
        nap(rc < 0 || zehos_should_exit(fd) ? 50 : 16);
    }
}
#endif
