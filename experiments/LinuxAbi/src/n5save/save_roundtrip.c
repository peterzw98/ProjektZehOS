/* N5-B: App-Speicher /save eines nativen Programms (Paket mit capability=storage, angemeldetes Konto, /data).
 * Der Stand liegt in /save/zaehler und überlebt Läufe (derselbe Ordner wie bei Wasm): Lauf n liest n-1 und schreibt n.
 * Geprüft wird: Anlegen, atomares Ersetzen über Temp-Datei und rename, Lesen, Ordner, Entfernen, Grenzen
 * (zu große Datei -EFBIG, /save nicht umbenennbar -EBUSY, Symlink -EPERM, Ausbruch über .. nicht möglich).
 * Die Eintragsquote (-EDQUOT) prüfen die Hosttests: Jedes Anlegen zählt den Ordner neu, 1024 Dateien dauern im Gast zu lang.
 * Ausgabe ein einziger write(): "save ok lauf <n>\n". Selbstprüfend: Exit 2 bei einem Fehler (NEED druckt die Zeile). */
#include "util.h"
#include <dirent.h>
#include <fcntl.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static int slurp(const char *path, char *buf, size_t size)
{
    int fd = open(path, O_RDONLY);
    if (fd < 0) return -1;
    ssize_t n = read(fd, buf, size - 1);
    close(fd);
    if (n < 0) return -1;
    buf[n] = 0;
    return (int)n;
}

static int spit(const char *path, const char *text)
{
    int fd = open(path, O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (fd < 0) return -1;
    size_t n = strlen(text);
    int ok = write(fd, text, n) == (ssize_t)n && close(fd) == 0;
    return ok ? 0 : -1;
}

int main(void)
{
    INIT();
    struct stat st;
    NEED(stat("/save", &st) == 0 && S_ISDIR(st.st_mode));

    /* Zähler aus dem vorigen Lauf lesen, mit Temp-Datei und rename atomar ersetzen. */
    char buf[64];
    int lauf = 1;
    int n = slurp("/save/zaehler", buf, sizeof buf);
    if (n > 0) lauf = atoi(buf) + 1;
    snprintf(buf, sizeof buf, "%d", lauf);
    NEED(spit("/save/zaehler.tmp", buf) == 0);
    NEED(rename("/save/zaehler.tmp", "/save/zaehler") == 0);
    char back[64];
    NEED(slurp("/save/zaehler", back, sizeof back) == (int)strlen(buf) && strcmp(back, buf) == 0);
    NEED(stat("/save/zaehler.tmp", &st) != 0 && errno == ENOENT);

    /* Ordner, Datei darin, Liste, Entfernen. */
    NEED(mkdir("/save/sub", 0755) == 0 || errno == EEXIST);
    NEED(spit("/save/sub/a", "eins") == 0);
    DIR *d = opendir("/save/sub");
    NEED(d != NULL);
    int seen = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL) if (strcmp(e->d_name, "a") == 0) seen = 1;
    closedir(d);
    NEED(seen);
    NEED(rmdir("/save/sub") != 0 && errno == ENOTEMPTY);
    NEED(unlink("/save/sub/a") == 0 && rmdir("/save/sub") == 0);

    /* Grenzen und Verbote. */
    NEED(symlink("x", "/save/l") != 0 && errno == EPERM);
    NEED(rename("/save", "/save2") != 0 && errno == EBUSY);
    /* /save/.. ist die Wurzel (seit N5-A mit /etc im Arbeitsspeicher); ein Verzeichnis, das es dort nicht gibt, scheitert. */
    NEED(open("/save/../nodir/x", O_WRONLY | O_CREAT, 0644) < 0);
    int fd = open("/save/gross", O_WRONLY | O_CREAT | O_TRUNC, 0644);
    NEED(fd >= 0);
    NEED(lseek(fd, 17 * 1024 * 1024, SEEK_SET) >= 0 || errno == EFBIG);
    char eins = 1;
    NEED(write(fd, &eins, 1) < 0 && errno == EFBIG);
    close(fd);
    NEED(unlink("/save/gross") == 0);

    char out[64];
    int len = snprintf(out, sizeof out, "save ok lauf %d\n", lauf);
    NEED(write(1, out, len) == len);
    return 0;
}
