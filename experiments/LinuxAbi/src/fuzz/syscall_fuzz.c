/* N5-J: Fuzz der Systemaufruf-Schicht mit fester Saat. 10^6 Aufrufe mit zufaelligen Argumenten aus Zeigerklassen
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
 * Aufruf: syscall_fuzz [n=<anzahl>]  (Standard 1000000; weniger nur fuer Versuche). */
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

typedef uint64_t u64;

#define DBG 0 /* 1: Haenger-Suche (Herzschlagzeilen P/R vom Waechter, nicht deterministisch) */
#define SEED 0x5A45484F53ULL
#define HANG_S 12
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
    volatile u64 calls, beats, done, cur_i;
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
static unsigned setup_mask = 0xff;
static void note(int fd)
{
    if (setup_mask & 0x100) return;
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
    for (int k = 11; k < 64 && !(setup_mask & 0x200); k++) { /* Reste der Aufrufe */
        sh->last_nr = -3000 - k;
        note(k);
        close(k);
    }
    sh->last_nr = -1000 - 2;
    int p[2] = {-1, -1}, sv[2] = {-1, -1};
    int f = setup_mask & 1 ? open("fz_a", O_RDWR | O_CREAT | O_NONBLOCK, 0644) : -1;
    int g = setup_mask & 2 ? open("fz_b/c", O_RDWR | O_CREAT | O_NONBLOCK, 0644) : -1;
    sh->last_nr = -1000 - 3;
    int d = setup_mask & 4 ? open(".", O_RDONLY | O_DIRECTORY) : -1;
    int u = setup_mask & 8 ? socket(AF_INET, SOCK_DGRAM | SOCK_NONBLOCK, 0) : -1;
    sh->last_nr = -1000 - 4;
    if (setup_mask & 16) pipe2(p, O_NONBLOCK);
    sh->last_nr = -1000 - 5;
    if (setup_mask & 32) socketpair(AF_UNIX, SOCK_STREAM | SOCK_NONBLOCK, 0, sv);
    sh->last_nr = -1000 - 6;
    /* Zwischennummern ab 20 zuerst, damit dup2 keine der Quellen ueberschreibt */
    int *src[8] = {&f, &p[0], &p[1], &sv[0], &sv[1], &d, &u, &g};
    for (int i = 0; i < 8; i++)
        if (*src[i] >= 0 && *src[i] < 20 && !(setup_mask & 0x400)) {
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

/* Ausnahmen der Mindestbedingung: 1 = kein Zeigerargument (-EFAULT unmoeglich), 2 = Erfolg im Fuzz nicht erreichbar (Grund je Nummer) */
static unsigned exempt(long nr)
{
    switch (nr) {
    default: return 0;
    }
}

static unsigned fails;
/* Haenger-Suche: /fz.cfg = "lo hi" und danach Indizes, die nicht ausgefuehrt werden (erzeugt werden alle, die Saat bleibt gleich). */
static unsigned long cfg_lo, cfg_hi = ~0UL, cfg_skip[4096];
static unsigned cfg_nskip;
static int skipped(unsigned long i)
{
    if (i < cfg_lo) return 1;
    for (unsigned k = 0; k < cfg_nskip; k++) if (cfg_skip[k] == i) return 1;
    return 0;
}
static void read_cfg(void)
{
    int fd = (int)rawsc(2, (u64)"/fz.cfg", 0, 0, 0, 0, 0);
    if (fd < 0) return;
    char b[16384];
    long n = rawsc(0, (u64)fd, (u64)b, sizeof b - 1, 0, 0, 0);
    rawsc(3, (u64)fd, 0, 0, 0, 0, 0);
    if (n <= 0) return;
    b[n] = 0;
    char *p = b, *e;
    cfg_lo = strtoul(p, &e, 10); p = e;
    cfg_hi = strtoul(p, &e, 10); p = e;
    while (cfg_nskip < 4096) { unsigned long v = strtoul(p, &e, 10); if (e == p) break; cfg_skip[cfg_nskip++] = v; p = e; }
    pr("cfg lo=%lu hi=%lu skip=%u\n", cfg_lo, cfg_hi, cfg_nskip);
}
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
            int n = snprintf(m, sizeof m, "HANG i=%llu nr=%ld a0=%llx a1=%llx a2=%llx a3=%llx a4=%llx a5=%llx call=%llu\n", (unsigned long long)sh->cur_i, sh->last_nr,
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

int main(int argc, char **argv)
{
    setvbuf(stdout, NULL, _IONBF, 0);
    unsigned long count = 1000000;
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
    read_cfg();
    pr("fuzz saat=0x%llx aufrufe=%lu\n", (unsigned long long)SEED, count);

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

    if (cfg_hi >= 2 && cfg_hi <= 9) { /* Versuch: N mal open+close (2), open+dup2+close (3), open+dup+close (4) */
        if (cfg_hi == 9) { /* N mal socketpair + close beider Enden (cfg_skip[0]: 1 Unix-Paar, 2 UDP, 3 Pipe) */
            for (unsigned long k = 0; k < cfg_lo; k++) {
                sh->cur_i = k;
                int sv[2] = {-1, -1};
                if (cfg_skip[0] == 1) socketpair(AF_UNIX, SOCK_STREAM, 0, sv);
                else if (cfg_skip[0] == 2) sv[0] = socket(AF_INET, SOCK_DGRAM, 0);
                else if (cfg_skip[0] == 4) { socketpair(AF_UNIX, SOCK_STREAM, 0, sv); dup2(sv[0], 20); dup2(sv[1], 21); close(sv[0]); close(sv[1]); sh->calls++; continue; }
                else pipe2(sv, 0);
                close(sv[0]); if (sv[1] >= 0) close(sv[1]);
                sh->calls++;
            }
            pr("repro ende\n"); sh->done = 1; return 0;
        }
        if (cfg_hi == 8) { /* fstat/fcntl auf offener Datei, cfg_skip[0]: 1 fstat, 2 F_GETFL */
            int fd = open("fz_a", O_RDWR | O_CREAT | O_NONBLOCK, 0644);
            for (unsigned long k = 0; k < cfg_lo; k++) {
                sh->cur_i = k;
                struct stat st;
                if (cfg_skip[0] & 1) fstat(fd, &st);
                if (cfg_skip[0] & 2) fcntl(fd, F_GETFL);
                sh->calls++;
            }
            pr("repro ende\n"); sh->done = 1; return 0;
        }
        for (unsigned long k = 0; k < cfg_lo; k++) {
            sh->cur_i = k;
            int fd = open("fz_a", O_RDWR | O_CREAT | O_NONBLOCK, 0644);
            if (cfg_hi == 3) { dup2(fd, 7); close(fd); close(7); }
            else if (cfg_hi == 4) { int e = dup(fd); close(e); close(fd); }
            else if (cfg_hi == 7) {
                unsigned fl = (unsigned)cfg_skip[0];
                if (fl & 1) for (int q = 11; q < 64; q++) { struct stat st; fstat(q, &st); fcntl(q, F_GETFL); close(q); }
                int g = open("fz_b/c", O_RDWR | O_CREAT | O_NONBLOCK, 0644);
                if (fl & 2) { int n = fcntl(fd, F_DUPFD, 20); close(fd); fd = n; n = fcntl(g, F_DUPFD, 20); close(g); g = n; }
                dup2(fd, 3); close(fd); dup2(g, 4); close(g);
            }
            else if (cfg_hi == 5) { dup2(fd, 7); close(fd); }           /* dup2 ueber lebende Nummer */
            else if (cfg_hi == 6) { int g = open("fz_b/c", O_RDWR | O_CREAT | O_NONBLOCK, 0644); dup2(fd, 7); dup2(g, 8); close(fd); close(g); }
            else close(fd);
            sh->calls++;
        }
        pr("repro ende\n");
        sh->done = 1;
        return 0;
    }
    if (cfg_hi == 1) {
        if (cfg_nskip > 3) setup_mask = (unsigned)cfg_skip[3]; /* Versuch: nur setup_fds-Schleife und ein pread64(3, buf, count=lo, off=skip[0]) bei Durchlauf skip[1] */
        for (unsigned long k = 0; k < (cfg_nskip > 2 ? cfg_skip[2] : 1100); k++) {
            sh->cur_i = k * 64;
            setup_fds();
            if (k == cfg_skip[1]) { long r = call(17, 3, (u64)buf, cfg_lo, cfg_skip[0], 0, 0); pr("pread r=%ld\n", r); }
        }
        pr("repro ende\n");
        sh->done = 1;
        return 0;
    }
    int nt = targeted();
    unsigned long total = 0, unknown_done = 0;
    unsigned long dist[6] = {0}; /* Verteilung der Rueckgaben: 0/>0, -EFAULT, -EINVAL, -ENOSYS, sonstige negative */
    for (unsigned long i = 0; i < count && i < cfg_hi; i++) {
        long nr;
        sh->cur_i = i;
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
        if (skipped(i)) continue;
        if (cfg_nskip > 100) pr("EXEC i=%lu nr=%ld a=%llx %llx %llx %llx %llx %llx\n", i, nr, (unsigned long long)a[0], (unsigned long long)a[1], (unsigned long long)a[2], (unsigned long long)a[3], (unsigned long long)a[4], (unsigned long long)a[5]);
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
    pr("fuzz waechter=%s\n", beats_end > beats_start ? "lief" : "stand");
    if (fails) {
        pr("fuzz fehler=%u\n", fails);
        return 1;
    }
    pr("fuzz ok\n");
    return 0;
}
