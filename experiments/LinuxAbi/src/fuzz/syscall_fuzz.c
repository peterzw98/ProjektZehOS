/* N5-J: Fuzz der Systemaufruf-Schicht mit fester Saat. 250000 Aufrufe (Standard, einstellbar) mit zufaelligen Argumenten aus Zeigerklassen
 * (NULL, Kernelbereich, ungemappt, halb gemappt, gueltig) und Ganzzahlklassen (Grenzwerte, negative Werte, volle 64 Bit).
 * Nummern: die vom Kernel unterstuetzten (Liste NRS) plus 20 unbekannte (muessen -ENOSYS liefern).
 *
 * Schutz des Fuzz-Prozesses selbst (sonst wuerde er sich beenden, und das waere kein Kernelbefund):
 *  - Ausgenommen: exit, exit_group, execve, fork/vfork/clone/clone3, kill/tkill/tgkill, rt_sigreturn, pause, rt_sigsuspend,
 *    wait4/waitid (der Waechterprozess darf nicht eingesammelt werden). Diese Aufrufe pruefen gezielte Faelle (targeted()).
 *  - Signalnummern bei rt_sigaction nur ignorierbar oder ungueltig; setrlimit/prlimit nie CPU; prctl ohne seccomp.
 *  - Speicheraufrufe (mmap/munmap/mprotect/mremap/madvise/msync/brk) treffen nur eine eigene Arena, NULL-nahe Bereiche oder den
 *    Kernelbereich, nie den eigenen Code, Stapel oder Haufen.
 *  - Dateinummern 0..2 werden auf andere Nummern abgebildet (die Ausgabe darf nicht gestoert werden); blockierende Formen
 *    bekommen ein Zeitlimit 0 oder O_NONBLOCK.
 * Ein Waechterprozess (fork) zaehlt waehrenddessen Herzschlaege; bleibt der Fuzz-Prozess in einem Aufruf haengen (HANG_S Sekunden ohne
 * Fortschritt), meldet er den Aufruf und beendet den Fuzz-Prozess mit SIGKILL (Lauf = FAIL). Am Ende muss der Waechter weitergelaufen
 * sein. Die Ausgabe ist deterministisch (keine Zeiten, keine Rueckgabewerte); Abweichungen stehen als "FEHLER ..." und enden mit Exit 1.
 * Aufruf: syscall_fuzz [n=<anzahl>]  (Standard 250000; weniger nur fuer Versuche). */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <sys/socket.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <signal.h>
#include <stdarg.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>
#include <sys/wait.h>

typedef uint64_t u64;

#define DBG 0 /* 1: Haenger-Suche (Herzschlagzeilen P/R vom Waechter, nicht deterministisch) */
#define SEED 0x5A45484F53ULL
#define HANG_S 40
#define ARENA_SIZE (16UL << 20)
#define BUF_SIZE (64UL << 10)
#define PAGE 4096UL

/* unterstuetzte Nummern (aus Kernelquelle und LINUX_ABI.md; was nicht dabei ist, kommt als unbekannt) */
static const int NRS[] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 18, 19, 20, 21, 22, 24, 25, 26, 28, 32, 33, 35, 39, 41,
    42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 63, 72, 73, 74, 75, 77, 79, 80, 81, 82, 83, 84, 86, 87, 88, 89, 90, 91, 97, 98, 99,
    102, 104, 107, 108, 109, 110, 111, 112, 121, 124, 127, 131, 137, 138, 157, 158, 160, 186, 202, 204, 213, 217, 218, 228, 230, 232, 233, 253,
    254, 255, 257, 258, 262, 263, 264, 265, 266, 267, 268, 269, 271, 273, 281, 283, 286, 287, 288, 291, 292, 293, 294, 296, 302, 309, 316, 318,
    319, 334, 436, 439, 441, 452};
static const long UNKNOWN[20] = {335, 337, 340, 360, 399, 400, 460, 500, 511, 512, 513, 1000, 1024, 4096, 65535, 65536, 0x7fffffffL, -1, -100,
    0x80000000L};

/* Zustand fuer den Waechter (MAP_SHARED) */
struct shared {
    volatile u64 calls, beats, done;
    volatile long last_nr;
    volatile int msg_ready;
    char msg[300];
    volatile u64 last_args[6];
    volatile u64 ring[48][8];
    volatile unsigned ringn;
    volatile long cnr[64]; /* Suche eines Haengers: welcher Aufruf hat die Dateinummer angelegt */
    volatile u64 ca[64][3];
};
static struct shared *sh;

static u64 rng = SEED;
static u64 next(void)
{
    u64 z = (rng += 0x9E3779B97F4A7C15ULL);
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31);
}
static u64 below(u64 n) { return next() % n; }

static long rawsc(long nr, u64 a, u64 b, u64 c, u64 d, u64 e, u64 f)
{
    long r;
    register u64 r10 __asm__("r10") = d;
    register u64 r8 __asm__("r8") = e;
    register u64 r9 __asm__("r9") = f;
    __asm__ volatile("syscall" : "=a"(r) : "a"(nr), "D"(a), "S"(b), "d"(c), "r"(r10), "r"(r8), "r"(r9) : "rcx", "r11", "memory");
    return r;
}

/* Ausgabe ohne stdio: Ein Fehler auf fd 1 (der Fuzz kann ihn nicht ausschliessen) wuerde in musl das Fehlerbit der FILE setzen und
 * alle spaeteren Zeilen verschlucken (so verschwanden die Schlusszeilen der Teilprogramme). */
static long rawsc(long, u64, u64, u64, u64, u64, u64);
static void pr(const char *fmt, ...)
{
    char b[300];
    va_list ap;
    va_start(ap, fmt);
    int n = vsnprintf(b, sizeof b, fmt, ap);
    va_end(ap);
    if (n > (int)sizeof b - 1) n = sizeof b - 1;
    rawsc(1, 1, (u64)b, (u64)n, 0, 0, 0);
}

static unsigned char *buf;       /* 64 KiB lesbar/schreibbar, davor und danach ungemappt */
static unsigned char *arena;
static unsigned char *hole;      /* ungemappte Seite */
static struct { long s, ns; } *zero_ts_p; /* in der Hilfsseite aux, nicht in .bss: Zeiger dorthin duerfen den Fuzz-Prozess nicht beschaedigen */
#define zero_ts (*zero_ts_p)
static unsigned char *aux;
static char *paths[8] = {"fz_a", "fz_b", "fz_b/c", "fz_d/e/f", ".", "..", "/", "/proc/self/fd"};
static const char *path_src[8] = {"fz_a", "fz_b", "fz_b/c", "fz_d/e/f", ".", "..", "/", "/proc/self/fd"};

/* Pfadzeichenketten und Nullzeit liegen in aux (eine Seite, dahinter ungemappt); der Fuzz darf sie ueberschreiben, wir stellen sie her. */
static void refresh_aux(void)
{
    for (int i = 0; i < 8; i++) {
        paths[i] = (char *)aux + 64 * i;
        strcpy(paths[i], path_src[i]);
    }
    zero_ts_p = (void *)(aux + 1024);
    memset(zero_ts_p, 0, 16);
}

enum { C_NULL, C_KERNEL, C_UNMAPPED, C_HALF, C_VALID, C_INT };

static u64 gen_int(void)
{
    static const u64 special[] = {0, 1, 2, 3, 4, 5, 8, 16, 0xff, 0xfff, 0x1000, 0x1001, 0x7fffffffULL, 0x80000000ULL, 0xffffffffULL,
        0x100000000ULL, 0x7fffffffffffffffULL, 0x8000000000000000ULL, ~0ULL, ~0ULL - 1, 0x7ffff000ULL, 0x1000000ULL};
    switch (below(8)) {
    case 0: case 1: return special[below(sizeof special / sizeof *special)];
    case 2: return below(256);
    case 3: return below(0x20000);
    case 4: return -(u64)(1 + below(4096));
    case 5: return next() & 0xffffffffULL;
    default: return next();
    }
}

