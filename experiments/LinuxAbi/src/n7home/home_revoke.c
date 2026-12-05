/* N7-home, Review #862 Befund 3: Programm für die Gastprobe test-linux-home-revoke-guest.py (Rücknahme von Freigaben in ~/Downloads).
 * Aufruf: home_revoke seed <text> legt $HOME/Downloads/shared.txt mit <text> an; home_revoke replace <text> entfernt sie und legt sie
 * mit <text> neu an (unlink + create: genau die Namensänderung, die der Kernel als vorgemerkte Rücknahme zählt). Meldet "<modus> ok\n". */
#include "util.h"
#include <fcntl.h>
#include <string.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    INIT();
    NEED(argc == 3);
    int replace = strcmp(argv[1], "replace") == 0;
    NEED(replace || strcmp(argv[1], "seed") == 0);
    const char *home = getenv("HOME");
    NEED(home != NULL && strncmp(home, "/home/", 6) == 0);
    char path[300];
    snprintf(path, sizeof path, "%s/Downloads/shared.txt", home);
    if (replace) NEED(unlink(path) == 0);
    int fd = open(path, O_WRONLY | O_CREAT | O_EXCL, 0644);
    NEED(fd >= 0);
    char text[200];
    int n = snprintf(text, sizeof text, "%s\n", argv[2]);
    NEED(write(fd, text, (size_t)n) == n && close(fd) == 0);
    char reply[32];
    n = snprintf(reply, sizeof reply, "%s ok\n", argv[1]);
    NEED(write(1, reply, (size_t)n) == n);
    return 0;
}
