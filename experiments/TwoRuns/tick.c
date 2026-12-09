/* N3 (Wegwerf-Versuch): ein Programm fuer alle Laeufe L1-L14. tick <art> <marke> [zahl]; jede Zeile traegt die Marke. */
#define _GNU_SOURCE
#include <arpa/inet.h>
#include <errno.h>
#include <fcntl.h>
#include <math.h>
#include <netdb.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <sys/socket.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

static const char *me;

static void say(const char *f, ...)
{
    char b[300];
    int n = snprintf(b, sizeof b, "<%s> ", me);
    va_list a;
    va_start(a, f);
    n += vsnprintf(b + n, sizeof b - n - 1, f, a);
    va_end(a);
    b[n++] = '\n';
    if (write(1, b, n) < 0) _exit(9);
}

static void ms(int n) { struct timespec t = {n / 1000, n % 1000 * 1000000L}; nanosleep(&t, 0); }

static void *idle(void *p) { (void)p; for (;;) ms(1000); }

static void *spin(void *p)
{
    volatile unsigned long *c = p;
    for (;;) { (*c)++; if ((*c & 0xFFFFF) == 0) sched_yield(); }
}

static int do_fork(int rounds)
{
    for (int r = 0; r < rounds; r++) {
        pid_t c = fork();
        if (c < 0) { say("fork errno %d", errno); return 1; }
        if (c == 0) {
            say("kind pid %d ppid %d", getpid(), getppid());
            ms(300);
            _exit(40 + r % 10);
        }
        int st = 0;
        pid_t w = waitpid(c, &st, 0);
        int ok = w == c && WIFEXITED(st) && WEXITSTATUS(st) == 40 + r % 10;
        pid_t k = fork();
        if (k == 0) for (;;) ms(1000);
        ms(100);
        int kr = kill(k, SIGKILL);
        w = waitpid(k, &st, 0);
        ok = ok && kr == 0 && w == k && WIFSIGNALED(st) && WTERMSIG(st) == 9;
        say("runde %d pid %d kinder %d %d %s", r, getpid(), (int)c, (int)k, ok ? "ok" : "FALSCH");
    }
    return 0;
}

