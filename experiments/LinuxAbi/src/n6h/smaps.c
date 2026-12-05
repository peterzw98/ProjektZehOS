/* N6-H1 /proc/<pid>/smaps_rollup: PSS teilt geteilte Frames durch ihre Abbildungen. Die Eltern beschreiben eine memfd mit 8 Seiten
 * (MAP_SHARED), das Kind erbt die Abbildung per fork und beschreibt 4 Seiten. Verglichen werden nur Werte, die allein von der memfd abhängen
 * (Pss_Shmem), und die Form der Datei; Rss und Pss insgesamt hängen von Programm und libc ab (Linux teilt nach fork auch private
 * Seiten per COW, ZehOS kopiert sie). Das Kind gibt nichts aus und meldet sich über Pipes und Exitcode. */
#define _GNU_SOURCE
#include "../s3/util.h"
#include <fcntl.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/wait.h>

#define PAGE 4096
#define PAGES 8

static char buf[8192];

static long rollup(const char *path)
{
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return -errno;
    ssize_t n = 0, r;
    while ((r = read(fd, buf + n, sizeof buf - 1 - n)) > 0) n += r;
    int e = errno;
    close(fd);
    buf[n] = 0;
    return r < 0 ? -e : n;
}

/* Wert einer Zeile "Name:   <zahl> kB"; -1, wenn sie fehlt. */
static long kb(const char *name)
{
    size_t len = strlen(name);
    for (char *line = buf; line && *line; line = strchr(line, '\n') ? strchr(line, '\n') + 1 : NULL) {
        if (strncmp(line, name, len) == 0 && line[len] == ':') return strtol(line + len + 1, NULL, 10);
    }
    return -1;
}

static int lines(void)
{
    int n = 0;
    for (char *c = buf; *c; c++) n += *c == '\n';
    return n;
}

int main(void)
{
    INIT();
    int mfd = memfd_create("n6h", 0);
    NEED(mfd >= 0);
    NEED(ftruncate(mfd, PAGES * PAGE) == 0);
    volatile char *m = mmap(NULL, PAGES * PAGE, PROT_READ | PROT_WRITE, MAP_SHARED, mfd, 0);
    NEED(m != MAP_FAILED);
    for (int i = 0; i < PAGES; i++) m[i * PAGE] = (char)(i + 1);

    NEED(rollup("/proc/self/smaps_rollup") > 0);
    SHOW("Kopf [rollup]", strstr(buf, " [rollup]\n") != NULL && strchr(buf, '\n') - buf > 73);
    SHOWI("Zeilen", lines());
    SHOWI("Pss_Shmem allein", kb("Pss_Shmem"));
    SHOW("Pss <= Rss", kb("Pss") <= kb("Rss") && kb("Pss") > 0);
    SHOW("Locked 0", kb("Locked") == 0);

    int up[2], down[2];
    NEED(pipe(up) == 0 && pipe(down) == 0);
    pid_t kid = fork();
    NEED(kid >= 0);
    if (kid == 0) {
        char c;
        int sum = 0;
        /* Schreiben statt Lesen: Ein Lesefehler bildet unter Linux per fault-around auch die Nachbarseiten aus dem Seitencache ab
         * (alle 8 Seiten zählten dann doppelt), ein Schreibfehler auf MAP_SHARED nur die eine Seite. */
        for (int i = 0; i < PAGES / 2; i++) m[i * PAGE + 1] = 9;
        for (int i = 0; i < PAGES / 2; i++) sum += m[i * PAGE];
        CNEED(sum == 1 + 2 + 3 + 4);
        CNEED(write(up[1], "a", 1) == 1);
        CNEED(read(down[0], &c, 1) == 1);
        CNEED(munmap((void *)m, PAGES * PAGE) == 0);
        CNEED(write(up[1], "b", 1) == 1);
        CNEED(read(down[0], &c, 1) == 1);
        _exit(5);
    }

    char c, path[64];
    snprintf(path, sizeof path, "/proc/%d/smaps_rollup", (int)kid);
    NEED(read(up[0], &c, 1) == 1);
    NEED(rollup("/proc/self/smaps_rollup") > 0);
    SHOWI("Pss_Shmem Eltern geteilt", kb("Pss_Shmem"));
    SHOW("Eltern Pss < Rss", kb("Pss") < kb("Rss"));
    NEED(rollup(path) > 0);
    SHOWI("Pss_Shmem Kind", kb("Pss_Shmem"));
    SHOWI("Zeilen Kind", lines());

    NEED(write(down[1], "c", 1) == 1);
    NEED(read(up[0], &c, 1) == 1);
    NEED(rollup("/proc/self/smaps_rollup") > 0);
    SHOWI("Pss_Shmem nach munmap im Kind", kb("Pss_Shmem"));
    NEED(rollup(path) > 0);
    SHOWI("Pss_Shmem Kind nach munmap", kb("Pss_Shmem"));

    NEED(write(down[1], "d", 1) == 1);
    siginfo_t si;
    NEED(waitid(P_PID, (id_t)kid, &si, WEXITED | WNOWAIT) == 0);
    SHOWI("Zombie errno", -rollup(path));
    int ws = 0;
    SHOW("Kind Ende 5", waitpid(kid, &ws, 0) == kid && WIFEXITED(ws) && WEXITSTATUS(ws) == 5);
    return 0;
}
