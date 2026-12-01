/* N5-J: laeuft nach dem Fuzz: Der Kernel lebt, Speicher und Ausgabe funktionieren. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

int main(void)
{
    setvbuf(stdout, NULL, _IONBF, 0);
    size_t n = 4UL << 20;
    char *p = malloc(n);
    if (!p) return 2;
    memset(p, 7, n);
    printf("alive\n");
    return 0;
}
