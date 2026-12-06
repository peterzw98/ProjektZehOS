/*
 * Gastprobe N7-B b2 (Plan docs/superpowers/plans/2026-12-06-ladybird-n7-bestand-entwurf.md, Abschnitt b2):
 * Traegt SQLite einen Ladybird-Verlauf auf der ZehOS-Datenplatte?
 *
 * Bildet nach, was Ladybird am Pin 6fba5b78 mit dem Verlauf tut: LibDatabase oeffnet <dir>/History.db mit
 * journal_mode=WAL, synchronous=NORMAL, foreign_keys=ON (Libraries/LibDatabase/Database.cpp, Database.h:96-97),
 * HistoryStore legt die Tabelle History an und schreibt per Upsert (LibWebView/HistoryStore.cpp:150, :220), und der
 * Omnibox-Worker liest mit einer zweiten Verbindung derselben Datei (LibWebView/AutocompleteService.cpp:117).
 * Zwei Verbindungen in einem Prozess teilen sich in SQLite das -shm-Mapping und die Sperren (unixInodeInfo); deshalb liest
 * zusaetzlich ein fork-Kind mit eigener Verbindung mit: es sieht jeden Besuch nur, wenn WAL-Index (MAP_SHARED auf -shm) und
 * fcntl-Sperren auch zwischen Prozessen tragen.
 *
 * Aufruf (statisch gegen musl, mit der SQLite-Amalgamation):
 *   sqlprobe write <dir> <n>   n Besuche schreiben, zweite Verbindung und Leser im Kindprozess muessen jeden sehen, geordnet schliessen
 *   sqlprobe abort <dir> <n>   wie write, endet aber ohne sqlite3_close (wie ein mit F4 beendeter Browser)
 *   sqlprobe read  <dir> <n>   integrity_check, genau n Eintraege lesen, danach einen Besuch nachtragen
 * Jede Zeile beginnt mit "SQLPROBE"; die letzte ist "SQLPROBE <modus> ok ..." oder "SQLPROBE <modus> FAIL ...".
 */
#include "sqlite3.h"

#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>

static const char *mode = "?";

static void fail(const char *what, sqlite3 *db)
{
    printf("SQLPROBE %s FAIL %s: %s\n", mode, what, db ? sqlite3_errmsg(db) : strerror(errno));
    fflush(stdout);
    _exit(1);
}

static void exec(sqlite3 *db, const char *sql)
{
    char *message = NULL;
    if (sqlite3_exec(db, sql, NULL, NULL, &message) != SQLITE_OK) {
        printf("SQLPROBE %s FAIL exec \"%.60s\": %s\n", mode, sql, message ? message : "?");
        fflush(stdout);
        _exit(1);
    }
}

static long long query_int(sqlite3 *db, const char *sql)
{
    sqlite3_stmt *statement;
    if (sqlite3_prepare_v2(db, sql, -1, &statement, NULL) != SQLITE_OK)
        fail(sql, db);
    if (sqlite3_step(statement) != SQLITE_ROW)
        fail(sql, db);
    long long value = sqlite3_column_int64(statement, 0);
    sqlite3_finalize(statement);
    return value;
}

static void query_text(sqlite3 *db, const char *sql, char *out, size_t size)
{
    sqlite3_stmt *statement;
    if (sqlite3_prepare_v2(db, sql, -1, &statement, NULL) != SQLITE_OK)
        fail(sql, db);
    if (sqlite3_step(statement) != SQLITE_ROW)
        fail(sql, db);
    snprintf(out, size, "%s", (const char *)sqlite3_column_text(statement, 0));
    sqlite3_finalize(statement);
}

/* Wie Database::create: Verzeichnis anlegen, Datei oeffnen, Pragmas setzen und pruefen. */
static sqlite3 *open_database(const char *directory)
{
    if (mkdir(directory, 0755) != 0 && errno != EEXIST)
        fail("mkdir", NULL);
    char path[512];
    snprintf(path, sizeof path, "%s/History.db", directory);
    sqlite3 *db = NULL;
    if (sqlite3_open(path, &db) != SQLITE_OK)
        fail("sqlite3_open", db);
    char journal[32];
    query_text(db, "PRAGMA journal_mode=WAL;", journal, sizeof journal);
    if (strcmp(journal, "wal") != 0) {
        printf("SQLPROBE %s FAIL journal_mode=%s statt wal\n", mode, journal);
        fflush(stdout);
        _exit(1);
    }
    exec(db, "PRAGMA synchronous=NORMAL;");
    exec(db, "PRAGMA foreign_keys=ON;");
    sqlite3_busy_timeout(db, 1000);
    return db;
}

