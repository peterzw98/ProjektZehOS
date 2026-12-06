/* Gastprobe #831 Paket 6a: systemweite Zwischenablage und Vollbild ueber libzehos API 2 (/dev/zehos).
 * Gebaut von scripts/test-zehos-clip-guest.py mit musl-gcc -static zusammen mit libzehos.c; gestartet aus dem Startmenue.
 * Ausgaben gehen als "LINUXRUN OUT" ins serielle Protokoll; das Skript liest die Zeilen "ZCLIP ...".
 *
 * Ablauf (zwei Prozesse, je ein Fenster; aus dem Startmenue laeuft nur ein Programm zugleich, deshalb fork):
 *   A (Elternprozess): Fenster A, prueft -E2BIG ueber ZEHOS_CLIP_MAX, setzt 64 KiB Umlaute ("ae" als UTF-8, 32768 mal), startet B.
 *     Danach meldet A, sobald es den Fokus an B verloren hat, das -EAGAIN von CLIP_GET ("a inactive"). Auf 'n' von B (Pipe) oeffnet A
 *     ein drittes Fenster C, das sich sofort ins Vollbild schaltet; Taste q in C schliesst C. Endet B, endet A mit exit 0.
 *   B (Kind): Fenster B, liest die Ablage nach dem Fokuswechsel (Laenge, Inhalt), setzt den Text fuer das Terminal und schaltet
 *     ins Vollbild. Meldet ZEHOS_EV_FULLSCREEN und ZEHOS_EV_RESIZE und zeichnet bei jeder Groesse die ganze Flaeche in seiner Farbe.
 *     Tasten: f Vollbild an, n (an A) neues Fenster, q Ende.
 *   Terminal (Start mit "run --pkg zclip <Text>"): /dev/zehos fehlt dort (-ENODEV); exit 42, wenn der Text gleich TERMINAL_TEXT
 *     ist (eingefuegt aus der Ablage), sonst exit 43. Der Exit-Code steht als "LINUXRUN END exit <n>" im seriellen Protokoll. */
#define _GNU_SOURCE
#include <zehos/zehos.h>

#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define WIDTH 1000
#define HEIGHT 700
#define COLOR_A 0x0030A050u
#define COLOR_B 0x00C04020u
#define COLOR_C 0x002050D0u
/* Was B in die Ablage legt und das Terminal als Argument einfuegt (Umlaute als UTF-8). */
#define TERMINAL_TEXT "Gr\xc3\xbc\xc3\x9f" "e"

static uint32_t pixels[ZEHOS_MAX_WIDTH * ZEHOS_MAX_HEIGHT];
static char clip[ZEHOS_CLIP_MAX + 1];
static char back[ZEHOS_CLIP_MAX + 16];

static void say(const char *who, const char *what, int value)
{
    char line[96];
    int n = snprintf(line, sizeof line, "ZCLIP %s %s %d\n", who, what, value);
    /* Eine Zeile je write, damit sich die Zeilen beider Prozesse nicht mischen. */
    (void)!write(1, line, (size_t)n);
}

static void sleep_ms(long ms)
{
    struct timespec t = { ms / 1000, (ms % 1000) * 1000000L };
    nanosleep(&t, NULL);
}

static int fill(int fd, uint32_t color, int w, int h)
{
    if (w < 1 || h < 1 || w > ZEHOS_MAX_WIDTH || h > ZEHOS_MAX_HEIGHT)
        return -EINVAL;
    for (int i = 0; i < w * h; i++)
        pixels[i] = color;
    return zehos_present(fd, pixels, w, h, w);
}

/* Ereignisse eines Fensters; bei color != 0 zeichnet es bei jeder neuen Groesse neu. Liefert die zuletzt gedrueckte Taste oder 0.
 * A zeichnet nie neu: present wartet bei inaktivem Fenster, und A muss auf B hoeren koennen. */
static int pump(int fd, const char *who, uint32_t color)
{
    zehos_event ev;
    int key = 0;
    while (zehos_poll_event(fd, &ev) == 1) {
        if (ev.type == ZEHOS_EV_FULLSCREEN) {
            say(who, "fs", ev.code);
        } else if (ev.type == ZEHOS_EV_RESIZE) {
            char what[32];
            /* RESIZE: x = Breite, y = Hoehe (code ist 0). */
            snprintf(what, sizeof what, "resize %d", (int)ev.x);
            say(who, what, (int)ev.y);
            if (color != 0)
                fill(fd, color, ev.x, ev.y);
        } else if (ev.type == ZEHOS_EV_KEY_DOWN) {
            key = ev.code;
        }
    }
    return key;
}

