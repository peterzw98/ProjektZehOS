/* N5-J F6: Ein Kind blockiert in read(0) auf dem Desktop-Terminal, der Elternprozess beendet es mit SIGKILL. wait4 muss das Kind sofort
 * als "signal 9" melden, ohne dass eine Taste kommt (vorher hing der read bis zur naechsten Eingabe). Dasselbe fuer poll(0). Hinweis:
 * nur im Desktop-Terminal sinnvoll (scripts/test-linux-stdin.py); im Buendel ohne Terminal liest fd 0 sofort Ende. */
#define _GNU_SOURCE
#include "../s3/util.h"
#include <poll.h>
#include <signal.h>
#include <sys/wait.h>
#include <time.h>

static void run(const char *name, int use_poll)
{
    pid_t pid = fork();
    NEED(pid >= 0);
    if (pid == 0) {
        char c;
        if (use_poll) {
            struct pollfd p = { .fd = 0, .events = POLLIN };
            poll(&p, 1, -1);
        } else {
            read(0, &c, 1);
        }
        _exit(5);
    }
    struct timespec ts = { 0, 700 * 1000000L };
    nanosleep(&ts, NULL);
    NEED(kill(pid, SIGKILL) == 0);
    alarm(8); /* haengt wait4, endet der Elternprozess mit signal 14 und der Fall faellt auf */
    int st = 0;
    NEED(waitpid(pid, &st, 0) == pid);
    alarm(0);
    printf("%s: %s %d\n", name, WIFSIGNALED(st) ? "signal" : "exit", WIFSIGNALED(st) ? WTERMSIG(st) : WEXITSTATUS(st));
}

int main(void)
{
    INIT();
    run("read(0) killed", 0);
    run("poll(0) killed", 1);
    printf("killread ok\n");
    return 0;
}
