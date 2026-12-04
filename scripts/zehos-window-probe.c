/* Gastprobe N3-F: minimale native App ueber libzehos (/dev/zehos), gestartet aus dem Startmenue.
 * Gebaut von scripts/test-zehos-window-guest.py mit musl-gcc -static zusammen mit libzehos.c aus pkgs/libzehos.
 * Ausgaben gehen ohne Terminal als "LINUXRUN OUT" ins serielle Protokoll; das Skript liest daraus die Zeilen "ZPROBE ...".
 *   normal (ohne STUR): zeigt Bilder, meldet Tasten und Mausklicks, endet nach dem Schliessen des Fensters (should_exit).
 *         Nach dem ersten Klick zeigt es Bilder halber Groesse; Bildbestaetigungen (ZEHOS_EV_FRAME) meldet es als "ZPROBE shown ...".
 *   STUR: wie normal, startet aber einen Kindprozess und ignoriert danach should_exit und SIGTERM (beide Prozesse);
 *         der Kernel muss nach der Frist allen Prozessen des Laufs SIGTERM und dann SIGKILL schicken. */
#define _GNU_SOURCE
#include <zehos/zehos.h>

#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>
#include <unistd.h>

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