static void file_sizes(const char *directory)
{
    static const char *suffixes[] = { "", "-wal", "-shm" };
    printf("SQLPROBE %s dateien", mode);
    for (int i = 0; i < 3; i++) {
        char path[512];
        struct stat info;
        snprintf(path, sizeof path, "%s/History.db%s", directory, suffixes[i]);
        if (stat(path, &info) == 0)
            printf(" History.db%s=%lld", suffixes[i], (long long)info.st_size);
        else
            printf(" History.db%s=fehlt", suffixes[i]);
    }
    printf("\n");
}

static void visit(sqlite3 *db, const char *url, const char *title, long long time)
{
    /* Upsert wie HistoryStore (gekuerzt auf die Basistabelle): Besuchszahl hochzaehlen, Zeit setzen. */
    sqlite3_stmt *statement;
    const char *sql = "INSERT INTO History (url, title, visit_count, last_visited_time) VALUES (?, ?, 1, ?) "
                      "ON CONFLICT(url) DO UPDATE SET title = excluded.title, visit_count = History.visit_count + 1, "
                      "last_visited_time = excluded.last_visited_time;";
    if (sqlite3_prepare_v2(db, sql, -1, &statement, NULL) != SQLITE_OK)
        fail("prepare upsert", db);
    sqlite3_bind_text(statement, 1, url, -1, SQLITE_TRANSIENT);
    sqlite3_bind_text(statement, 2, title, -1, SQLITE_TRANSIENT);
    sqlite3_bind_int64(statement, 3, time);
    if (sqlite3_step(statement) != SQLITE_DONE)
        fail("upsert", db);
    sqlite3_finalize(statement);
}

/*
 * Leser im Kindprozess: oeffnet erst auf die erste Anfrage eine eigene Verbindung (keine SQLite-Verbindung ueber fork),
 * antwortet auf 'q' mit der Zeilenzahl, endet auf 'c' mit sqlite3_close, auf 'a' ohne (wie der Elternprozess bei abort).
 */
static void child_reader(const char *directory, int requests, int replies)
{
    sqlite3 *reader = NULL;
    char command;
    while (read(requests, &command, 1) == 1) {
        if (command == 'q') {
            if (!reader)
                reader = open_database(directory);
            long long seen = query_int(reader, "SELECT COUNT(*) FROM History;");
            if (write(replies, &seen, sizeof seen) != (ssize_t)sizeof seen)
                _exit(1);
        } else if (command == 'c') {
            if (reader && sqlite3_close(reader) != SQLITE_OK)
                fail("kind sqlite3_close", NULL);
            _exit(0);
        } else {
            _exit(0);
        }
    }
    _exit(1);
}

static long long ask_child(int requests, int replies)
{
    char command = 'q';
    long long seen = -1;
    if (write(requests, &command, 1) != 1 || read(replies, &seen, sizeof seen) != (ssize_t)sizeof seen)
        fail("kind antwortet nicht", NULL);
    return seen;
}

static void end_child(pid_t child, int requests, char command)
{
    int status = 0;
    if (write(requests, &command, 1) != 1 || waitpid(child, &status, 0) != child)
        fail("kind beenden", NULL);
    if (!WIFEXITED(status) || WEXITSTATUS(status) != 0) {
        printf("SQLPROBE %s FAIL kind status=%#x\n", mode, status);
        fflush(stdout);
        _exit(1);
    }
}