static u64 gen_arg(int *cls)
{
    if (below(100) >= 45) {
        *cls = C_INT;
        return gen_int();
    }
    u64 r = below(100);
    if (r < 10) {
        *cls = C_NULL;
        return 0;
    }
    if (r < 30) {
        *cls = C_KERNEL;
        switch (below(6)) {
        case 0: return 0xffff800000000000ULL + below(1UL << 30);
        case 1: return 0xffffffff80000000ULL + below(1UL << 30);
        case 2: return 0x0000800000000000ULL + below(0x1000);
        case 3: return 0x00007ffffffff000ULL + below(0x1000);
        case 4: return ~0ULL - below(64);
        default: return 0x0000800000000000ULL - below(64);
        }
    }
    if (r < 50) {
        *cls = C_UNMAPPED;
        return (u64)hole + below(PAGE);
    }
    if (r < 70) {
        *cls = C_HALF;
        return (u64)buf + BUF_SIZE - 1 - below(32);
    }
    *cls = C_VALID;
    if (below(4) == 0) return (u64)paths[below(8)];
    return (u64)buf + below(BUF_SIZE - PAGE);
}

/* Welche Argumente sind Dateinummern (Bit i = Argument i)? */
static unsigned fdmask(long nr)
{
    switch (nr) {
    case 0: case 1: case 3: case 5: case 8: case 16: case 17: case 18: case 19: case 20: case 32: case 42: case 43: case 44: case 45: case 46:
    case 47: case 48: case 49: case 50: case 51: case 52: case 54: case 55: case 72: case 73: case 74: case 75: case 77: case 81: case 91:
    case 138: case 217: case 232: case 254: case 255: case 281: case 286: case 287: case 288: case 441:
        return 1;
    case 9: return 1 << 4;
    case 33: case 292: case 436: return 3;
    case 233: return 5;
    case 257: case 258: case 262: case 263: case 267: case 268: case 269: case 439: case 452: return 1;
    case 264: case 316: return 5;
    case 265: return 5;
    case 266: return 4;
    default: return 0;
    }
}

/* Rueckgabekategorien je Nummer (Tabelle am Ende); *V = bei gueltigen Dateinummern (3..10 in den fd-Argumenten) */
enum { K_OK, K_EFAULT, K_EBADF, K_EINVAL, K_ENOSYS, K_OTHER, K_N };
#define NNR (sizeof NRS / sizeof *NRS)
static unsigned long cat[NNR][K_N], okv[NNR], efv[NNR];
static int nr_index(long nr)
{
    for (size_t i = 0; i < NNR; i++)
        if (NRS[i] == nr) return (int)i;
    return -1;
}
static int category(long rv) { return rv >= 0 ? K_OK : rv == -14 ? K_EFAULT : rv == -9 ? K_EBADF : rv == -22 ? K_EINVAL : rv == -38 ? K_ENOSYS : K_OTHER; }

/* Feste Dateinummern 3..10 mit Dateien, Pipe, Socketpaar, Verzeichnis und UDP-Socket (alle nicht blockierend), damit die fd-Familien
 * echte Objekte treffen. Der Fuzz darf sie schliessen oder umlenken; setup_fds stellt sie regelmaessig wieder her und schliesst alles ab 11. */
#define FD_FIRST 3
#define FD_LAST 10
/* Suche eines Haengers: Art und Zustand der Dateinummer vor dem Schliessen im gemeinsamen Speicher ablegen (Waechter gibt sie aus) */
static void note(int fd)
{
    struct stat st;
    long base = sh->last_nr;
    memset(&st, 0, sizeof st);
    sh->last_args[0] = (u64)sh->cnr[fd & 63] << 32;
    sh->last_args[4] = sh->ca[fd & 63][0];
    sh->last_args[5] = sh->ca[fd & 63][1];
    sh->last_args[3] = sh->ca[fd & 63][2];
    sh->last_nr = -4001; fstat(fd, &st);
    sh->last_args[0] |= st.st_mode;
    sh->last_nr = -4002; sh->last_args[1] = fcntl(fd, F_GETFL);
    sh->last_nr = base;
}
static void place(int fd, int target)
{
    if (fd < 0) return;
    if (fd != target) {
        sh->last_nr = -2000 - target * 10;
        note(target);
        dup2(fd, target);
        sh->last_nr = -2000 - target * 10 - 1;
        close(fd);
    }
}
static int trace;
static void setup_fds(void)
{
    sh->last_nr = -1001;
    for (int k = 11; k < 64; k++) { /* Reste der Aufrufe */
        sh->last_nr = -3000 - k;
        note(k);
        close(k);
    }
    sh->last_nr = -1000 - 2;
    int p[2] = {-1, -1}, sv[2] = {-1, -1};
    int f = open("fz_a", O_RDWR | O_CREAT | O_NONBLOCK, 0644);
    int g = open("fz_b/c", O_RDWR | O_CREAT | O_NONBLOCK, 0644);
    sh->last_nr = -1000 - 3;
    int d = open(".", O_RDONLY | O_DIRECTORY);
    int u = socket(AF_INET, SOCK_DGRAM | SOCK_NONBLOCK, 0);
    sh->last_nr = -1000 - 4;
    pipe2(p, O_NONBLOCK);
    sh->last_nr = -1000 - 5;
    socketpair(AF_UNIX, SOCK_STREAM | SOCK_NONBLOCK, 0, sv);
    sh->last_nr = -1000 - 6;
    /* Zwischennummern ab 20 zuerst, damit dup2 keine der Quellen ueberschreibt */
    int *src[8] = {&f, &p[0], &p[1], &sv[0], &sv[1], &d, &u, &g};
    for (int i = 0; i < 8; i++)
        if (*src[i] >= 0 && *src[i] < 20) {
            int n = fcntl(*src[i], F_DUPFD, 20);
            close(*src[i]);
            *src[i] = n;
        }
    sh->last_nr = -1000 - 7;
    for (int i = 0; i < 8; i++) place(*src[i], FD_FIRST + i);
    sh->last_nr = -1000 - 8;
}

static u64 ARENA_BASE; /* vom Kernel gewaehlt: eine feste Adresse kann in dessen mmap-Bereich liegen */

static int in_arena(u64 a) { return a >= ARENA_BASE && a < ARENA_BASE + ARENA_SIZE; }

static u64 arena_addr(void)
{
    u64 a = ARENA_BASE + below(ARENA_SIZE);
    return below(10) < 8 ? a & ~(PAGE - 1) : a;
}

static void clamp_arena(u64 *addr, u64 *len)
{
    if (in_arena(*addr) && *len > ARENA_BASE + ARENA_SIZE - *addr) *len = ARENA_BASE + ARENA_SIZE - *addr;
}

/* Zeitangabe nullen, damit ein Aufruf mit Zeitgrenze nicht wartet. NULL bedeutet "ohne Grenze" und wird ersetzt; Zeiger in den
 * Puffer (gueltig oder halb) bleiben und bekommen 16 Nullbytes, soweit sie noch im Puffer liegen. Sonst bleibt der Zeiger (EFAULT). */
static void zero_time(u64 *p, int cls)
{
    if (cls == C_NULL || cls == C_INT || (cls == C_VALID && (*p < (u64)buf || *p >= (u64)buf + BUF_SIZE))) *p = (u64)&zero_ts; /* Pfadzeiger sind kein Zeitwert */
    else if ((cls == C_VALID || cls == C_HALF) && *p >= (u64)buf && *p + 16 <= (u64)buf + BUF_SIZE) memset((void *)*p, 0, 16);
}