static int do_mem(int mib)
{
    for (int i = 1; i <= mib; i++) {
        char *p = mmap(0, 1 << 20, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        if (p == MAP_FAILED) { say("mmap errno %d bei %d MiB", errno, i); break; }
        for (int o = 0; o < 1 << 20; o += 4096) p[o] = (char)(i + o / 4096);
        if (i % 16 == 0) { say("%d MiB", i); ms(700); }
    }
    for (int i = 0; i < 30; i++) { say("halte %d", i); ms(1000); }
    return 0;
}

static int do_net(const char *host, int port)
{
    int s = socket(AF_INET, SOCK_STREAM, 0), one = 1;
    struct sockaddr_in a = {.sin_family = AF_INET, .sin_port = htons(5555), .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    setsockopt(s, SOL_SOCKET, SO_REUSEADDR, &one, sizeof one);
    say("bind 127.0.0.1:5555 %d errno %d", bind(s, (void *)&a, sizeof a), errno);
    say("listen %d", listen(s, 4));
    errno = 0;
    struct addrinfo *ai = 0;
    say("dns example.com %d", getaddrinfo("example.com", "80", 0, &ai));
    for (int i = 0; i < 20; i++) {
        int c = socket(AF_INET, SOCK_STREAM, 0);
        struct sockaddr_in h = {.sin_family = AF_INET, .sin_port = htons(port), .sin_addr.s_addr = inet_addr(host)};
        char b[64] = "";
        errno = 0;
        int r = connect(c, (void *)&h, sizeof h), n = -1;
        if (r == 0) {
            dprintf(c, "%s %d\n", me, i);
            n = read(c, b, sizeof b - 1);
            if (n > 0) b[strcspn(b, "\n")] = 0;
        }
        char want[64];
        snprintf(want, sizeof want, "%s %d", me, i);
        say("netz %d connect %d errno %d echo '%s' %s", i, r, errno, b, strcmp(b, want) ? "FALSCH" : "ok");
        close(c);
        ms(500);
    }
    return 0;
}

static int do_dsp(double hz)
{
    int fd = open("/dev/dsp", O_WRONLY);
    if (fd < 0) { say("dsp errno %d", errno); return 1; }
    int fmt = 0x10, ch = 1, rate = 22050;
    if (ioctl(fd, 0xC0045005u, &fmt) < 0 || ioctl(fd, 0xC0045006u, &ch) < 0 || ioctl(fd, 0xC0045002u, &rate) < 0) return 2;
    static int16_t b[2205];
    for (int s = 0; s < 80; s++) {
        for (int i = 0; i < 2205; i++) b[i] = (int16_t)(8000 * sin(2 * M_PI * hz * (s * 2205 + i) / rate));
        if (write(fd, b, sizeof b) != (ssize_t)sizeof b) { say("dsp write errno %d", errno); return 3; }
        if (s % 10 == 0) say("dsp %d", s);
    }
    close(fd);
    say("dsp fertig");
    return 0;
}

static int do_file(const char *dir)
{
    char p[300];
    const char *home = getenv("HOME");
    snprintf(p, sizeof p, "%s/%s/%s.txt", home ? home : "", dir, me);
    int fd = open(p, O_WRONLY | O_CREAT | O_TRUNC, 0644);
    say("datei %s fd %d errno %d", p, fd, fd < 0 ? errno : 0);
    if (fd < 0) return 1;
    dprintf(fd, "vor %s\n", me);
    for (int i = 0; i < 12; i++) { say("datei %d", i); ms(1000); }
    int n = dprintf(fd, "nach %s\n", me);
    say("datei ende write %d close %d", n, close(fd));
    return 0;
}

/* Dieselbe Wurzel in zwei Laeufen: Sperren (flock, fcntl) und Sicht auf Aenderungen des anderen (read und mmap). */
static int do_lock(int secs)
{
    int fd = open("/sperre", O_RDWR | O_CREAT, 0644);
    struct flock l = {.l_type = F_WRLCK, .l_whence = SEEK_SET, .l_len = 1};
    int r1 = flock(fd, LOCK_EX | LOCK_NB), e1 = r1 ? errno : 0;
    int r2 = fcntl(fd, F_SETLK, &l), e2 = r2 ? errno : 0;
    say("flock %d errno %d, fcntl %d errno %d", r1, e1, r2, e2);
    ms(secs * 1000);
    return 0;
}

static int do_write(int n)
{
    int fd = open("/geteilt", O_RDWR | O_CREAT | O_TRUNC, 0644);
    char b[4096];
    for (int i = 1; i <= n; i++) {
        memset(b, 0, sizeof b);
        snprintf(b, sizeof b, "%d", i);
        ssize_t w = pwrite(fd, b, sizeof b, 0);
        say("schreibe %d -> %zd", i, w);
        ms(1000);
    }
    return 0;
}

static int do_read(int n)
{
    int fd = open("/geteilt", O_RDONLY);
    if (fd < 0) { say("lesen errno %d", errno); return 1; }
    for (int i = 0; i < n; i++) {
        char b[32] = "";
        ssize_t r = pread(fd, b, 31, 0);
        char *m = mmap(0, 4096, PROT_READ, MAP_PRIVATE, fd, 0);
        say("pread %zd '%s' mmap '%s' %s", r, b, m == MAP_FAILED ? "-" : m, m != MAP_FAILED && !strcmp(b, m) ? "gleich" : "VERALTET");
        if (m != MAP_FAILED) munmap(m, 4096);
        ms(1000);
    }
    return 0;
}

int main(int argc, char **argv)
{
    const char *art = argc > 1 ? argv[1] : "tick";
    me = argc > 2 ? argv[2] : "?";
    int n = argc > 3 ? atoi(argv[3]) : 0;
    say("start %s pid %d cpus %ld", art, getpid(), sysconf(_SC_NPROCESSORS_ONLN));
    if (!strcmp(art, "segv")) { ms(1000); *(volatile int *)0 = 1; }
    if (!strcmp(art, "fork")) return do_fork(n ? n : 20);
    if (!strcmp(art, "mem")) return do_mem(n);
    if (!strcmp(art, "memkind")) {
        pid_t c = fork();
        if (c == 0) _exit(do_mem(n));
        int st = 0;
        waitpid(c, &st, 0);
        say("kind status 0x%x", st);
        ms(3000);
        return 0;
    }
    if (!strcmp(art, "threads")) {
        /* je Prozess hoechstens 64 Threads (LinuxUserProcess.MaxThreads): Rest in Kindprozesse */
        while (n > 60) {
            pid_t c = fork();
            if (c < 0) { say("fork errno %d bei rest %d", errno, n); break; }
            n -= 60;
            if (c == 0) { n = 60; break; }
            ms(50);
        }
        int i = 0, r = 0;
        pthread_attr_t at;
        pthread_attr_init(&at);
        pthread_attr_setstacksize(&at, 16384);
        for (; i < n; i++) { pthread_t t; if ((r = pthread_create(&t, &at, idle, 0))) break; }
        say("pid %d threads %d von %d, letzter fehler %d", getpid(), i, n, r);
        for (int k = 0; k < 20; k++) { if (getpid() == 1) say("threads leben %d", k); ms(1000); }
        return 0;
    }
    if (!strcmp(art, "spin")) {
        static unsigned long c[8];
        for (int i = 0; i < 4; i++) { pthread_t t; pthread_create(&t, 0, spin, &c[i]); }
        for (int k = 0; k < 15; k++) { ms(1000); say("spin %lu %lu %lu %lu cpu %d", c[0] >> 20, c[1] >> 20, c[2] >> 20, c[3] >> 20, sched_getcpu()); }
        return 0;
    }
    if (!strcmp(art, "net")) return do_net(argc > 4 ? argv[4] : "10.0.2.2", n);
    if (!strcmp(art, "lock")) return do_lock(n);
    if (!strcmp(art, "write")) return do_write(n);
    if (!strcmp(art, "read")) return do_read(n);
    if (!strcmp(art, "dsp")) return do_dsp(n ? n : 440);
    if (!strcmp(art, "file")) return do_file(argc > 4 ? argv[4] : "Downloads");
    for (int i = 0; i < (n ? n : 60); i++) { say("tick %d", i); ms(1000); }
    return 0;
}
