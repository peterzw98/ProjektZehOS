/* N7-home: dauerhaftes ~/.<paket> und ~/Downloads eines Paketlaufs mit capability=files (angemeldetes Konto, /data).
 * Aufruf: home_roundtrip <profilordner>, etwa ".homer" für das Paket "homer".
 * Ohne Home (HOME=/, Paket ohne die Fähigkeit oder kein Konto): Ausgabe "home aus\n", Exit 0.
 * Mit Home: Zähler in $HOME/<profil>/zaehler wie Ladybirds Lesezeichen (B5) unter einer mkdir-Sperre über Temp-Datei und rename
 * ersetzt; Lauf n liest n-1. Dazu $HOME/Downloads/lauf<n>.txt. $HOME/notiz liegt im Arbeitsspeicher und darf aus dem vorigen
 * Lauf nicht mehr da sein. Grenzen: rename über zwei Einhängungen -EXDEV, Einhängepunkt -EBUSY, XDG-Daten nicht im Home.
 * Ausgabe ein einziger write(): "home ok lauf <n>\n". Selbstprüfend: Exit 2 bei einem Fehler (NEED druckt die Zeile). */
#include "util.h"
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

int main(int argc, char **argv)
{
    INIT();
    NEED(argc == 2 && argv[1][0] == '.' && strchr(argv[1], '/') == NULL);
    const char *home = getenv("HOME");
    NEED(home != NULL);
    struct stat st;
    if (strcmp(home, "/") == 0)
    {
        /* Ohne Home gibt es auch kein /home in der Wurzel. */
        NEED(stat("/home", &st) != 0 && errno == ENOENT);
        NEED(write(1, "home aus\n", 9) == 9);
        return 0;
    }

    NEED(strncmp(home, "/home/", 6) == 0);
    const char *data = getenv("XDG_DATA_HOME"), *config = getenv("XDG_CONFIG_HOME");
    NEED(data != NULL && strcmp(data, "/.local/share") == 0);
    NEED(config != NULL && strcmp(config, "/.config") == 0);

    char profile[256], lock[300], counter[300], temp[300], note[300], downloads[256], path[300];
    snprintf(profile, sizeof profile, "%s/%s", home, argv[1]);
    snprintf(lock, sizeof lock, "%s/zaehler.lock", profile);
    snprintf(counter, sizeof counter, "%s/zaehler", profile);
    snprintf(temp, sizeof temp, "%s/zaehler.tmp", profile);
    snprintf(note, sizeof note, "%s/notiz", home);
    snprintf(downloads, sizeof downloads, "%s/Downloads", home);
    NEED(stat(profile, &st) == 0 && S_ISDIR(st.st_mode));
    NEED(stat(downloads, &st) == 0 && S_ISDIR(st.st_mode));

    /* Der Rest des Homes ist flüchtig: die Notiz des vorigen Laufs ist weg. */
    NEED(stat(note, &st) != 0 && errno == ENOENT);
    NEED(spit(note, "fluechtig") == 0);

    /* Wie B5: Sperre per mkdir, Temp schreiben, rename über das Original, Sperre weg. */
    NEED(mkdir(lock, 0755) == 0);
    NEED(mkdir(lock, 0755) != 0 && errno == EEXIST);
    char buf[64];
    int lauf = 1;
    int n = slurp(counter, buf, sizeof buf);
    if (n > 0) lauf = atoi(buf) + 1;
    snprintf(buf, sizeof buf, "%d", lauf);
    NEED(spit(temp, buf) == 0);
    NEED(rename(temp, counter) == 0);
    NEED(rmdir(lock) == 0);
    char back[64];
    NEED(slurp(counter, back, sizeof back) == (int)strlen(buf) && strcmp(back, buf) == 0);

    /* Ein "Download" je Lauf. */
    snprintf(path, sizeof path, "%s/lauf%d.txt", downloads, lauf);
    NEED(spit(path, buf) == 0);

    /* Grenzen der Einhängung. */
    NEED(rename(counter, path) != 0 && errno == EXDEV);
    NEED(rename(note, path) != 0 && errno == EXDEV);
    NEED(rename(downloads, "/tmp/d") != 0 && errno == EBUSY);
    /* Nicht leer: LinuxFileSystem prüft das vor dem Speicher (ENOTEMPTY); leer wäre es EBUSY. Entfernt wird nie. */
    NEED(rmdir(profile) != 0 && (errno == ENOTEMPTY || errno == EBUSY));
    NEED(rename(home, "/tmp/h") != 0 && errno == EBUSY);

    char out[64];
    int len = snprintf(out, sizeof out, "home ok lauf %d\n", lauf);
    NEED(write(1, out, len) == len);
    return 0;
}