/* Schutz des Fuzz-Prozesses: veraendert die Argumente so, dass der Aufruf ihn nicht beenden oder blockieren kann. */
static void sanitize(long nr, u64 *a, const int *cls)
{
    unsigned m = fdmask(nr);
    for (int i = 0; i < 6; i++)
        if ((m >> i & 1) && (uint32_t)a[i] < 3) a[i] = (a[i] & ~0xffffffffULL) | (3 + below(8)); /* der Kernel liest den Wert als 32 Bit (close_range!) */
    int bad0 = cls[0] == C_KERNEL;
    switch (nr) {
    case 7: a[2] = 0; break; /* poll: kein Warten */
    case 232: case 281: a[3] = 0; break;
    case 271: case 441: case 35: case 230: {
        int i = nr == 35 ? 0 : nr == 230 ? 2 : nr == 271 ? 2 : 3;
        zero_time(&a[i], cls[i]);
        break;
    }
    case 202: /* futex: Zeitlimit 0, sonst wartet FUTEX_WAIT ohne Ende */
        zero_time(&a[3], cls[3]);
        break;
    case 73: a[1] |= 4; break; /* flock: LOCK_NB */
    case 22: nr = 293; break;
    case 293: a[1] |= 04000; break;
    case 41: case 53: a[1] |= 04000; break;
    case 283: case 294: a[1] |= 04000; break;
    case 253: break;
    case 72: if ((a[1] & 0xffffffff) == 4) a[2] = (a[2] | 04000) & ~(u64)020000; break; /* F_SETFL: nonblock, kein O_ASYNC (SIGIO) */
    case 13: { /* rt_sigaction: nur ignorierbare oder ungueltige Signalnummern */
        static const u64 sigs[] = {0, 9, 19, 23, 28, 64, 65, 100, 0xffffffffULL};
        a[0] = sigs[below(sizeof sigs / sizeof *sigs)];
        break;
    }
    case 157: if (a[0] == 22 || a[0] == 21 || a[0] == 1) a[0] = 23; break; /* prctl: kein seccomp, kein PDEATHSIG */
    case 160: case 302:
        if (nr == 302) a[0] = 0;
        if (a[nr == 302 ? 1 : 0] == 0) a[nr == 302 ? 1 : 0] = 7; /* nie RLIMIT_CPU */
        break;
    case 158: if ((a[0] & 0xffffffff) == 0x1002) a[0] = 0x1003; break; /* arch_prctl: FS nicht ueberschreiben */
    case 12: { /* brk: wachsen oder abfragen */
        long cur = rawsc(12, 0, 0, 0, 0, 0, 0);
        static long brk0;
        if (!brk0) brk0 = cur;
        u64 r = below(3);
        /* Haufen hoechstens 2 MiB gross: Sonst schreibt ein getrandom/read in den Haufen Hunderte MB, und die Teilprogramme sprengen das Probelimit. */
        a[0] = r == 0 || cur > brk0 + (2L << 20) ? 0 : r == 1 ? (u64)cur + below(1UL << 20) : 0xffff800000000000ULL + below(1UL << 20);
        break;
    }
    case 9: { /* mmap(addr,len,prot,flags,fd,off) */
        u64 fl = a[3];
        if (!bad0) {
            if (!in_arena(a[0])) fl &= ~(u64)(0x10 | 0x100000);
            else clamp_arena(&a[0], &a[1]);
        }
        fl &= ~(u64)(0x100 | 0x8000 | 0x2000); /* GROWSDOWN, POPULATE, LOCKED */
        a[3] = fl;
        if (cls[0] != C_KERNEL && cls[0] != C_NULL && !in_arena(a[0])) a[0] = below(2) ? 0 : arena_addr();
        if (in_arena(a[0])) clamp_arena(&a[0], &a[1]);
        break;
    }
    case 10: case 11: case 25: case 26: case 28: {
        if (cls[0] == C_KERNEL) break; /* Kernelbereich: dort liegt keine Benutzerabbildung, der Aufruf muss ablehnen */
        a[0] = arena_addr(); /* nie NULL-nahe, Rand- oder Hilfsseiten: Ein munmap/mprotect dort traefe fremde oder spaeter gefuellte Abbildungen */
        if (in_arena(a[0])) clamp_arena(&a[0], &a[1]);
        if (nr == 25) a[3] &= ~(u64)2; /* MREMAP_FIXED aus: kein Ziel in fremdem Speicher */
        if (nr == 28 && a[2] != 4 && below(2)) a[2] = 4; /* MADV_DONTNEED nur ohne Folgen auf der Arena; andere Werte bleiben */
        break;
    }
    case 16: /* ioctl: kein FIOASYNC/FIOSETOWN/SIOCSPGRP (SIGIO an den Fuzz-Prozess), Signale per Eigentuemer ebenso */
        if ((a[1] & 0xffffffff) == 0x5452 || (a[1] & 0xffffffff) == 0x8901 || (a[1] & 0xffffffff) == 0x8902 || (a[1] & 0xffffffff) == 0x5451) a[1] = 0x541b; /* FIONREAD */
        break;
    case 8: if (a[1] > (1UL << 22) && below(8)) a[1] %= 1UL << 22; break; /* lseek: spaetere Schreiben bleiben nahe am Anfang */
    case 77: if (cls[1] == C_INT && a[1] > (1UL << 22) && below(8)) a[1] %= 1UL << 22; break; /* ftruncate: nicht den Datentraeger fuellen */
    case 18: case 296: /* pwrite64/pwritev: Offset begrenzen, sonst legt ein Schreiben weit hinter dem Ende eine riesige Datei an */
        if (a[3] > (1UL << 22)) a[3] %= 1UL << 22;
        /* fallthrough */
    case 1: case 44: case 46:
    case 20:
        if (cls[1] != C_KERNEL && cls[1] != C_NULL && cls[1] != C_UNMAPPED) {
            int li = nr == 1 || nr == 18 || nr == 44 ? 2 : 2;
            if (a[li] > (1UL << 18)) a[li] %= 1UL << 18; /* Schreiben bleibt klein, sonst fuellt der Fuzz die Datenplatte */
        }
        break;
    default: break;
    }
}

#ifndef EXCL
#define EXCL 0 /* Versuche: 1 Sockets, 2 epoll, 3 fcntl/flock, 4 inotify/timerfd ausschliessen */
#endif
static int dead(long nr)
{
    if (EXCL == 1 && ((nr >= 41 && nr <= 55) || nr == 288)) return 1;
    if (EXCL == 2 && (nr == 232 || nr == 233 || nr == 281 || nr == 291)) return 1;
    if (EXCL == 3 && (nr == 72 || nr == 73)) return 1;
    if (EXCL == 4 && (nr == 254 || nr == 255 || nr == 253 || nr == 294 || nr == 283 || nr == 286 || nr == 287)) return 1;
    switch (nr) {
    case 15: case 34: case 56: case 57: case 58: case 59: case 60: case 61: case 62: case 130: case 200: case 231: case 234: case 247: case 435:
        return 1;
    default: return 0;
    }
}

/* Ausnahmen der Mindestbedingung: 1 = kein Zeigerargument (-EFAULT unmoeglich), 2 = Erfolg im Fuzz nicht erreichbar (Grund je Nummer).
 * Die Liste folgt dem Lauf kvm1 auf story c0200473 (500000 Aufrufe; der Standardlauf hat 250000, Grenzfaelle koennen kippen, zwei Wiederholungen entscheiden; Tabelle in dispatch/results/fz-p3); sie dokumentiert, was der Zufall bei
 * gueltigen Dateinummern nicht trifft, und ist kein Kernelbefund. Ein neuer Eintrag braucht eine Begruendung in einer der Gruppen. */