/* Scancodes (Satz 1), wie sie das Geraet als code meldet. */
enum { KEY_Q = 0x10, KEY_F = 0x21, KEY_N = 0x31 };

static int child_b(int to_a)
{
    int fd = zehos_open("ZClip B", WIDTH, HEIGHT);
    if (fd < 0) {
        say("b", "open", fd);
        return 1;
    }
    say("b", "frame", fill(fd, COLOR_B, WIDTH, HEIGHT));
    /* B ist jetzt aktiv (neues Fenster); erst dann gibt die Ablage etwas her. */
    int len = -EAGAIN;
    for (int i = 0; i < 200 && (len = zehos_clipboard_get(fd, NULL, 0)) == -EAGAIN; i++)
        sleep_ms(50);
    say("b", "len", len);
    int got = zehos_clipboard_get(fd, back, sizeof back);
    say("b", "match", got == ZEHOS_CLIP_MAX && memcmp(back, clip, ZEHOS_CLIP_MAX) == 0);
    say("b", "set", zehos_clipboard_set(fd, TERMINAL_TEXT, strlen(TERMINAL_TEXT)));
    say("b", "fullscreen", zehos_fullscreen(fd, 1));
    for (;;) {
        int key = pump(fd, "b", COLOR_B);
        if (key == KEY_F)
            say("b", "fullscreen", zehos_fullscreen(fd, 1));
        else if (key == KEY_N)
            (void)!write(to_a, "n", 1);
        else if (key == KEY_Q || zehos_should_exit(fd))
            break;
        sleep_ms(20);
    }
    say("b", "exit", 0);
    zehos_close(fd);
    return 0;
}

int main(int argc, char **argv)
{
    int fd = zehos_open("ZClip A", WIDTH, HEIGHT);
    if (fd == -ENODEV) {
        /* Terminalstart: das Argument kommt aus der Ablage. */
        return argc == 2 && strcmp(argv[1], TERMINAL_TEXT) == 0 ? 42 : 43;
    }
    if (fd < 0) {
        say("a", "open", fd);
        return 1;
    }
    say("a", "frame", fill(fd, COLOR_A, WIDTH, HEIGHT));
    say("a", "big", zehos_clipboard_set(fd, clip, ZEHOS_CLIP_MAX + 1));
    for (int i = 0; i < ZEHOS_CLIP_MAX; i += 2) {
        clip[i] = (char)0xc3;
        clip[i + 1] = (char)0xa4;
    }
    say("a", "set64k", zehos_clipboard_set(fd, clip, ZEHOS_CLIP_MAX));

    int pipefd[2];
    if (pipe2(pipefd, O_CLOEXEC) != 0)
        return 1;
    pid_t pid = fork();
    if (pid == 0) {
        close(pipefd[0]);
        _exit(child_b(pipefd[1]));
    }
    close(pipefd[1]);
    fcntl(pipefd[0], F_SETFL, O_NONBLOCK);

    int inactive_reported = 0, c = -1;
    for (int ticks = 0; ticks < 15000; ticks++) {
        if (!inactive_reported) {
            int rc = zehos_clipboard_get(fd, NULL, 0);
            if (rc == -EAGAIN) {
                say("a", "inactive", rc);
                inactive_reported = 1;
            }
        }
        (void)pump(fd, "a", 0);
        char command;
        ssize_t n = read(pipefd[0], &command, 1);
        if (n == 0)
            break; /* B ist beendet */
        if (n == 1 && command == 'n' && c < 0) {
            c = zehos_open("ZClip C", WIDTH, HEIGHT);
            say("c", "frame", c < 0 ? c : fill(c, COLOR_C, WIDTH, HEIGHT));
            if (c >= 0)
                say("c", "fullscreen", zehos_fullscreen(c, 1));
        }
        if (c >= 0 && pump(c, "c", COLOR_C) == KEY_Q) {
            zehos_close(c);
            c = -1;
            say("c", "closed", 0);
        }
        sleep_ms(20);
    }
    int status = 0;
    waitpid(pid, &status, 0);
    say("a", "exit", WIFEXITED(status) ? WEXITSTATUS(status) : -1);
    zehos_close(fd);
    return 0;
}