static int write_visits(const char *directory, int count, int close_cleanly)
{
    /* Kind vor der ersten Verbindung abspalten. */
    int to_child[2], from_child[2];
    if (pipe(to_child) != 0 || pipe(from_child) != 0)
        fail("pipe", NULL);
    fflush(stdout);
    pid_t child = fork();
    if (child < 0)
        fail("fork", NULL);
    if (child == 0) {
        close(to_child[1]);
        close(from_child[0]);
        child_reader(directory, to_child[0], from_child[1]);
    }
    close(to_child[0]);
    close(from_child[1]);
    sqlite3 *db = open_database(directory);
    exec(db, "CREATE TABLE IF NOT EXISTS History (url TEXT PRIMARY KEY, title TEXT NOT NULL, favicon TEXT, "
             "visit_count INTEGER NOT NULL, last_visited_time INTEGER NOT NULL);"
             "CREATE INDEX IF NOT EXISTS HistoryLastVisitedTimeIndex ON History(last_visited_time DESC);");
    /* Zweite Verbindung wie der Omnibox-Worker (selber Prozess, geteiltes -shm-Mapping). */
    sqlite3 *reader = open_database(directory);
    long long before = query_int(reader, "SELECT COUNT(*) FROM History;");
    long long child_before = ask_child(to_child[1], from_child[0]);
    if (child_before != before) {
        printf("SQLPROBE %s FAIL kind sieht %lld statt %lld\n", mode, child_before, before);
        fflush(stdout);
        _exit(1);
    }
    for (int i = 1; i <= count; i++) {
        char url[128], title[64];
        snprintf(url, sizeof url, "file:///usr/lib/ladybird/share/Lagom/ladybird/%s-seite-%d.html", mode, i);
        snprintf(title, sizeof title, "Seite %d (%s)", i, mode);
        visit(db, url, title, 1796500000000LL + i);
        long long seen = query_int(reader, "SELECT COUNT(*) FROM History;");
        long long child_seen = ask_child(to_child[1], from_child[0]);
        if (seen != before + i || child_seen != before + i) {
            printf("SQLPROBE %s FAIL leser sieht %lld, kind %lld statt %lld\n", mode, seen, child_seen, before + i);
            fflush(stdout);
            _exit(1);
        }
    }
    printf("SQLPROBE %s kind pid=%d sah jeden besuch\n", mode, (int)child);
    long long rows = query_int(db, "SELECT COUNT(*) FROM History;");
    file_sizes(directory);
    if (!close_cleanly) {
        /* Wie ein beendeter Browser: kein Checkpoint, WAL und SHM bleiben liegen (auch das Kind schliesst nicht). */
        end_child(child, to_child[1], 'a');
        printf("SQLPROBE %s ok rows=%lld ohne-close\n", mode, rows);
        fflush(stdout);
        _exit(0);
    }
    /* Kind zuerst schliessen: der Elternprozess haelt die Datenbank noch, also kein Checkpoint durch das Kind. */
    end_child(child, to_child[1], 'c');
    if (sqlite3_close(reader) != SQLITE_OK || sqlite3_close(db) != SQLITE_OK)
        fail("sqlite3_close", NULL);
    file_sizes(directory);
    printf("SQLPROBE %s ok rows=%lld\n", mode, rows);
    return 0;
}

static int read_visits(const char *directory, int expected)
{
    sqlite3 *db = open_database(directory);
    char integrity[64];
    query_text(db, "PRAGMA integrity_check;", integrity, sizeof integrity);
    if (strcmp(integrity, "ok") != 0) {
        printf("SQLPROBE %s FAIL integrity_check=%s\n", mode, integrity);
        fflush(stdout);
        _exit(1);
    }
    sqlite3_stmt *statement;
    if (sqlite3_prepare_v2(db, "SELECT url, visit_count FROM History ORDER BY last_visited_time DESC;", -1, &statement, NULL) != SQLITE_OK)
        fail("select", db);
    int rows = 0;
    while (sqlite3_step(statement) == SQLITE_ROW) {
        rows++;
        printf("SQLPROBE %s eintrag %s visits=%d\n", mode, (const char *)sqlite3_column_text(statement, 0), sqlite3_column_int(statement, 1));
    }
    sqlite3_finalize(statement);
    if (rows != expected) {
        printf("SQLPROBE %s FAIL rows=%d statt %d\n", mode, rows, expected);
        fflush(stdout);
        _exit(1);
    }
    /* Nach dem Neustart weiter schreiben: der erste Eintrag bekommt einen zweiten Besuch. */
    exec(db, "UPDATE History SET visit_count = visit_count + 1 WHERE rowid = (SELECT MIN(rowid) FROM History);");
    if (sqlite3_close(db) != SQLITE_OK)
        fail("sqlite3_close", NULL);
    file_sizes(directory);
    printf("SQLPROBE %s ok rows=%d integrity=ok\n", mode, rows);
    return 0;
}

int main(int argc, char **argv)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
    if (argc != 4) {
        printf("SQLPROBE ? FAIL Aufruf: sqlprobe write|abort|read <dir> <n>\n");
        return 2;
    }
    mode = argv[1];
    int count = atoi(argv[3]);
    printf("SQLPROBE %s start sqlite=%s dir=%s\n", mode, sqlite3_libversion(), argv[2]);
    if (strcmp(mode, "write") == 0)
        return write_visits(argv[2], count, 1);
    if (strcmp(mode, "abort") == 0)
        return write_visits(argv[2], count, 0);
    if (strcmp(mode, "read") == 0)
        return read_visits(argv[2], count);
    printf("SQLPROBE %s FAIL unbekannter Modus\n", mode);
    return 2;
}