static unsigned exempt(long nr)
{
    switch (nr) {
    /* Kein Zeigerargument (Dateinummer, Laenge, Kennung oder gar nichts): -EFAULT kann nicht vorkommen. */
    case 3: case 8: case 10: case 11: case 12: case 24: case 26: case 28: case 32: case 33: case 39: case 48: case 73: case 74: case 75:
    case 77: case 81: case 91: case 102: case 104: case 107: case 108: case 109: case 110: case 111: case 121: case 124: case 186: case 213: case 253:
    case 283: case 291: case 292: case 294: case 436:
        return 1;
    /* Ebenso ohne Zeiger, und zusaetzlich nie erfolgreich: listen/setsid/inotify_rm_watch brauchen einen Zustand (lauschbarer Socket, Nicht-Gruppenfuehrer,
     * vorhandener Watch; mmap und rmdir treffen es bei 250000 Aufrufen nur 0 bis 1 Mal), den Zufallsargumente nicht treffen. */
    case 9: case 50: case 112: case 255:
        return 1 | 2;
    /* Zeigerargument, aber nur in einer Teilmenge der Aufrufe gelesen oder erst nach anderen Pruefungen (Dateinummer, Kommando, Domain, Flags);
     * der Zufall liefert dort immer EBADF/EINVAL. 22 zaehlt der Fuzzer unter 293 (pipe2), 218/273 speichern den Zeiger nur (wie Linux), 334 (rseq)
     * ist ein bewusster ENOSYS-Aufruf (#817, gezielt geprueft), 158 (arch_prctl) trifft nur ungueltige Codes. */
    case 16: case 22: case 41: case 53: case 54: case 158: case 287: case 334:
        return 1 | 2;
    case 218: case 273:
        return 1;
    /* Erfolg braucht Zustand, den Zufallsargumente nicht aufbauen (verbundener oder lauschender Socket, Inotify-Watch, passende Pfade/Modi, Signal-
     * und Zeitargumente im gueltigen Bereich, richtige Struktur- und Laengenangaben). */
    case 84: case 87: case 25: case 43: case 44: case 55: case 82: case 86: case 88: case 89: case 233: case 254: case 257: case 263: case 264: case 265: case 266:
    case 258: case 267: case 269: case 281: case 286: case 288: case 316: case 439: case 441:
        return 2;
    default: return 0;
    }
}

static unsigned fails;
static struct shared *sh_copy; /* Zweitzeiger fuer den Absturz-Handler: Der Kernel koennte sh selbst ueberschrieben haben */
static char altstack[16384];

/* Absturz im Fuzz-Prozess ist ein Befund (der Kernel hat Benutzerspeicher beschaedigt): letzten Aufruf nennen. */
static void on_segv(int sig, siginfo_t *si, void *uc)
{
    (void)uc;
    char m[200];
    struct shared *s = sh_copy;
    int n = snprintf(m, sizeof m, "ABSTURZ sig=%d addr=%p nr=%ld a0=%llx a1=%llx a2=%llx a3=%llx a4=%llx a5=%llx call=%llu\n", sig, si->si_addr,
        s->last_nr, (unsigned long long)s->last_args[0], (unsigned long long)s->last_args[1], (unsigned long long)s->last_args[2],
        (unsigned long long)s->last_args[3], (unsigned long long)s->last_args[4], (unsigned long long)s->last_args[5], (unsigned long long)s->calls);
    rawsc(1, 1, (u64)m, (u64)n, 0, 0, 0);
    rawsc(231, 139, 0, 0, 0, 0, 0);
}
#define FEHLER(...) do { fails++; pr("FEHLER " __VA_ARGS__); pr("\n"); } while (0)

/* Waechter: zaehlt Herzschlaege und beendet den Fuzz-Prozess bei einem Haenger. Nur rohe Aufrufe, kein stdio. */
static void watchdog(long parent)
{
    u64 last_calls = sh->calls;
    unsigned idle = 0;
    while (!sh->done) {
        struct { long s, ns; } ts = {0, 100 * 1000 * 1000};
        rawsc(35, (u64)&ts, 0, 0, 0, 0, 0);
        sh->beats++;
        if (DBG && sh->beats % 20 == 0) {
            char m[160];
            int n = snprintf(m, sizeof m, "P calls=%llu nr=%ld a=%llx %llx %llx %llx %llx %llx\n", (unsigned long long)sh->calls, sh->last_nr, (unsigned long long)sh->last_args[0], (unsigned long long)sh->last_args[1], (unsigned long long)sh->last_args[2], (unsigned long long)sh->last_args[3], (unsigned long long)sh->last_args[4], (unsigned long long)sh->last_args[5]);
            rawsc(1, 1, (u64)m, (u64)n, 0, 0, 0);
            if (sh->beats % 100 == 0)
                for (int q = 0; q < 48; q++) {
                    n = snprintf(m, sizeof m, "R%d c=%llu nr=%llu %llx %llx %llx %llx %llx %llx\n", (int)((q + 48 - sh->ringn % 48) % 48), (unsigned long long)sh->ring[q][7], (unsigned long long)sh->ring[q][0], (unsigned long long)sh->ring[q][1], (unsigned long long)sh->ring[q][2], (unsigned long long)sh->ring[q][3], (unsigned long long)sh->ring[q][4], (unsigned long long)sh->ring[q][5], (unsigned long long)sh->ring[q][6]);
                    rawsc(1, 1, (u64)m, (u64)n, 0, 0, 0);
                }
        }
        if (sh->msg_ready == 1) { sh->msg_ready = 2; rawsc(1, 1, (u64)sh->msg, strlen((const char *)sh->msg), 0, 0, 0); }
        if (rawsc(110, 0, 0, 0, 0, 0, 0) != parent) { /* Elternprozess ist weg: letzten Aufruf nennen (Absturz ohne Handler) */
            char m[160];
            int n = snprintf(m, sizeof m, "ELTERN-ENDE nr=%ld a0=%llx a1=%llx a2=%llx a3=%llx a4=%llx a5=%llx call=%llu\n", sh->last_nr,
                (unsigned long long)sh->last_args[0], (unsigned long long)sh->last_args[1], (unsigned long long)sh->last_args[2],
                (unsigned long long)sh->last_args[3], (unsigned long long)sh->last_args[4], (unsigned long long)sh->last_args[5],
                (unsigned long long)sh->calls);
            rawsc(1, 1, (u64)m, (u64)n, 0, 0, 0);
            rawsc(60, 0, 0, 0, 0, 0, 0);
        }
        if (sh->calls != last_calls) {
            last_calls = sh->calls;
            idle = 0;
        } else if (++idle >= HANG_S * 10) {
            char m[160];
            int n = snprintf(m, sizeof m, "HANG nr=%ld a0=%llx a1=%llx a2=%llx a3=%llx a4=%llx a5=%llx call=%llu\n", sh->last_nr,
                (unsigned long long)sh->last_args[0], (unsigned long long)sh->last_args[1], (unsigned long long)sh->last_args[2],
                (unsigned long long)sh->last_args[3], (unsigned long long)sh->last_args[4], (unsigned long long)sh->last_args[5],
                (unsigned long long)sh->calls);
            rawsc(1, 1, (u64)m, (u64)n, 0, 0, 0);
            rawsc(62, (u64)parent, 9, 0, 0, 0, 0);
            rawsc(60, 3, 0, 0, 0, 0, 0);
        }
    }
    rawsc(60, 0, 0, 0, 0, 0, 0);
}

static long call(long nr, u64 a, u64 b, u64 c, u64 d, u64 e, u64 f)
{
    if (trace) pr("T %llu nr=%ld %llx %llx %llx %llx %llx %llx\n", (unsigned long long)sh->calls, nr, (unsigned long long)a, (unsigned long long)b, (unsigned long long)c, (unsigned long long)d, (unsigned long long)e, (unsigned long long)f);
    sh->last_nr = nr;
    sh->last_args[0] = a; sh->last_args[1] = b; sh->last_args[2] = c; sh->last_args[3] = d; sh->last_args[4] = e; sh->last_args[5] = f;
    if (DBG) {
        unsigned m = fdmask(nr);
        u64 av[6] = {a, b, c, d, e, f};
        for (int k = 0; k < 6; k++)
            if ((m >> k & 1) && av[k] == 9) {
                unsigned q = sh->ringn++ % 48;
                sh->ring[q][7] = sh->calls;
                sh->ring[q][0] = nr;
                for (int j = 0; j < 6; j++) sh->ring[q][1 + j] = av[j];
                break;
            }
    }
    long r = rawsc(nr, a, b, c, d, e, f);
    sh->calls++;
    return r;
}

static int ok_neg(long r) { return r < 0 && r >= -4095; }

