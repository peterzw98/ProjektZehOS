/* N5-J F3: Zyklen über SCM_RIGHTS (ein Paar trägt seine eigenen Enden) werden ohne
 * Garbage Collector nie frei. Linux begrenzt Dateien unterwegs je Benutzer auf
 * RLIMIT_NOFILE (too_many_unix_fds, ETOOMANYREFS); ohne Grenze wüchse der Kernelheap
 * mit jeder Runde. Erwartet: das erste ETOOMANYREFS nach gut 500 Runden (zwei Dateien je
 * Runde, Grenze 1024). Im Gast bleibt es danach dabei (kein GC); Linux räumt die Zyklen
 * nebenher per unix_gc ab und lässt spätere Runden wieder zu (mit ulimit -n 1024 geprüft).
 * Selbstprüfend: Exit 0, wenn alles stimmt. */
#include "util.h"
#include <string.h>
#include <sys/resource.h>
#include <sys/socket.h>
#include <unistd.h>

#define ROUNDS 5000

static int send_fds(int s, const int *fds, int n)
{
    char c = 'c';
    struct iovec iov = { &c, 1 };
    union { char buf[CMSG_SPACE(2 * sizeof(int))]; struct cmsghdr align; } u;
    memset(&u, 0, sizeof u);
    struct msghdr m = { 0 };
    m.msg_iov = &iov;
    m.msg_iovlen = 1;
    m.msg_control = u.buf;
    m.msg_controllen = CMSG_SPACE(n * sizeof(int));
    struct cmsghdr *h = CMSG_FIRSTHDR(&m);
    h->cmsg_level = SOL_SOCKET;
    h->cmsg_type = SCM_RIGHTS;
    h->cmsg_len = CMSG_LEN(n * sizeof(int));
    memcpy(CMSG_DATA(h), fds, n * sizeof(int));
    return sendmsg(s, &m, 0) == 1 ? 0 : -errno;
}

int main(void)
{
    INIT();
    struct rlimit rl = { 1024, 1024 };
    setrlimit(RLIMIT_NOFILE, &rl); /* Linux-Gegenprobe mit derselben Grenze; im Gast fest 1024 */
    int first = -1;
    for (int i = 0; i < ROUNDS; i++) {
        int sv[2];
        NEED(socketpair(AF_UNIX, SOCK_STREAM, 0, sv) == 0);
        int r = send_fds(sv[0], sv, 2);
        if (r == -ETOOMANYREFS) {
            if (first < 0)
                first = i;
        } else {
            NEED(r == 0);
        }
        NEED(close(sv[0]) == 0);
        NEED(close(sv[1]) == 0);
    }
    printf("first refused round %s\n", first >= 400 && first <= 1100 ? "in range" : "OUT OF RANGE");
    NEED(first >= 400 && first <= 1100);
    /* Ohne Weitergabe geht alles weiter: ein frisches Paar überträgt Daten. */
    int sv[2];
    char c = 0;
    NEED(socketpair(AF_UNIX, SOCK_STREAM, 0, sv) == 0);
    NEED(write(sv[0], "x", 1) == 1);
    NEED(read(sv[1], &c, 1) == 1 && c == 'x');
    printf("scm_cycle ok\n");
    return 0;
}
