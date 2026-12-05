/* V50: brk in 1-MiB-Schritten wachsen lassen und beruehren, bis der Speicher voll ist (ENOMEM = Rueckgabe unveraendert oder SIGKILL).
 * Direkter Systemaufruf: musl-sbrk lehnt jedes Wachstum ungleich 0 selbst mit ENOMEM ab und erreicht den Kernel nie. */
#include "util.h"
#include <sys/syscall.h>
#include <unistd.h>

int main(void)
{
    INIT();
    char *start = (char *)syscall(SYS_brk, 0);
    NEED(start != NULL && start != (char *)-1);
    char *cur = start;
    unsigned long total = 0;
    for (;;)
    {
        char *want = cur + (1L << 20);
        char *got = (char *)syscall(SYS_brk, want);
        if (got != want)
        {
            /* Linux meldet ENOMEM bei brk, indem es die alte Grenze zurueckgibt (kein errno). */
            int unchanged = got == cur;
            SHOWI("enomem", unchanged);
            SHOW("mehr als 64 MiB", total > (64UL << 20));
            CHECKEXIT(unchanged && total > (64UL << 20));
            return 0;
        }
        for (long i = 0; i < (1L << 20); i += 4096) cur[i] = 1;
        cur = want;
        total += 1UL << 20;
        if ((total & ((32UL << 20) - 1)) == 0) printf("MiB=%lu\n", total >> 20);
    }
}