static char nbr_dir[200]; /* Arbeitsverzeichnis des Laufs, in main gesetzt */

/* Gezielte Faelle fuer die ausgenommenen Aufrufe und ein paar harte Grenzwerte. */
static int targeted(void)
{
    int n = 0;
    long pid = call(39, 0, 0, 0, 0, 0, 0);
    long tid = call(186, 0, 0, 0, 0, 0, 0);
#define T(name, cond) do { n++; if (!(cond)) FEHLER("gezielt %s", name); } while (0)
    T("write_kernelzeiger", call(1, 1, 0xffff800000000000ULL, 8, 0, 0, 0) == -14);
    T("write_null", call(1, 1, 0, 8, 0, 0, 0) == -14);
    {
        /* Zeitangabe, die ueber das Ende des Puffers ragt: -EFAULT, kein Schlafen (die ersten Bytes sind gross) */
        u64 p = (u64)buf + BUF_SIZE - 14;
        memset((void *)p, 0x7f, 14);
        long r = call(35, p, 0, 0, 0, 0, 0);
        T("nanosleep_halb", r == -14);
        if (r != -14) pr("  nanosleep_halb r=%ld p=%llx bufende=%llx\n", r, (unsigned long long)p, (unsigned long long)buf + BUF_SIZE);
    }
    T("read_ueberlauf", ok_neg(call(0, 99, (u64)buf, ~0ULL, 0, 0, 0)));
    T("execve_null", ok_neg(call(59, 0, 0, 0, 0, 0, 0)));
    T("execve_kernel", ok_neg(call(59, 0xffff800000000000ULL, 0xffff800000000000ULL, 0xffff800000000000ULL, 0, 0, 0)));
    T("execve_fehlt", ok_neg(call(59, (u64)"/fz_nicht_da", 0, 0, 0, 0, 0)));
    T("clone3_null", ok_neg(call(435, 0, 0, 0, 0, 0, 0)));
    T("clone3_kernel", ok_neg(call(435, 0xffff800000000000ULL, 88, 0, 0, 0, 0)));
    T("clone3_klein", ok_neg(call(435, (u64)buf, 8, 0, 0, 0, 0)));
    T("kill_selbst_0", call(62, pid, 0, 0, 0, 0, 0) == 0);
    T("kill_fremd_0", ok_neg(call(62, 0x3fffff00, 0, 0, 0, 0, 0)));
    T("kill_signal_ungueltig", ok_neg(call(62, pid, 65, 0, 0, 0, 0)));
    T("kill_winch", call(62, pid, 28, 0, 0, 0, 0) == 0); /* SIGWINCH: Standard ignorieren */
    T("tkill_selbst_0", call(200, tid, 0, 0, 0, 0, 0) == 0);
    T("tkill_fremd", ok_neg(call(200, 0x3fffff00, 0, 0, 0, 0, 0)));
    T("tkill_neg", ok_neg(call(200, -1, 0, 0, 0, 0, 0)));
    T("tgkill_selbst_0", call(234, pid, tid, 0, 0, 0, 0) == 0);
    T("tgkill_fremd", ok_neg(call(234, 0x3fffff00, 0x3fffff00, 0, 0, 0, 0)));
    T("tgkill_gemischt", ok_neg(call(234, pid, 0x3fffff00, 0, 0, 0, 0)));
    T("wait4_kein_kind", ok_neg(call(61, 0x3fffff00, 0, 1, 0, 0, 0)));
    T("wait4_kernelzeiger", call(61, 0x3fffff00, 0xffff800000000000ULL, 1, 0, 0, 0) < 0);
    T("waitid_ungueltig", ok_neg(call(247, 99, 0, (u64)buf, 4, 0, 0)));
    /* Gezielte Faelle fuer die in exempt() ausgenommenen Aufrufe (Review-P2): Kernelzeiger -> -EFAULT, gueltige Argumente -> Erfolg. */
    {
        const u64 K = 0xffff800000000000ULL;
        int *fd2 = (int *)(buf + 4096);
        long r = call(22, (u64)fd2, 0, 0, 0, 0, 0);
        T("pipe_erfolg", r == 0);
        if (r == 0) {
            int rf = fd2[0], wf = fd2[1];
            T("ioctl_fionread_kernel", call(16, rf, 0x541b, K, 0, 0, 0) == -14);
            T("ioctl_fionread_erfolg", call(16, rf, 0x541b, (u64)(buf + 4160), 0, 0, 0) == 0);
            long ep = call(291, 0, 0, 0, 0, 0, 0);
            T("epoll_create1_erfolg", ep >= 0);
            if (ep >= 0) {
                u64 *ev = (u64 *)(buf + 4200);
                ev[0] = 1; ev[1] = 0; /* EPOLLIN */
                T("epoll_ctl_kernel", call(233, ep, 1, rf, K, 0, 0) == -14);
                T("epoll_ctl_erfolg", call(233, ep, 1, rf, (u64)ev, 0, 0) == 0);
                call(3, ep, 0, 0, 0, 0, 0);
            }
            call(3, rf, 0, 0, 0, 0, 0);
            call(3, wf, 0, 0, 0, 0, 0);
        }
        T("socketpair_kernel", call(53, 1, 1, 0, K, 0, 0) == -14);
        r = call(53, 1, 1, 0, (u64)fd2, 0, 0);
        T("socketpair_erfolg", r == 0);
        if (r == 0) {
            int s0 = fd2[0], s1 = fd2[1];
            int *val = (int *)(buf + 4160);
            *val = 65536;
            T("setsockopt_kernel", call(54, s0, 1, 8, K, 4, 0) == -14);
            T("setsockopt_erfolg", call(54, s0, 1, 8, (u64)val, 4, 0) == 0);
            call(3, s0, 0, 0, 0, 0, 0);
            call(3, s1, 0, 0, 0, 0, 0);
        }
        T("arch_prctl_get_fs_kernel", call(158, 0x1003, K, 0, 0, 0, 0) == -14);
        T("arch_prctl_get_fs_erfolg", call(158, 0x1003, (u64)(buf + 4160), 0, 0, 0, 0) == 0);
        long tf = call(283, 1, 0, 0, 0, 0, 0);
        T("timerfd_create_erfolg", tf >= 0);
        if (tf >= 0) {
            T("timerfd_gettime_kernel", call(287, tf, K, 0, 0, 0, 0) == -14);
            T("timerfd_gettime_erfolg", call(287, tf, (u64)(buf + 4160), 0, 0, 0, 0) == 0);
            call(3, tf, 0, 0, 0, 0, 0);
        }
        /* Pfadaufrufe auf Dateien im Arbeitsverzeichnis des Laufs (absolute Pfade, nbr_dir ist vor dem Fuzz festgehalten) */
        {
            char *pa = (char *)buf + 4300, *pb = (char *)buf + 4500, *pl = (char *)buf + 4700, *pr2 = (char *)buf + 4900;
            snprintf(pa, 200, "%.150s/fz_tgt_a", nbr_dir); snprintf(pb, 200, "%.150s/fz_tgt_b", nbr_dir); snprintf(pl, 200, "%.150s/fz_tgt_l", nbr_dir);
            snprintf(pr2, 200, "%.150s/fz_tgt_c", nbr_dir);
            call(87, (u64)pa, 0, 0, 0, 0, 0); call(87, (u64)pb, 0, 0, 0, 0, 0); call(87, (u64)pl, 0, 0, 0, 0, 0); call(87, (u64)pr2, 0, 0, 0, 0, 0);
            long fd = call(257, (u64)-100L, (u64)pa, 0x42, 0644, 0, 0); /* openat O_CREAT|O_RDWR */
            T("openat_erfolg", fd >= 0);
            if (fd >= 0) call(3, fd, 0, 0, 0, 0, 0);
            T("mkdirat_erfolg", call(258, (u64)-100L, (u64)pr2, 0755, 0, 0, 0) == 0);
            T("mkdirat_kernel", call(258, (u64)-100L, K, 0755, 0, 0, 0) == -14);
            call(84, (u64)pr2, 0, 0, 0, 0, 0);
            T("faccessat_erfolg", call(269, (u64)-100L, (u64)pa, 0, 0, 0, 0) == 0);
            T("faccessat_kernel", call(269, (u64)-100L, K, 0, 0, 0, 0) == -14);
            long sl = call(266, (u64)pa, (u64)-100L, (u64)pl, 0, 0, 0); /* Datentraeger kann FAT sein: Symlink/Hardlink dann Fehler, kein Befund */
            T("symlinkat_erfolg_oder_fehler", sl == 0 || ok_neg(sl));
            long rl = call(267, (u64)-100L, (u64)pl, (u64)buf + 5100, 100, 0, 0);
            T("readlinkat_erfolg", sl == 0 ? rl > 0 : ok_neg(rl));
            if (sl == 0) T("readlinkat_kernel", call(267, (u64)-100L, (u64)pl, K, 100, 0, 0) == -14);
            { long lk = call(265, (u64)-100L, (u64)pa, (u64)-100L, (u64)pr2, 0, 0); T("linkat_erfolg_oder_fehler", lk == 0 || ok_neg(lk)); }
            T("renameat_erfolg", call(264, (u64)-100L, (u64)pa, (u64)-100L, (u64)pb, 0, 0) == 0);
            T("renameat_kernel", call(264, (u64)-100L, K, (u64)-100L, (u64)pb, 0, 0) == -14);
            T("renameat2_erfolg", call(316, (u64)-100L, (u64)pb, (u64)-100L, (u64)pa, 0, 0) == 0);
            T("unlinkat_erfolg", call(263, (u64)-100L, (u64)pa, 0, 0, 0, 0) == 0);
            T("unlinkat_kernel", call(263, (u64)-100L, K, 0, 0, 0, 0) == -14);
            call(87, (u64)pl, 0, 0, 0, 0, 0); call(87, (u64)pr2, 0, 0, 0, 0, 0);
        }
        /* mremap: eigene Seiten der Arena nutzen ist riskant; hier eine frische anonyme Abbildung, vergroessern ohne Verschieben (flags 0 darf verschieben) */
        {
            long m = call(9, 0, 8192, 3, 0x22, (u64)-1L, 0);
            T("mmap_erfolg", m > 0 && (u64)m < K);
            if (m > 0 && (u64)m < K) {
                long m2 = call(25, (u64)m, 8192, 4096, 1, 0, 0); /* schrumpfen */
                T("mremap_erfolg", m2 == m);
                call(11, (u64)m, 4096, 0, 0, 0, 0);
            }
        }
        /* rseq (334) ist ein bewusster ENOSYS-Aufruf (#817): mit gueltigem wie mit Kernelzeiger immer -ENOSYS, nie -EFAULT oder Absturz. */
        T("rseq_enosys_gueltig", call(334, (u64)(buf + 4096), 32, 0, 0x53053053, 0, 0) == -38);
        T("rseq_enosys_kernel", call(334, K, 32, 0, 0x53053053, 0, 0) == -38);
        T("rseq_enosys_abmelden", call(334, 0, 0, 1, 0x53053053, 0, 0) == -38);
        /* Nicht gezielt geprueft, mit Grund: 218 set_tid_address/273 set_robust_list speichern den Zeiger nur (Linux prueft ihn auch nicht, ein Kernelzeiger
         * wuerde erst beim Beenden gelesen); 334 rseq: oben gezielt (ENOSYS). */
    }
    for (int i = 0; i < 20; i++) {
        long r = call(UNKNOWN[i], 1, 2, 3, 4, 5, 6);
        n++;
        if (r != -38) FEHLER("unbekannte Nummer %ld lieferte nicht -ENOSYS", UNKNOWN[i]);
    }
    /* Kindprozesse: exit/exit_group/rt_sigreturn/Absturz; das Kind endet, der Fuzz-Prozess lebt weiter. */
    for (int k = 0; k < 4; k++) {
        long c = call(57, 0, 0, 0, 0, 0, 0);
        if (c == 0) {
            if (k == 0) rawsc(231, 300, 0, 0, 0, 0, 0);       /* exit_group: Status 300 & 0xff = 44 */
            if (k == 1) rawsc(60, 7, 0, 0, 0, 0, 0);          /* exit */
            if (k == 2) { signal(SIGSEGV, SIG_DFL); rawsc(15, 0, 0, 0, 0, 0, 0);          /* rt_sigreturn ohne Rahmen: Linux beendet den Prozess mit SIGSEGV */ }
            rawsc(231, 0xff, 0, 0, 0, 0, 0);
        }
        n++;
        if (c <= 0) {
            FEHLER("fork im gezielten Fall %d lieferte %ld", k, c);
            continue;
        }
        int st = -1;
        long w = call(61, c, (u64)&st, 0, 0, 0, 0);
        int code = st & 0x7f, ex = (st >> 8) & 0xff;
        if (w != c) FEHLER("wait4 Kind %d lieferte %ld", k, w);
        else if (k == 0 && !(code == 0 && ex == 44)) FEHLER("exit_group(300) Status %d", st);
        else if (k == 1 && !(code == 0 && ex == 7)) FEHLER("exit(7) Status %d", st);
        else if (k == 2 && code == 0) FEHLER("rt_sigreturn ohne Rahmen beendete das Kind nicht durch ein Signal (Status %d)", st);
        else if (k == 3 && !(code == 0 && ex == 255)) FEHLER("exit_group(255) Status %d", st);
    }
    return n;
}


