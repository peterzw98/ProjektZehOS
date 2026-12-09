/* Gastprobe #1034: native App, die laufend Bilder abgibt, waehrend THREADS weitere Threads nur rechnen.
 * Gebaut von scripts/test-desktop-stall-guest.py mit musl-gcc -static zusammen mit libzehos.c aus pkgs/libzehos.
 * Mit einer CPU stehen die Rechenthreads (Klasse Normal wie jeder Programmthread) in derselben Warteschlange wie der Thread, der
 * PRESENT ruft. Hielt der Kernel beim Kopieren des Bildes die Fenstersperre, die auch der Desktop beim Zeichnen nimmt, und wurde der
 * Programmthread darin verdraengt, wartete der Desktop eine ganze Runde dieser Warteschlange ab.
 * HOG_MIB belegt zusaetzlich so viel Speicher und beschreibt jede Seite (Speicherdruck wie bei vielen Ladybird-Tabs).
 * Das Programm gibt SECONDS Sekunden lang Bilder ab, haelt das Fenster dann LINGER Sekunden offen und endet von selbst.
 * Ausgaben gehen ohne Terminal als "LINUXRUN OUT" ins serielle Protokoll ("ZLAST ..."). */
#define _GNU_SOURCE
#include <zehos/zehos.h>

#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>

#ifndef THREADS
#define THREADS 16
#endif
#ifndef HOG_MIB
#define HOG_MIB 0
#endif
#ifndef SECONDS
#define SECONDS 60
#endif
/* Nach dem Messabschnitt bleibt das Fenster so lange ohne neue Bilder offen; das Skript schaltet die Messung in dieser Zeit ab,
 * damit das Ende des Laufs (Threads, Prozess, Zuordnung von Home-Dateien auf der Hauptschleife) nicht mitgemessen wird. */
#ifndef LINGER
#define LINGER 0
#endif
/* Wie zehos-window-probe: groesser als 800x560, der Desktop setzt das Fenster mittig. */
#define WIDTH 1000
#define HEIGHT 700

static uint32_t pixels[WIDTH * HEIGHT];
static volatile int stop;
static volatile unsigned long sink;

static void say(const char *text)
{
    (void)!write(1, text, strlen(text));
}

static double now(void)
{
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (double)t.tv_sec + (double)t.tv_nsec / 1e9;
}

/* Reines Rechnen ohne Systemaufruf, wie eine Skriptschleife eines Tabs. */
static void *spin(void *arg)
{
    unsigned long x = (unsigned long)(size_t)arg;
    while (!stop) {
        for (int i = 0; i < 100000; i++)
            x = x * 6364136223846793005UL + 1442695040888963407UL;
        sink = x;
    }
    return NULL;
}

int main(void)
{
    char line[128];
    if (HOG_MIB > 0) {
        size_t bytes = (size_t)HOG_MIB << 20;
        unsigned char *hog = mmap(NULL, bytes, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        if (hog == MAP_FAILED) {
            say("ZLAST hog failed\n");
            return 2;
        }
        for (size_t i = 0; i < bytes; i += 4096)
            hog[i] = (unsigned char)i | 1;
        snprintf(line, sizeof line, "ZLAST hog %d MiB\n", HOG_MIB);
        say(line);
    }

    int fd = zehos_open("ZLast", WIDTH, HEIGHT);
    if (fd < 0) {
        snprintf(line, sizeof line, "ZLAST open %d\n", fd);
        say(line);
        return 2;
    }

    pthread_t threads[THREADS > 0 ? THREADS : 1];
    int started = 0;
    for (; started < THREADS; started++)
        if (pthread_create(&threads[started], NULL, spin, (void *)(size_t)(started + 1)) != 0)
            break;
    snprintf(line, sizeof line, "ZLAST ready threads=%d\n", started);
    say(line);

    long frames = 0;
    double begin = now(), slowest = 0, last = begin;
    while (!zehos_should_exit(fd) && now() - begin < SECONDS) {
        for (int i = 0; i < WIDTH * HEIGHT; i += 97)
            pixels[i] = 0x00305080u + (uint32_t)frames;
        int rc = zehos_present(fd, pixels, WIDTH, HEIGHT, WIDTH);
        double t = now();
        if (t - last > slowest)
            slowest = t - last;
        last = t;
        if (rc == 0 && frames++ == 0)
            say("ZLAST frame\n");
        zehos_event ev;
        while (zehos_poll_event(fd, &ev) == 1)
            ;
        if (rc < 0)
            break;
    }
    stop = 1;
    for (int i = 0; i < started; i++)
        pthread_join(threads[i], NULL);
    snprintf(line, sizeof line, "ZLAST done frames=%ld slowest_ms=%d\n", frames, (int)(slowest * 1000));
    say(line);
    for (double until = now() + LINGER; now() < until && !zehos_should_exit(fd);) {
        zehos_event ev;
        while (zehos_poll_event(fd, &ev) == 1)
            ;
        struct timespec nap = { 0, 50000000L };
        nanosleep(&nap, NULL);
    }
    zehos_close(fd);
    say("ZLAST exit\n");
    return 0;
}
