/* N7-home, Review #862 Befund 4: hält /data für die Gastprobe test-linux-home-hold-guest.py lange genug offen.
 * Aufruf: home_hold <profilordner> oder home_hold save. Schreibt $HOME/Downloads/hold.txt ("vor"), meldet "hold begin\n", schläft
 * HOLD_SECONDS, hängt dann "nach" an und meldet "hold end\n". Hat der Kernel /data währenddessen ausgehängt, scheitert das Anhängen:
 * NEED, Exit 2. Mit "save" (Paket mit capability=storage ohne files, Befund 3) dasselbe mit /save/hold.txt statt ~/Downloads; dort
 * liegen auch die Paketdateien auf /data, die der Kernel beim Laufen nachlädt. */
#include "util.h"
#include <fcntl.h>
#include <string.h>
#include <unistd.h>

#define HOLD_SECONDS 40

static int append(const char *path, const char *text, int flags)
{
    int fd = open(path, O_WRONLY | O_CREAT | flags, 0644);
    if (fd < 0) return -1;
    size_t n = strlen(text);
    return write(fd, text, n) == (ssize_t)n && close(fd) == 0 ? 0 : -1;
}

int main(int argc, char **argv)
{
    INIT();
    NEED(argc == 2);
    char path[300];
    if (strcmp(argv[1], "save") == 0) {
        snprintf(path, sizeof path, "/save/hold.txt");
    } else {
        NEED(argv[1][0] == '.');
        const char *home = getenv("HOME");
        NEED(home != NULL && strncmp(home, "/home/", 6) == 0);
        snprintf(path, sizeof path, "%s/Downloads/hold.txt", home);
    }
    NEED(append(path, "vor\n", O_TRUNC) == 0);
    NEED(write(1, "hold begin\n", 11) == 11);
    sleep(HOLD_SECONDS);
    NEED(append(path, "nach\n", O_APPEND) == 0);
    NEED(write(1, "hold end\n", 9) == 9);
    return 0;
}
