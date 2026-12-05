/* sched_yield-Ping-Pong: Zwei Threads wechseln sich strikt ab; jeder wartet per sched_yield-Spinwarte, bis er dran ist.
 * Gibt sched_yield die CPU nicht ab, kostet jeder Wechsel auf einer CPU einen Timertakt (~10 ms) und 2000 Runden
 * brauchen Minuten; mit Thread.Yield im Kernel enden sie in Sekunden. Ausgabe "pingpong ok" bei 2000 Runden unter 20 s
 * Wandzeit (auf einer CPU wie auf mehreren). */
#define _GNU_SOURCE
#include "../s3/util.h"
#include <pthread.h>
#include <sched.h>
#include <stdatomic.h>
#include <time.h>

#define ROUNDS 2000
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
    if (s < 20.0) printf("pingpong ok\n");
    else printf("fail %.1f s\n", s);
    return 0;
}
