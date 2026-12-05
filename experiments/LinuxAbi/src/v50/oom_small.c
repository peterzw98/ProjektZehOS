/* V50: viele kleine Abbildungen (je eine Seite, beruehrt) bis zur Grenze: Kartenverwaltung und Frames wachsen zusammen. */
#include "util.h"
#include <sys/mman.h>

int main(void)
{
    INIT();
    unsigned long n = 0;
    for (;;)
    {
        /* Erst beschreibbar abbilden und beruehren, dann jede zweite Seite schreibgeschuetzt: Nachbarn verschmelzen nicht.
         * Nicht PROT_WRITE|PROT_EXEC: ZehOS lehnt W^X-Abbildungen mit ENOMEM ab, die Probe endete sonst beim ersten Aufruf. */
        unsigned char *p = mmap(NULL, 4096, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        int e = 0;
        if (p == MAP_FAILED) e = errno;
        else
        {
            *p = 1;
            if ((n & 1) == 0 && mprotect(p, 4096, PROT_READ) != 0) e = errno;
        }
        if (e != 0)
        {
            printf("n=%lu errno=%d\n", n, e);
            SHOWI("enomem", e == ENOMEM);
            SHOW("viele", n > 1000);
            CHECKEXIT(e == ENOMEM && n > 1000);
            return 0;
        }
        n++;
        if (n % 20000 == 0) printf("n=%lu\n", n);
    }
}
