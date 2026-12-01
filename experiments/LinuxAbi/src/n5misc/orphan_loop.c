/* N5-J F7: Schleife fork; das Kind forkt einen Enkel und endet, die Eltern ernten das Kind. Der Enkel endet kurz darauf. Der Kernel
 * durfte tote Zwischenprozesse samt Adressraum nie in einer Liste halten; die Schleife muss ohne Speicherwachstum durchlaufen und
 * jeder Durchgang ein Kind ernten. */
#define _GNU_SOURCE
#include "../s3/util.h"
#include <signal.h>
#include <sys/mman.h>
#include <sys/wait.h>

#define ROUNDS 150

int main(void)
{
    INIT();
    int *grand = mmap(NULL, ROUNDS * sizeof(int), PROT_READ | PROT_WRITE, MAP_SHARED | MAP_ANONYMOUS, -1, 0);
    NEED(grand != MAP_FAILED);
    /* 2 MiB private Seiten, die jedes fork mitkopiert: ein gehaltener Halter wuerde sie festhalten. */
    char *bulk = mmap(NULL, 2 << 20, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    NEED(bulk != MAP_FAILED);
    for (long i = 0; i < (2 << 20); i += 4096) bulk[i] = 1;
    int reaped = 0;
    for (int i = 0; i < ROUNDS; i++) {
        pid_t pid = fork();
        NEED(pid >= 0);
        if (pid == 0) {
            pid_t g = fork();
            CNEED(g >= 0);
            if (g == 0) { usleep(2000); _exit(0); }
            grand[i] = g;
            _exit(0);
        }
        if (waitpid(pid, NULL, 0) == pid) reaped++;
    }
    SHOWI("reaped", reaped);
    printf("done\n");
    return 0;
}
