// Hosttest fuer ChromeHistoryRules.h (ui-zehos-14-verlauf.patch): Seitengroesse, Groessengrenze, Schreibbudget, Aufraeum-SQL.
// Aufruf ohne Argument: Pruefungen. Mit "--sql <jetzt_ms>": gibt das Aufraeum-SQL aus (test-history-prune.py fuehrt es gegen SQLite aus).
#include "ChromeHistoryRules.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>

using namespace ZehOS;

static int failures = 0;
#define CHECK(cond)                                                              \
    do {                                                                         \
        if (!(cond)) {                                                           \
            std::fprintf(stderr, "FEHLER %s:%d: %s\n", __FILE__, __LINE__, #cond); \
            ++failures;                                                          \
        }                                                                        \
    } while (0)

int main(int argc, char** argv)
{
    if (argc == 3 && std::strcmp(argv[1], "--sql") == 0) {
        std::fputs(HistoryRules::prune_sql(std::strtoll(argv[2], nullptr, 10)).c_str(), stdout);
        return 0;
    }
    using namespace HistoryRules;
    // Seitengroesse wie UI/Qt/HistoryPage.cpp: ohne Angabe 50, hoechstens 100.
    CHECK(page_limit(false, 0) == 50);
    CHECK(page_limit(true, 7) == 7);
    CHECK(page_limit(true, 100) == 100);
    CHECK(page_limit(true, 101) == 100);
    CHECK(page_limit(true, static_cast<size_t>(-1)) == 100);

    // Groessengrenze: Summe aus History.db und -wal, ohne Ueberlauf.
    CHECK(!too_large(0, 0));
    CHECK(!too_large(max_database_bytes, 0));
    CHECK(!too_large(max_database_bytes - 10, 10));
    CHECK(too_large(max_database_bytes - 10, 11));
    CHECK(too_large(max_database_bytes + 1, 0));
    CHECK(too_large(0, max_database_bytes + 1));
    CHECK(too_large(UINT64_MAX, UINT64_MAX));
    CHECK(too_large(1, UINT64_MAX));

    // Schreibbudget: bleibt nach dem ersten Ueberschreiten erschoepft, auch fuer kleine Schreibzugriffe.
    WriteBudget budget;
    CHECK(budget.take(session_write_budget - 5));
    CHECK(budget.take(5));
    CHECK(!budget.exhausted());
    CHECK(!budget.take(1));
    CHECK(budget.exhausted());
    CHECK(!budget.take(0));
    WriteBudget huge;
    CHECK(!huge.take(SIZE_MAX));
    CHECK(huge.exhausted());

    CHECK(prune_cutoff_ms(100 * day_ms) == 10 * day_ms);
    auto sql = prune_sql(1000);
    CHECK(sql.find("LIMIT 10000") != std::string::npos);
    CHECK(sql.find("< -7775999000") != std::string::npos);  // 1000 - 90 Tage in ms
    CHECK(sql.find("BEGIN") == std::string::npos);          // Transaktion kommt von Database::transaction

    if (failures) {
        std::fprintf(stderr, "test-history: %d Fehler\n", failures);
        return 1;
    }
    std::puts("test-history: ok");
    return 0;
}
