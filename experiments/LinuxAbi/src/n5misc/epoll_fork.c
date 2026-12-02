/* N5-J F8: Ein epoll-Eintrag gehoert an die offene Datei, nicht an die Dateitabelle des Aufrufers. Nach fork schliesst das Kind
 * seine Nummer der Pipe und ruft epoll_wait; die Eltern muessen den Eintrag trotzdem behalten (Linux: er lebt, bis die letzte Nummer
 * irgendeines Prozesses fiel). */
#define _GNU_SOURCE
#include "../s3/util.h"
#include <fcntl.h>
#include <string.h>
#include <sys/epoll.h>
#include <sys/wait.h>

int main(void)
{
    INIT();
    int p[2];
    NEED(pipe2(p, O_NONBLOCK) == 0);
    int ep = epoll_create1(0);
    NEED(ep >= 0);
    struct epoll_event ev = { .events = EPOLLIN, .data.u64 = 77 };
    NEED(epoll_ctl(ep, EPOLL_CTL_ADD, p[0], &ev) == 0);
    pid_t pid = fork();
    NEED(pid >= 0);
    if (pid == 0) {
        struct epoll_event out;
        close(p[0]);
        int n = epoll_wait(ep, &out, 1, 0); /* nichts bereit; darf den Eintrag der Eltern nicht verwerfen */
        _exit(n == 0 ? 0 : 3);
    }
    int st = 0;
    NEED(waitpid(pid, &st, 0) == pid);
    SHOWI("child exit", WIFEXITED(st) ? WEXITSTATUS(st) : -1);
    NEED(write(p[1], "x", 1) == 1);
    struct epoll_event out = {0};
    int n = epoll_wait(ep, &out, 1, 1000);
    SHOWI("parent epoll_wait after child close", n);
    SHOWI("parent data", n == 1 ? (long long)out.data.u64 : -1);
    return 0;
}
