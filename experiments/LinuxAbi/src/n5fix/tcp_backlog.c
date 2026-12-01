/* N5-J F2: nichtblockierende connect auf einen Lauschenden mit Rückstand 0, jeweils
 * gleich wieder geschlossen, ohne accept. Früher stellte jedes connect ein Ende an, der
 * Rückstand wuchs ohne Grenze. Linux verwirft das SYN, sobald der Rückstand voll ist
 * (dort wartet genau eine Verbindung); ZehOS stellt höchstens 128 darüber an.
 * Selbstprüfend: Exit 0, wenn alles stimmt. */
#include "util.h"
#include <arpa/inet.h>
#include <fcntl.h>
#include <netinet/in.h>
#include <string.h>
#include <sys/socket.h>
#include <unistd.h>

#define ROUNDS 3000

int main(void)
{
    INIT();
    int l = socket(AF_INET, SOCK_STREAM | SOCK_NONBLOCK, 0);
    NEED(l >= 0);
    struct sockaddr_in a = { 0 };
    a.sin_family = AF_INET;
    a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    NEED(bind(l, (struct sockaddr *)&a, sizeof a) == 0);
    NEED(listen(l, 0) == 0);
    socklen_t al = sizeof a;
    NEED(getsockname(l, (struct sockaddr *)&a, &al) == 0);
    for (int i = 0; i < ROUNDS; i++) {
        int c = socket(AF_INET, SOCK_STREAM | SOCK_NONBLOCK, 0);
        NEED(c >= 0);
        int r = connect(c, (struct sockaddr *)&a, sizeof a);
        NEED(r == 0 || errno == EINPROGRESS);
        NEED(close(c) == 0);
    }
    int queued = 0, s;
    while ((s = accept(l, NULL, NULL)) >= 0) {
        queued++;
        close(s);
    }
    NEED(errno == EAGAIN);
    printf("queue %s\n", queued >= 1 && queued <= 129 ? "bounded" : "UNBOUNDED");
    NEED(queued >= 1 && queued <= 129);
    /* Der Lauschende arbeitet weiter: blockierendes connect, accept, Echo. */
    int c = socket(AF_INET, SOCK_STREAM, 0);
    NEED(c >= 0);
    NEED(connect(c, (struct sockaddr *)&a, sizeof a) == 0);
    NEED(fcntl(l, F_SETFL, 0) == 0);
    s = accept(l, NULL, NULL);
    NEED(s >= 0);
    char ch = 0;
    NEED(write(c, "y", 1) == 1);
    NEED(read(s, &ch, 1) == 1 && ch == 'y');
    printf("tcp_backlog ok\n");
    return 0;
}
