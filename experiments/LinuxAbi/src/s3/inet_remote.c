/* N5-A: TCP nach außen mit Namensauflösung über den DNS-Dienst des Laufs (127.0.0.53 aus /etc/resolv.conf).
 * Aufruf: inet_remote <hostname> <port> <pfad> [<geschlossener-port>]
 * getaddrinfo mit einem Hostnamen (musl fragt A und AAAA beim Namensserver), nichtblockierendes connect mit poll und
 * SO_ERROR, HTTP/1.0-GET, Antwort bis EOF; optional verweigertes connect auf einen geschlossenen Port und ein Name, den
 * der Server nicht kennt. Erfolg: letzte Zeile "inet-remote ok". Die Gegenstelle liefert der Gasttest
 * (scripts/test-linux-inet-guest.py); Adressen und Ports werden nie ausgegeben.
 * Ohne Argumente (Satzlauf s3 von einer Datenplatte, ohne Netz) nur eine feste Zeile und Exitcode 2. */
#define _GNU_SOURCE
#include "util.h"
#include <fcntl.h>
#include <netdb.h>
#include <netinet/in.h>
#include <poll.h>
#include <signal.h>
#include <string.h>
#include <sys/socket.h>

#define BODY_MARK "ZEHOS-INET-REMOTE-BODY"

static int open_nonblock(const struct addrinfo *ai, int *so_error)
{
    int s = socket(ai->ai_family, ai->ai_socktype | SOCK_NONBLOCK, ai->ai_protocol);
    if (s < 0) return -1;
    int r = connect(s, ai->ai_addr, ai->ai_addrlen);
    if (r != 0 && errno != EINPROGRESS) { *so_error = errno; return s; }
    struct pollfd pf = { s, POLLOUT, 0 };
    if (poll(&pf, 1, 20000) != 1) { *so_error = -1; return s; }
    socklen_t l = sizeof *so_error;
    if (getsockopt(s, SOL_SOCKET, SO_ERROR, so_error, &l) != 0) *so_error = -2;
    return s;
}

int main(int argc, char **argv)
{
    INIT();
    alarm(120);   /* TCG und ein unbekannter Name (musl wartet bis 10 s) brauchen mehr als die 30 s aus INIT */
    signal(SIGPIPE, SIG_IGN);
    if (argc < 4) {
        printf("inet_remote: Aufruf inet_remote <hostname> <port> <pfad> [<geschlossener-port>]\n");
        return 2;
    }
    const char *host = argv[1], *port = argv[2], *path = argv[3];

    struct addrinfo hints, *res = NULL;
    memset(&hints, 0, sizeof hints);
    hints.ai_family = AF_UNSPEC;
    hints.ai_socktype = SOCK_STREAM;
    int g = getaddrinfo(host, port, &hints, &res);
    SHOWI("getaddrinfo", g);
    NEED(g == 0 && res != NULL);
    int n4 = 0, n6 = 0;
    for (struct addrinfo *a = res; a; a = a->ai_next) {
        if (a->ai_family == AF_INET) n4++;
        if (a->ai_family == AF_INET6) n6++;
    }
    SHOW("IPv4-Adresse erhalten", n4 > 0);
    SHOWI("IPv6-Adressen", n6);
    struct addrinfo *v4 = res;
    while (v4 && v4->ai_family != AF_INET) v4 = v4->ai_next;
    NEED(v4 != NULL);

    int err = 0;
    int s = open_nonblock(v4, &err);
    NEED(s >= 0);
    SHOWI("SO_ERROR nach connect", err);
    NEED(err == 0);
    NEED(fcntl(s, F_SETFL, fcntl(s, F_GETFL) & ~O_NONBLOCK) == 0);
    char req[512];
    int len = snprintf(req, sizeof req, "GET %s HTTP/1.0\r\nHost: %s\r\nConnection: close\r\n\r\n", path, host);
    NEED(len > 0 && len < (int)sizeof req);
    for (int put = 0; put < len;) {
        ssize_t w = write(s, req + put, len - put);
        NEED(w > 0);
        put += (int)w;
    }
    static char resp[65536];
    int got = 0;
    for (;;) {
        ssize_t r = read(s, resp + got, sizeof resp - 1 - got);
        NEED(r >= 0);
        if (r == 0) break;
        got += (int)r;
        NEED(got < (int)sizeof resp - 1);
    }
    resp[got] = 0;
    close(s);
    int status_ok = strncmp(resp, "HTTP/1.", 7) == 0 && strncmp(resp + 8, " 200", 4) == 0;
    int body_ok = strstr(resp, BODY_MARK) != NULL;
    SHOW("HTTP 200", status_ok);
    SHOW("Inhalt vollständig", body_ok);
    SHOW("Antwort > 32 KiB", got > 32768);

    if (argc > 4) {
        /* Geschlossener Port derselben Gegenstelle: connect blockierend scheitert, nichtblockierend über SO_ERROR. */
        struct addrinfo *dead = NULL;
        NEED(getaddrinfo(host, argv[4], &hints, &dead) == 0);
        struct addrinfo *d4 = dead;
        while (d4 && d4->ai_family != AF_INET) d4 = d4->ai_next;
        NEED(d4 != NULL);
        int b = socket(AF_INET, SOCK_STREAM, 0);
        NEED(b >= 0);
        errno = 0;
        int r = connect(b, d4->ai_addr, d4->ai_addrlen);
        SHOW("blockierendes connect verweigert", r == -1 && errno == ECONNREFUSED);
        close(b);
        err = 0;
        b = open_nonblock(d4, &err);
        NEED(b >= 0);
        SHOWI("SO_ERROR verweigert", err);
        close(b);
        freeaddrinfo(dead);
        /* Ein Name, den der Server nicht kennt: getaddrinfo scheitert (musl EAI_NONAME oder EAI_AGAIN). */
        struct addrinfo *none = NULL;
        g = getaddrinfo("unbekannt.zehos-test", port, &hints, &none);
        SHOW("unbekannter Name scheitert", g == EAI_NONAME || g == EAI_AGAIN || g == EAI_FAIL);
        if (none) freeaddrinfo(none);
    }
    freeaddrinfo(res);
    if (status_ok && body_ok && got > 32768) printf("inet-remote ok\n");
    return 0;
}
