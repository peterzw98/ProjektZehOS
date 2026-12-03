/* N7-A1: Gastprobe für ausführbaren Benutzerspeicher (Plan 2026-12-02-ladybird-n7a-jit.md, Abschnitt N7-A1).
 *
 * Bildet den Schreibweg des LibJS-JIT unter Linux x86-64 nach (B6): Code liegt RX, für jeden Schreibvorgang
 * mprotect(RW), kopieren, mprotect(RX). Jeder Fall schreibt genau eine Zeile "JITPROBE <fall> ok|FAIL <grund>".
 * Statisch gegen musl, ohne PIE (wie experiments/LinuxAbi/build.sh):
 *   musl-gcc -static -fno-pie -no-pie -O2 -Wall -Wextra -Werror -pthread -o jitprobe scripts/jit-probe.c
 * Aufruf: jitprobe [runden-repatch] [runden-cross-cpu]   (Standard je 10000)
 */
#define _GNU_SOURCE
#include <errno.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#define PAGE 4096
typedef int (*code_fn)(void);

static int failures;

static void line(const char *fall, int ok, const char *fmt, ...)
{
    char text[256];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(text, sizeof text, fmt, ap);
    va_end(ap);
    if (!ok)
        failures++;
    printf("JITPROBE %s %s %s\n", fall, ok ? "ok" : "FAIL", text);
    fflush(stdout);
}

/* mov eax, imm32; ret */
static void emit(unsigned char *p, uint32_t imm)
{
    p[0] = 0xB8;
    memcpy(p + 1, &imm, 4);
    p[5] = 0xC3;
}

static uint64_t now_ns(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000000u + (uint64_t)ts.tv_nsec;
}

/* Schreibweg wie executable_memory.rs: RW, kopieren, RX. Liefert 0 oder errno. */
static int patch(unsigned char *page, uint32_t imm)
{
    if (mprotect(page, PAGE, PROT_READ | PROT_WRITE) != 0)
        return errno;
    emit(page, imm);
    if (mprotect(page, PAGE, PROT_READ | PROT_EXEC) != 0)
        return errno;
    return 0;
}