/* Unabhaengiger Nachbarprozess (Plan N5-J, Review-P2): Er ist kein Kind des Fuzz-Prozesses, sondern wird per Doppel-fork (setsid, Waise)
 * und exec dieses Programms im Modus "--neighbor" gestartet. Er haelt Kanarienwerte mit Pruefsumme im privaten Speicher, eine Datei und
 * eine Pipe mit bekanntem Inhalt und prueft sie, bis der Fuzz-Prozess die Stop-Datei anlegt; dann schreibt er das Ergebnis in die
 * Ergebnisdatei. Verstaendigung nur ueber Dateien im Arbeitsverzeichnis: Dateinummern ab 11 schliesst setup_fds, der Fuzz-Prozess
 * darf keine Nummer des Nachbarn kennen. */
#define NBR_READY "fz_nbr_ready"
#define NBR_STOP "fz_nbr_stop"
#define NBR_RES "fz_nbr_res"
#define NBR_DATA "fz_nbr_data"
#define NBR_BYTES (256UL << 10)

/* Der Fuzz-Prozess darf sein Arbeitsverzeichnis wechseln (chdir/fchdir): Die Verstaendigungsdateien liegen deshalb unter einem absoluten Pfad,
 * den main vor dem Fuzz festhaelt. Der Nachbar erbt das Verzeichnis beim Start und nutzt dieselben Pfade. */
static const char *nbrp(const char *name)
{
    static char buf[4][256];
    static unsigned k;
    char *b = buf[k++ & 3];
    snprintf(b, 256, "%s/%s", nbr_dir[0] ? nbr_dir : ".", name);
    return b;
}

static u64 nbr_sum(const unsigned char *p, size_t n)
{
    u64 h = 0xcbf29ce484222325ULL;
    for (size_t i = 0; i < n; i++) h = (h ^ p[i]) * 0x100000001b3ULL;
    return h;
}

