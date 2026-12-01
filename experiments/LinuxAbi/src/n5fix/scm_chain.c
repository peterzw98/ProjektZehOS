/* N5-J F1: Kette aus Unix-Sockets in Unix-Sockets (SCM_RIGHTS). Je Runde ein neues Paar,
 * das Empfangsende des alten Paars hineinschicken, altes Paar schließen; nur vier Nummern
 * offen. Das letzte close gibt die ganze Kette frei; früher geschah das rekursiv und lief
 * über den Kernelstapel. Am Ende der Kette steckt eine Pipe: Ihr Lesende sieht EOF erst,
 * wenn wirklich alles frei ist. Mit Grenze für Dateien unterwegs (F3) endet die Kette früher
 * mit ETOOMANYREFS wie unter Linux ohne CAP_SYS_RESOURCE; das ist hier kein Fehler.
 * Selbstprüfend: Exit 0, wenn alles stimmt. */
#include "util.h"
#include <string.h>
#include <sys/socket.h>
#include <unistd.h>

#define ROUNDS 10000

static int send_fd(int s, int fd)
{
    char c = 's';
    struct iovec iov = { &c, 1 };
    union { char buf[CMSG_SPACE(sizeof(int))]; struct cmsghdr align; } u;
    memset(&u, 0, sizeof u);
    struct msghdr m = { 0 };
    m.msg_iov = &iov;
    m.msg_iovlen = 1;
    m.msg_control = u.buf;
    m.msg_controllen = sizeof u.buf;
    struct cmsghdr *h = CMSG_FIRSTHDR(&m);
    h->cmsg_level = SOL_SOCKET;
    h->cmsg_type = SCM_RIGHTS;
    h->cmsg_len = CMSG_LEN(sizeof(int));
    memcpy(CMSG_DATA(h), &fd, sizeof fd);
    return sendmsg(s, &m, 0) == 1 ? 0 : -errno;
}

int main(void)
{
    INIT();
    int p[2], sv[2];
    NEED(pipe(p) == 0);
    NEED(socketpair(AF_UNIX, SOCK_STREAM, 0, sv) == 0);
    NEED(send_fd(sv[0], p[1]) == 0);
    NEED(close(p[1]) == 0);
    int rounds = 0, limited = 0;
    for (; rounds < ROUNDS; rounds++) {
        int nv[2];
        NEED(socketpair(AF_UNIX, SOCK_STREAM, 0, nv) == 0);
        int r = send_fd(nv[0], sv[1]);
        if (r == -ETOOMANYREFS) {
            close(nv[0]);
            close(nv[1]);
            limited = 1;
            break;
        }
        NEED(r == 0);
        NEED(close(sv[0]) == 0);
        NEED(close(sv[1]) == 0);
        sv[0] = nv[0];
        sv[1] = nv[1];
    }
    /* Unter Linux (ohne Root) und mit F3 greift die Grenze bei RLIMIT_NOFILE (1024) Dateien unterwegs. */
    NEED(limited ? rounds >= 500 : rounds == ROUNDS);
    printf("chain built\n");
    NEED(close(sv[0]) == 0);
    NEED(close(sv[1]) == 0);
    char c;
    NEED(read(p[0], &c, 1) == 0);
    printf("chain released\n");
    /* Danach geht alles weiter wie vorher: ein frisches Paar überträgt eine Pipe. */
    NEED(socketpair(AF_UNIX, SOCK_STREAM, 0, sv) == 0);
    NEED(send_fd(sv[0], 1) == 0);
    printf("scm_chain ok\n");
    return 0;
}