static unsigned char *map_rx(void)
{
    void *p = mmap(NULL, PAGE, PROT_READ | PROT_EXEC, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    return p == MAP_FAILED ? NULL : p;
}

static void case_rx_flip(void)
{
    unsigned char *page = map_rx();
    if (!page) {
        line("rx-flip", 0, "mmap(RX) errno=%d", errno);
        return;
    }
    int e = patch(page, 0x1234567u);
    if (e) {
        line("rx-flip", 0, "mprotect errno=%d", e);
    } else {
        int v = ((code_fn)page)();
        line("rx-flip", v == 0x1234567, "wert=%#x", (unsigned)v);
    }
    munmap(page, PAGE);
}

static void case_repatch(int rounds)
{
    unsigned char *page = map_rx();
    if (!page) {
        line("repatch", 0, "mmap(RX) errno=%d", errno);
        return;
    }
    uint64_t in_mprotect = 0, start = now_ns();
    int wrong = 0, err = 0;
    for (int i = 0; i < rounds && !err; i++) {
        uint32_t imm = 0x5A000000u + (uint32_t)i;
        uint64_t t0 = now_ns();
        err = patch(page, imm);
        in_mprotect += now_ns() - t0;
        if (!err && (uint32_t)((code_fn)page)() != imm)
            wrong++;
    }
    uint64_t total = now_ns() - start;
    munmap(page, PAGE);
    line("repatch", !err && !wrong, "runden=%d falsch=%d errno=%d ns_je_paar=%llu gesamt_ms=%llu", rounds, wrong, err,
         (unsigned long long)(rounds ? in_mprotect / (uint64_t)rounds : 0), (unsigned long long)(total / 1000000u));
}

/* cross-cpu: A ruft auf, B patcht unter einem Mutex; A ruft nie, während B schreibt (wie im JIT, B6).
 * Jede Runde hat vier Schritte: B schaltet auf RW und schreibt, A liest die Seite (damit liegt auf A's CPU ein TLB-Eintrag
 * mit NX), B schaltet auf RX, A ruft auf. Fehlte beim Wechsel RW -> RX der Abschuss auf A's CPU, sähe A noch NX und bekäme
 * einen unechten Ausführfehler (B5); "stale" zählt die Runden, in denen das möglich war (A las und rief auf derselben CPU,
 * B schaltete auf einer anderen). Die Zeit je mprotect-Paar misst nur die beiden Aufrufe in B, während A's Thread die
 * Tabelle auf einer anderen CPU geladen hat (A3); das Warten dazwischen zählt nicht.
 * Gewartet wird über eine Bedingungsvariable, nicht mit sched_yield: Das ist im Gast ein No-op (LINUX_ABI, Aufruf 24),
 * eine Spinwarte hielte auf einer CPU bis zum nächsten Tick an. */
enum { CC_CALL, CC_WRITE, CC_READ, CC_RX, CC_END };
static struct {
    pthread_mutex_t lock;
    pthread_cond_t changed;
    unsigned char *page;
    int step; /* CC_*: wer dran ist; unter lock */
    uint32_t expected;
    int rounds, wrong, err, calls, patches, read_wrong;
    int aff_a, aff_b;
    unsigned cpus_a, cpus_b;  /* Bitmasken aus getcpu */
    unsigned read_cpu, rx_cpu; /* CPU von A beim Lesen, CPU von B bei mprotect(RX) */
    int foreign;              /* Aufrufe auf einer anderen CPU als der von mprotect(RX) */
    int stale;                /* Runden mit möglichem veraltetem NX-Eintrag (siehe oben) */
    uint64_t pair_ns;         /* Summe der Zeit in mprotect(RW) + mprotect(RX) */
} cc = { .lock = PTHREAD_MUTEX_INITIALIZER, .changed = PTHREAD_COND_INITIALIZER };

/* CPU des Aufrufers über getcpu (gibt es im Gast, vgl. experiments/LinuxAbi/src/n4smp); 32 heißt unbekannt. */
static unsigned current_cpu(void)
{
    unsigned cpu = 0, node = 0;
    return syscall(SYS_getcpu, &cpu, &node, NULL) == 0 ? (cpu & 31) : 32;
}

static void note_cpu(unsigned *mask, unsigned cpu)
{
    if (cpu < 32)
        *mask |= 1u << cpu;
}

static int bind_cpu(int cpu)
{
    cpu_set_t set;
    CPU_ZERO(&set);
    CPU_SET(cpu, &set);
    return sched_setaffinity(0, sizeof set, &set) == 0 ? 0 : errno;
}

/* Unter lock: auf den eigenen Schritt warten. */
static void cc_wait(int a_side)
{
    for (;;) {
        int s = cc.step;
        if (s == CC_END || (a_side ? (s == CC_CALL || s == CC_READ) : (s == CC_WRITE || s == CC_RX)))
            return;
        pthread_cond_wait(&cc.changed, &cc.lock);
    }
}

static void cc_next(int step)
{
    cc.step = step;
    pthread_cond_broadcast(&cc.changed);
}

static void *thread_a(void *arg)
{
    (void)arg;
    cc.aff_a = bind_cpu(1);
    pthread_mutex_lock(&cc.lock);
    for (;;) {
        cc_wait(1);
        if (cc.step == CC_END)
            break;
        unsigned cpu = current_cpu();
        note_cpu(&cc.cpus_a, cpu);
        if (cc.step == CC_READ) {
            /* Lesen in der RW-Phase legt den Eintrag mit NX auf dieser CPU an. */
            const volatile unsigned char *imm = cc.page + 1;
            uint32_t seen = (uint32_t)imm[0] | (uint32_t)imm[1] << 8 | (uint32_t)imm[2] << 16 | (uint32_t)imm[3] << 24;
            if (seen != cc.expected)
                cc.read_wrong++;
            cc.read_cpu = cpu;
            cc_next(CC_RX);
            continue;
        }
        if ((uint32_t)((code_fn)cc.page)() != cc.expected)
            cc.wrong++;
        if (cc.calls > 0 && cpu < 32 && cc.rx_cpu < 32 && cpu != cc.rx_cpu) {
            cc.foreign++;
            if (cpu == cc.read_cpu)
                cc.stale++;
        }
        cc.calls++;
        cc_next(cc.calls < cc.rounds ? CC_WRITE : CC_END);
    }
    pthread_mutex_unlock(&cc.lock);
    return NULL;
}

static void *thread_b(void *arg)
{
    (void)arg;
    cc.aff_b = bind_cpu(2);
    pthread_mutex_lock(&cc.lock);
    for (uint32_t n = 1;; n++) {
        cc_wait(0);
        if (cc.step == CC_END)
            break;
        uint32_t imm = 0x3C000000u + n;
        uint64_t t0 = now_ns();
        int e = mprotect(cc.page, PAGE, PROT_READ | PROT_WRITE) == 0 ? 0 : errno;
        cc.pair_ns += now_ns() - t0;
        if (!e)
            emit(cc.page, imm);
        if (e && !cc.err)
            cc.err = e;
        cc.expected = imm;
        note_cpu(&cc.cpus_b, current_cpu());
        cc_next(CC_READ);
        cc_wait(0);
        if (cc.step == CC_END)
            break;
        t0 = now_ns();
        e = mprotect(cc.page, PAGE, PROT_READ | PROT_EXEC) == 0 ? 0 : errno;
        cc.pair_ns += now_ns() - t0;
        if (e && !cc.err)
            cc.err = e;
        cc.rx_cpu = current_cpu();
        note_cpu(&cc.cpus_b, cc.rx_cpu);
        cc.patches++;
        cc_next(CC_CALL);
    }
    pthread_mutex_unlock(&cc.lock);
    return NULL;
}

static void case_cross_cpu(int rounds)
{
    cc.page = map_rx();
    if (!cc.page) {
        line("cross-cpu", 0, "mmap(RX) errno=%d", errno);
        return;
    }
    cc.rounds = rounds;
    cc.expected = 0x3C000000u;
    int e = patch(cc.page, cc.expected);
    if (e) {
        line("cross-cpu", 0, "mprotect errno=%d", e);
        return;
    }
    cc.rx_cpu = current_cpu();
    cc.step = CC_CALL;
    pthread_t a, b;
    uint64_t start = now_ns();
    if (pthread_create(&b, NULL, thread_b, NULL) != 0 || pthread_create(&a, NULL, thread_a, NULL) != 0) {
        line("cross-cpu", 0, "pthread_create");
        return;
    }
    pthread_join(a, NULL);
    pthread_join(b, NULL);
    uint64_t total = now_ns() - start;
    munmap(cc.page, PAGE);
    /* Bindung ist kein Kriterium: ohne sched_setaffinity (im Gast -ENOSYS) laufen beide ungebunden; "fremd" und "stale"
     * sind nur Angaben, der Scheduler entscheidet. Bei einer CPU sind beide 0. */
    line("cross-cpu",
         cc.calls == rounds && !cc.wrong && !cc.read_wrong && !cc.err && cc.patches == rounds - 1,
         "runden=%d aufrufe=%d patches=%d falsch=%d lesen_falsch=%d errno=%d bindung_a=%d bindung_b=%d cpus_a=%#x cpus_b=%#x "
         "fremd=%d stale=%d ns_je_paar=%llu gesamt_ms=%llu",
         rounds, cc.calls, cc.patches, cc.wrong, cc.read_wrong, cc.err, cc.aff_a, cc.aff_b, cc.cpus_a, cc.cpus_b,
         cc.foreign, cc.stale, (unsigned long long)(cc.patches ? cc.pair_ns / (uint64_t)cc.patches : 0),
         (unsigned long long)(total / 1000000u));
}

static void case_wx_refused(void)
{
    void *p = mmap(NULL, PAGE, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    int mmap_errno = p == MAP_FAILED ? errno : 0;
    if (p != MAP_FAILED)
        munmap(p, PAGE);
    p = mmap(NULL, PAGE, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (p == MAP_FAILED) {
        line("wx-refused", 0, "mmap(RW) errno=%d", errno);
        return;
    }
    int rc = mprotect(p, PAGE, PROT_READ | PROT_WRITE | PROT_EXEC);
    int mprotect_errno = rc ? errno : 0;
    munmap(p, PAGE);
    line("wx-refused", mmap_errno == ENOMEM && mprotect_errno == ENOMEM, "mmap_errno=%d mprotect_errno=%d", mmap_errno,
         mprotect_errno);
}

static int report_fd = -1;

static void on_segv(int sig, siginfo_t *info, void *uc)
{
    (void)uc;
    int msg[2] = { info->si_code, (int)((uintptr_t)info->si_addr & 0xFFF) };
    if (write(report_fd, msg, sizeof msg) != (ssize_t)sizeof msg)
        _exit(3);
    /* Zurück auf SIG_DFL und zurückkehren: Der Abruf scheitert erneut und beendet das Kind mit SIGSEGV. */
    signal(sig, SIG_DFL);
}

static void case_nx_fault(void)
{
    int fds[2];
    if (pipe(fds) != 0) {
        line("nx-fault", 0, "pipe errno=%d", errno);
        return;
    }
    unsigned char *page = mmap(NULL, PAGE, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (page == MAP_FAILED) {
        line("nx-fault", 0, "mmap(RW) errno=%d", errno);
        return;
    }
    emit(page, 1);
    pid_t pid = fork();
    if (pid < 0) {
        line("nx-fault", 0, "fork errno=%d", errno);
        return;
    }
    if (pid == 0) {
        close(fds[0]);
        report_fd = fds[1];
        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_sigaction = on_segv;
        sa.sa_flags = SA_SIGINFO;
        sigaction(SIGSEGV, &sa, NULL);
        int v = ((code_fn)page)();
        _exit(v == 1 ? 10 : 11); /* NX hat nicht gegriffen */
    }
    close(fds[1]);
    int msg[2] = { -1, -1 }, status = 0;
    ssize_t got = read(fds[0], msg, sizeof msg);
    close(fds[0]);
    waitpid(pid, &status, 0);
    munmap(page, PAGE);
    int sig = WIFSIGNALED(status) ? WTERMSIG(status) : 0;
    int code = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
    line("nx-fault", got == (ssize_t)sizeof msg && msg[0] == SEGV_ACCERR && msg[1] == 0 && sig == SIGSEGV,
         "si_code=%d si_addr_off=%d kind_signal=%d kind_exit=%d", msg[0], msg[1], sig, code);
}

/* nx-flip (A5): Ausführfehler auf einer frisch umgeschalteten Seite mit zwei Threads. Im fork-Kind führt Thread T die RX-Seite
 * aus (damit liegt auf T's CPU ein TLB-Eintrag mit Ausführrecht), der Hauptthread schaltet sie auf RW und schreibt neuen Code,
 * danach führt T erneut aus. Das muss als SIGSEGV mit SEGV_ACCERR enden und nur das Kind beenden. Liefe der zweite Aufruf
 * durch (alter Eintrag ohne Abschuss), wäre W^X auf T's CPU gebrochen. "fremd" zählt die Kinder, in denen T auf einer anderen
 * CPU lief als mprotect; nur dort prüft der Fall den Abschuss an eine andere CPU. */
static struct {
    pthread_mutex_t lock;
    pthread_cond_t changed;
    unsigned char *page;
    int step; /* 0: T führt aus, 1: Hauptthread schaltet um, 2: T führt erneut aus */
} nf = { .lock = PTHREAD_MUTEX_INITIALIZER, .changed = PTHREAD_COND_INITIALIZER };

static void on_segv_flip(int sig, siginfo_t *info, void *uc)
{
    (void)uc;
    int msg[3] = { info->si_code, (int)((uintptr_t)info->si_addr & 0xFFF), (int)current_cpu() };
    if (write(report_fd, msg, sizeof msg) != (ssize_t)sizeof msg)
        _exit(3);
    signal(sig, SIG_DFL);
}

static void nf_step(int step)
{
    pthread_mutex_lock(&nf.lock);
    nf.step = step;
    pthread_cond_broadcast(&nf.changed);
    pthread_mutex_unlock(&nf.lock);
}

static void nf_wait(int step)
{
    pthread_mutex_lock(&nf.lock);
    while (nf.step != step)
        pthread_cond_wait(&nf.changed, &nf.lock);
    pthread_mutex_unlock(&nf.lock);
}

static void *nf_thread(void *arg)
{
    (void)arg;
    int first = ((code_fn)nf.page)();
    nf_step(first == 1 ? 1 : -1);
    if (first != 1)
        return NULL;
    nf_wait(2);
    int v = ((code_fn)nf.page)();
    int msg[3] = { -2, v, (int)current_cpu() }; /* NX hat nicht gegriffen */
    if (write(report_fd, msg, sizeof msg) != (ssize_t)sizeof msg)
        _exit(3);
    _exit(10);
}

/* Ein Kind; liefert 1 bei bestandenem Fall, setzt *fremd, wenn T und mprotect auf verschiedenen CPUs liefen. */
static int nx_flip_once(int *fremd, char *why, size_t why_len)
{
    int fds[2];
    if (pipe(fds) != 0) {
        snprintf(why, why_len, "pipe errno=%d", errno);
        return 0;
    }
    pid_t pid = fork();
    if (pid < 0) {
        snprintf(why, why_len, "fork errno=%d", errno);
        close(fds[0]);
        close(fds[1]);
        return 0;
    }
    if (pid == 0) {
        close(fds[0]);
        report_fd = fds[1];
        nf.page = map_rx();
        if (!nf.page || patch(nf.page, 1) != 0)
            _exit(12);
        struct sigaction sa;
        memset(&sa, 0, sizeof sa);
        sa.sa_sigaction = on_segv_flip;
        sa.sa_flags = SA_SIGINFO;
        sigaction(SIGSEGV, &sa, NULL);
        pthread_t t;
        if (pthread_create(&t, NULL, nf_thread, NULL) != 0)
            _exit(13);
        pthread_mutex_lock(&nf.lock);
        while (nf.step == 0)
            pthread_cond_wait(&nf.changed, &nf.lock);
        int ok = nf.step == 1;
        pthread_mutex_unlock(&nf.lock);
        if (!ok)
            _exit(14);
        int main_cpu = (int)current_cpu();
        if (mprotect(nf.page, PAGE, PROT_READ | PROT_WRITE) != 0)
            _exit(15);
        emit(nf.page, 2);
        int msg[3] = { -1, 0, main_cpu };
        if (write(report_fd, msg, sizeof msg) != (ssize_t)sizeof msg)
            _exit(3);
        nf_step(2);
        pthread_join(t, NULL); /* kehrt nicht zurück: T beendet das Kind */
        _exit(16);
    }
    close(fds[1]);
    int head[3] = { 0, 0, 32 }, tail[3] = { 0, 0, 32 }, status = 0;
    ssize_t got1 = read(fds[0], head, sizeof head);
    ssize_t got2 = read(fds[0], tail, sizeof tail);
    close(fds[0]);
    waitpid(pid, &status, 0);
    int sig = WIFSIGNALED(status) ? WTERMSIG(status) : 0;
    int code = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
    int ok = got1 == (ssize_t)sizeof head && got2 == (ssize_t)sizeof tail && head[0] == -1 && tail[0] == SEGV_ACCERR &&
             tail[1] == 0 && sig == SIGSEGV;
    *fremd = ok && head[2] < 32 && tail[2] < 32 && head[2] != tail[2];
    snprintf(why, why_len, "si_code=%d si_addr_off=%d cpu_mprotect=%d cpu_t=%d kind_signal=%d kind_exit=%d", tail[0],
             tail[1], head[2], tail[2], sig, code);
    return ok;
}

static void case_nx_flip(int children)
{
    int passed = 0, fremd = 0, failed = 0;
    char why[160] = "keine Kinder";
    for (int i = 0; i < children; i++) {
        int f = 0;
        char text[160];
        if (nx_flip_once(&f, text, sizeof text))
            passed++;
        else if (!failed++)
            snprintf(why, sizeof why, "%s", text); /* erster Fehlschlag */
        fremd += f;
    }
    if (passed == children)
        snprintf(why, sizeof why, "alle SIGSEGV mit si_code=%d", SEGV_ACCERR);
    line("nx-flip", passed == children, "kinder=%d bestanden=%d fremd=%d %s", children, passed, fremd, why);
}

static void case_memfd_dual(void)
{
    int fd = (int)syscall(SYS_memfd_create, "jitprobe", 0u);
    if (fd < 0) {
        line("memfd-dual", 0, "memfd_create errno=%d", errno);
        return;
    }
    if (ftruncate(fd, PAGE) != 0) {
        line("memfd-dual", 0, "ftruncate errno=%d", errno);
        close(fd);
        return;
    }
    unsigned char *rw = mmap(NULL, PAGE, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    unsigned char *rx = mmap(NULL, PAGE, PROT_READ | PROT_EXEC, MAP_SHARED, fd, 0);
    close(fd);
    if (rw == MAP_FAILED || rx == MAP_FAILED) {
        line("memfd-dual", 0, "mmap rw=%d rx=%d errno=%d", rw != MAP_FAILED, rx != MAP_FAILED, errno);
        return;
    }
    int wrong = 0;
    for (uint32_t i = 0; i < 100; i++) {
        emit(rw, 0x77000000u + i);
        if ((uint32_t)((code_fn)rx)() != 0x77000000u + i)
            wrong++;
    }
    munmap(rw, PAGE);
    munmap(rx, PAGE);
    line("memfd-dual", !wrong, "runden=100 falsch=%d", wrong);
}

static void case_pkey(void)
{
    long rc = syscall(330, 0L, 0L);
    int e = rc < 0 ? errno : 0;
    line("pkey", rc == -1 && e == ENOSYS, "rc=%ld errno=%d", rc, e);
}

int main(int argc, char **argv)
{
    int repatch = argc > 1 ? atoi(argv[1]) : 10000;
    int cross = argc > 2 ? atoi(argv[2]) : 10000;
    printf("JITPROBE start cpus=%ld\n", sysconf(_SC_NPROCESSORS_ONLN));
    fflush(stdout);
    case_rx_flip();
    case_repatch(repatch);
    case_cross_cpu(cross);
    case_wx_refused();
    case_nx_fault();
    case_nx_flip(10);
    case_memfd_dual();
    case_pkey();
    printf("JITPROBE ende %s fehler=%d\n", failures ? "FAIL" : "ok", failures);
    fflush(stdout);
    return failures ? 1 : 0;
}