static int neighbor_main(void)
{
    unlink(nbrp(NBR_READY)); unlink(nbrp(NBR_STOP)); unlink(nbrp(NBR_RES)); unlink(nbrp(NBR_DATA));
    unsigned char *mem = mmap(NULL, NBR_BYTES, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    char msg[160] = "";
    if (mem == MAP_FAILED) { snprintf(msg, sizeof msg, "FEHLER Nachbar mmap\n"); goto out; }
    u64 x = 0x9E3779B97F4A7C15ULL;
    for (size_t i = 0; i < NBR_BYTES; i++) { x = x * 6364136223846793005ULL + 1442695040888963407ULL; mem[i] = (unsigned char)(x >> 56); }
    u64 want = nbr_sum(mem, NBR_BYTES);
    static const char data[] = "nachbar-datei-0123456789";
    static const char pdata[] = "nachbar-pipe-abcdefghij";
    int df = open(nbrp(NBR_DATA), O_RDWR | O_CREAT | O_TRUNC, 0644);
    int pp[2];
    if (df < 0 || write(df, data, sizeof data) != (long)sizeof data || pipe(pp) || write(pp[1], pdata, sizeof pdata) != (long)sizeof pdata) {
        snprintf(msg, sizeof msg, "FEHLER Nachbar Vorbereitung\n");
        goto out;
    }
    long me = getpid();
    int rf = open(nbrp(NBR_READY), O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (rf >= 0) { write(rf, "ready\n", 6); close(rf); }
    int idle = 0;
    for (;;) {
        struct timespec t = {0, 100 * 1000 * 1000};
        nanosleep(&t, NULL);
        if (nbr_sum(mem, NBR_BYTES) != want) { snprintf(msg, sizeof msg, "FEHLER Nachbar Pruefsumme des privaten Speichers geaendert\n"); break; }
        if (getpid() != me) { snprintf(msg, sizeof msg, "FEHLER Nachbar getpid geaendert\n"); break; }
        struct stat st;
        if (stat(nbrp(NBR_STOP), &st) == 0) break;
        if (++idle > 1200) { snprintf(msg, sizeof msg, "FEHLER Nachbar Stop-Datei kam nicht\n"); break; } /* 120 s: nie als Waise liegen bleiben */
    }
    if (!msg[0]) {
        char b[64];
        memset(b, 0, sizeof b);
        if (pread(df, b, sizeof data, 0) != (long)sizeof data || memcmp(b, data, sizeof data)) snprintf(msg, sizeof msg, "FEHLER Nachbar Dateiinhalt\n");
        else if (read(pp[0], b, sizeof pdata) != (long)sizeof pdata || memcmp(b, pdata, sizeof pdata)) snprintf(msg, sizeof msg, "FEHLER Nachbar Pipeinhalt\n");
        else if (nbr_sum(mem, NBR_BYTES) != want) snprintf(msg, sizeof msg, "FEHLER Nachbar Pruefsumme am Ende\n");
        else snprintf(msg, sizeof msg, "ok\n");
    }
out:;
    int fd = open(nbrp(NBR_RES), O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (fd >= 0) { write(fd, msg, strlen(msg)); close(fd); }
    return 0;
}

/* Doppel-fork: Kind 1 setzt eine neue Sitzung und startet Kind 2 (Enkel), dann endet Kind 1; der Enkel wird Waise und fuehrt exec aus.
 * Rueckgabe 0, wenn der Nachbar bereit meldet. */
static int neighbor_start(void)
{
    unlink(nbrp(NBR_READY)); unlink(nbrp(NBR_STOP)); unlink(nbrp(NBR_RES));
    long c1 = fork();
    if (c1 < 0) return -1;
    if (c1 == 0) {
        setsid();
        long c2 = fork();
        if (c2 == 0) {
            static char *const av[] = {"syscall_fuzz", "--neighbor", NULL};
            extern char **environ;
            execve("/bin/syscall_fuzz", av, environ);
            execve("/proc/self/exe", av, environ);
            _exit(127);
        }
        _exit(c2 < 0 ? 1 : 0);
    }
    int st = 0;
    if (waitpid(c1, &st, 0) != c1 || !WIFEXITED(st) || WEXITSTATUS(st) != 0) return -2;
    for (int i = 0; i < 300; i++) { /* bis 6 s */
        struct stat sb;
        if (stat(nbrp(NBR_READY), &sb) == 0 && sb.st_size == 6) return 0;
        struct timespec t = {0, 20 * 1000 * 1000};
        nanosleep(&t, NULL);
    }
    return -3;
}

/* Rueckgabe 0 bei "ok" des Nachbarn */
static int neighbor_finish(void)
{
    int fd = open(nbrp(NBR_STOP), O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (fd >= 0) close(fd);
    for (int i = 0; i < 300; i++) { /* bis 6 s */
        char b[160];
        int r = open(nbrp(NBR_RES), O_RDONLY);
        if (r >= 0) {
            long n = read(r, b, sizeof b - 1);
            close(r);
            if (n > 0) {
                b[n] = 0;
                if (strcmp(b, "ok\n") == 0) return 0;
                pr("%s", b);
                return -1;
            }
        }
        struct timespec t = {0, 20 * 1000 * 1000};
        nanosleep(&t, NULL);
    }
    return -2;
}

int main(int argc, char **argv)
{
    setvbuf(stdout, NULL, _IONBF, 0);
    if (argc > 1 && strcmp(argv[1], "--neighbor") == 0) return neighbor_main();
    unsigned long count = 250000;
    for (int i = 1; i < argc; i++) if (strcmp(argv[i], "trace") == 0) trace = 1;
    if (argc > 1 && strncmp(argv[1], "n=", 2) == 0) count = strtoul(argv[1] + 2, NULL, 0); /* der Runner uebergibt feste andere Argumente */
    /* Puffer mit Randseiten. */
    unsigned char *region = mmap(NULL, BUF_SIZE + 2 * PAGE, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (region == MAP_FAILED) { pr("FEHLER mmap Puffer\n"); return 2; }
    /* Seiten vor und nach dem Puffer bleiben gemappt, aber ohne Rechte: Ein Fuzz-mmap kann die Luecke nicht fuellen, und ein Zeiger,
     * der ueber das Ende ragt, muss -EFAULT liefern (eine zufaellig gefuellte Nachbarseite machte aus einer Zeitangabe einen Schlaf). */
    if (mprotect(region, PAGE, PROT_NONE) || mprotect(region + PAGE + BUF_SIZE, PAGE, PROT_NONE)) { pr("FEHLER mprotect Rand\n"); return 2; }
    {
        unsigned char *two = mmap(NULL, 2 * PAGE, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        if (two == MAP_FAILED) { pr("FEHLER mmap aux\n"); return 2; }
        if (mprotect(two + PAGE, PAGE, PROT_NONE)) { pr("FEHLER mprotect aux\n"); return 2; }
        aux = two;
        refresh_aux();
    }
    buf = region + PAGE;
    {
        unsigned char *h = mmap(NULL, PAGE, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        if (h == MAP_FAILED) { pr("FEHLER mmap hole\n"); return 2; }
        /* ohne Rechte statt ungemappt: sonst fuellt ein Fuzz-mmap die Luecke mit einer Seite aus Zufallsinhalt (Zeitwert -> langer Schlaf) */
        if (mprotect(h, PAGE, PROT_NONE)) { pr("FEHLER mprotect hole\n"); return 2; }
        hole = h;
    }
    for (size_t i = 0; i < BUF_SIZE; i++) buf[i] = (unsigned char)next();
    arena = mmap(NULL, ARENA_SIZE, PROT_NONE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    ARENA_BASE = (u64)arena;
    if (arena == MAP_FAILED) { pr("FEHLER mmap Arena %p errno=%d\n", (void *)arena, errno); return 2; }
    sh = mmap(NULL, 4 * PAGE, PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    if (sh == MAP_FAILED) { pr("FEHLER mmap Geteilt\n"); return 2; }
    sh_copy = sh;
    {
        stack_t ss = {.ss_sp = altstack, .ss_size = sizeof altstack};
        sigaltstack(&ss, NULL);
        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_sigaction = on_segv;
        sa.sa_flags = SA_SIGINFO | SA_ONSTACK;
        sigaction(SIGSEGV, &sa, NULL);
        signal(SIGPIPE, SIG_IGN); /* Schreiben auf eine Pipe ohne Leser: -EPIPE statt Ende des Fuzz-Prozesses */
        signal(SIGXFSZ, SIG_IGN);
    }
    rng = SEED;
    pr("fuzz saat=0x%llx aufrufe=%lu\n", (unsigned long long)SEED, count);

    if (!getcwd(nbr_dir, sizeof nbr_dir)) nbr_dir[0] = 0;
    int nbr = neighbor_start();
    if (nbr != 0) FEHLER("Nachbar startet nicht (%d)", nbr);
    long parent = getpid();
    long child = fork();
    if (child < 0) { pr("FEHLER fork Waechter\n"); return 2; }
    if (child == 0) {
        watchdog(parent);
        _exit(0);
    }
    /* Der Waechter muss bereits laufen, bevor es losgeht. */
    for (int i = 0; i < 200 && sh->beats == 0; i++) {
        struct timespec t = {0, 20 * 1000 * 1000};
        nanosleep(&t, NULL);
    }
    u64 beats_start = sh->beats;
    if (beats_start == 0) FEHLER("Waechter laeuft nicht an");

    int nt = targeted();
    unsigned long total = 0, unknown_done = 0;
    unsigned long dist[6] = {0}; /* Verteilung der Rueckgaben: 0/>0, -EFAULT, -EINVAL, -ENOSYS, sonstige negative */
    for (unsigned long i = 0; i < count; i++) {
        long nr;
        if (i % 50000 == 25000 && unknown_done < 20) {
            nr = UNKNOWN[unknown_done++];
            u64 x = below(5);
            if (call(nr, x, 0, 0, 0, 0, 0) != -38) FEHLER("unbekannte Nummer %ld lieferte nicht -ENOSYS", nr);
            total++;
            continue;
        }
        do nr = NRS[below(sizeof NRS / sizeof *NRS)]; while (dead(nr));
        u64 a[6];
        int cls[6];
        for (int k = 0; k < 6; k++) a[k] = gen_arg(&cls[k]);
        if (i % 64 == 0) setup_fds();
        /* Gezielte Haelfte-Drittel: gueltige Dateinummern, uebrige Argumente gueltige Zeiger oder kleine Zahlen, bei der Haelfte davon
         * ein Argument als Kernelzeiger (liefert Erfolge und -EFAULT bei offenen Objekten statt fast nur -EBADF/-EINVAL). */
        if (below(3) == 0) {
            unsigned m = fdmask(nr);
            int bad = (int)below(12);
            for (int k = 0; k < 6; k++) {
                if (m >> k & 1) { a[k] = FD_FIRST + below(FD_LAST - FD_FIRST + 1); cls[k] = C_INT; }
                else if (below(2)) { a[k] = (u64)buf + below(BUF_SIZE - PAGE); cls[k] = C_VALID; }
                else { static const u64 sm[] = {0, 1, 2, 3, 4, 8, 16, 64, 100, 4096, 0x1000}; a[k] = sm[below(sizeof sm / sizeof *sm)]; cls[k] = C_INT; }
            }
            if (bad < 6 && !(m >> bad & 1)) { a[bad] = 0xffff800000000000ULL + below(1UL << 20); cls[bad] = C_KERNEL; }
        }
        sanitize(nr, a, cls);
        switch (nr) { /* Lesen/Schreiben/Verbinden auf einer Pipe oder einem Socket ohne Gegenstelle wuerde ewig warten: vorher O_NONBLOCK */
        case 0: case 1: case 17: case 18: case 19: case 20: case 42: case 43: case 44: case 45: case 46: case 47: case 288:
            rawsc(72, a[0], 4, 04000, 0, 0, 0);
            break;
        default: break;
        }
        if (nr == 22) { nr = 293; a[1] |= 04000; }
        long rv = call(nr, a[0], a[1], a[2], a[3], a[4], a[5]);
        total++;
        if (rv >= 3 && rv < 64) {
            switch (nr) {
            case 2: case 22: case 32: case 33: case 41: case 53: case 72: case 253: case 257: case 283: case 291: case 292: case 293: case 294: case 288: case 43: case 85:
                sh->cnr[rv] = nr; sh->ca[rv][0] = a[0]; sh->ca[rv][1] = a[1]; sh->ca[rv][2] = a[2];
                break;
            default: break;
            }
        }
        {
            int ni = nr_index(nr), ct = category(rv), vf = 1;
            unsigned m = fdmask(nr);
            for (int k = 0; k < 6; k++)
                if ((m >> k & 1) && !(a[k] >= FD_FIRST && a[k] <= FD_LAST)) vf = 0;
            if (ni >= 0) {
                cat[ni][ct]++;
                if (vf && ct == K_OK) okv[ni]++;
                if (vf && ct == K_EFAULT) efv[ni]++;
            }
        }
        dist[rv == 0 ? 0 : rv > 0 ? 1 : rv == -14 ? 2 : rv == -22 ? 3 : rv == -38 ? 4 : 5]++;
        if (i % 512 == 0) refresh_aux();
        if (!sh->msg_ready && rawsc(72, 1, 1, 0, 0, 0, 0) < 0) {
            snprintf((char *)sh->msg, sizeof sh->msg, "STDOUT KAPUTT i=%lu nr=%ld a0=%llx a1=%llx a2=%llx a3=%llx a4=%llx a5=%llx\n", i, nr, (unsigned long long)a[0], (unsigned long long)a[1], (unsigned long long)a[2], (unsigned long long)a[3], (unsigned long long)a[4], (unsigned long long)a[5]);
            sh->msg_ready = 1;
        }
        if (i % 100000 == 99999 && (long)call(39, 0, 0, 0, 0, 0, 0) != parent) FEHLER("getpid aendert sich");
    }
    if (call(39, 0, 0, 0, 0, 0, 0) != parent) FEHLER("getpid am Ende anders");
    pr("fuzz aufrufe=%lu gezielt=%d\n", total, nt);
    pr("fuzz verteilung ret0=%lu ret>0=%lu EFAULT=%lu EINVAL=%lu ENOSYS=%lu sonstige=%lu (ohne %lu Unbekannte-Nr-Aufrufe)\n", dist[0], dist[1], dist[2], dist[3], dist[4], dist[5], unknown_done);

    /* Kategorientabelle je Nummer; Mindestbedingung: >=1 Erfolg und >=1 -EFAULT bei gueltigen Dateinummern (okV/efV), ausser bei den
     * Nummern, die laut Ausnahmeliste keinen Zeiger nehmen (kein EFAULT moeglich) oder nie erfolgreich sein koennen. */
    pr("fuzz tabelle nr ok EFAULT EBADF EINVAL ENOSYS sonst | okV efV\n");
    for (size_t i = 0; i < NNR; i++) {
        if (dead(NRS[i])) continue;
        unsigned ex = exempt(NRS[i]);
        pr("fuzz nr=%ld %lu %lu %lu %lu %lu %lu | %lu %lu%s%s\n", NRS[i], cat[i][0], cat[i][1], cat[i][2], cat[i][3], cat[i][4], cat[i][5], okv[i], efv[i],
            ex & 1 ? " (ohne Zeiger)" : "", ex & 2 ? " (ohne Erfolg)" : "");
        if (!okv[i] && !(ex & 2)) FEHLER("nr %ld: kein Erfolg bei gueltigen Dateinummern", NRS[i]);
        if (!efv[i] && !(ex & 1)) FEHLER("nr %ld: kein -EFAULT bei gueltigen Dateinummern", NRS[i]);
    }
    u64 beats_end = sh->beats;
    sh->done = 1;
    int st = 0;
    long w = call(61, child, (u64)&st, 0, 0, 0, 0);
    if (w != child) FEHLER("Waechter nicht eingesammelt (%ld)", w);
    if (beats_end <= beats_start) FEHLER("Waechter lief waehrend des Fuzz nicht weiter");
    if (nbr == 0) {
        int nf = neighbor_finish();
        if (nf) FEHLER("Nachbar: Ergebnis %d", nf);
        else pr("fuzz nachbar=unveraendert\n");
    }
    pr("fuzz waechter=%s\n", beats_end > beats_start ? "lief" : "stand");
    if (fails) {
        pr("fuzz fehler=%u\n", fails);
        return 1;
    }
    pr("fuzz ok\n");
    return 0;
}
