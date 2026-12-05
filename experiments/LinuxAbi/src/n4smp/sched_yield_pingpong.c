/* sched_yield-Ping-Pong: Zwei Threads wechseln sich strikt ab; jeder wartet per sched_yield-Spinwarte, bis er dran ist.
 * Auf EINER CPU kostet jeder Wechsel ohne echtes Yield einen Timertakt (~10 ms): 50 Runden = 100 Wechsel = ~1 s; mit
 * Thread.Yield im Kernel enden sie in wenigen ms. Grenze auf einer CPU daher 0,125 s (unter N*Tick/4 mit Tick 10 ms);
 * auf mehreren CPUs laufen die Threads parallel, dort prueft die Probe nur die Terminierung (Grenze 20 s). */
#define _GNU_SOURCE
#include "../s3/util.h"
#include <pthread.h>
#include <sched.h>
#include <stdatomic.h>
#include <time.h>
#include <unistd.h>

#define ROUNDS 50
static atomic_int turn;

static void *peer(void *arg)
{
    (void)arg;
    for (int i = 0; i < ROUNDS; i++) {
        while (atomic_load(&turn) != 1) sched_yield();
        atomic_store(&turn, 0);
    }
    return NULL;
}

int main(void)
{
    INIT();
    pthread_t t;
    NEED(pthread_create(&t, NULL, peer, NULL) == 0);
    struct timespec a, b;
    clock_gettime(CLOCK_MONOTONIC, &a);
    for (int i = 0; i < ROUNDS; i++) {
        atomic_store(&turn, 1);
        while (atomic_load(&turn) != 0) sched_yield();
    }
    clock_gettime(CLOCK_MONOTONIC, &b);
    pthread_join(t, NULL);
    double s = (double)(b.tv_sec - a.tv_sec) + (double)(b.tv_nsec - a.tv_nsec) / 1e9;
    long cpus = sysconf(_SC_NPROCESSORS_ONLN);
    double limit = cpus <= 1 ? 0.125 : 20.0;
    if (s < limit) printf("pingpong ok\n");
    else printf("fail %.3f s (cpus %ld)\n", s, cpus);
    return 0;
}
