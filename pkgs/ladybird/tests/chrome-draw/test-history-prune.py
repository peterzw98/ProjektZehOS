"""Fuehrt das Aufraeum-SQL aus ChromeHistoryRules.h (ui-zehos-14) gegen eine SQLite-Datei mit dem Schema von
LibWebView/HistoryStore.cpp (Pin 6fba5b78, Version 4) aus: 11 000 Eintraege, 500 davon aelter als 90 Tage -> 10 000 bleiben,
keiner aelter als 90 Tage. Aufruf: test-history-prune.py <test-history-binary>"""
import os
import sqlite3
import subprocess
import sys
import tempfile

DAY_MS = 24 * 60 * 60 * 1000
NOW = 1_800_000_000_000

SCHEMA = """
CREATE TABLE History (url TEXT PRIMARY KEY, title TEXT NOT NULL, visit_count INTEGER NOT NULL, last_visited_time INTEGER NOT NULL,
  direct_visit_count INTEGER NOT NULL DEFAULT 0, last_qualifying_visit_time INTEGER NOT NULL DEFAULT 0,
  last_direct_visit_time INTEGER NOT NULL DEFAULT 0, decayed_visit_score REAL NOT NULL DEFAULT 0,
  decayed_direct_score REAL NOT NULL DEFAULT 0, score_updated_at INTEGER NOT NULL DEFAULT 0, favicon_hash TEXT);
CREATE INDEX HistoryLastVisitedTimeIndex ON History(last_visited_time DESC);
CREATE TABLE OmniboxEngagements (normalized_input TEXT NOT NULL, destination_kind INTEGER NOT NULL, destination_key TEXT NOT NULL,
  destination TEXT NOT NULL, explicit_use_count INTEGER NOT NULL, default_use_count INTEGER NOT NULL, last_used_time INTEGER NOT NULL,
  PRIMARY KEY (normalized_input, destination_kind, destination_key));
"""


def main():
    sql = subprocess.run([sys.argv[1], "--sql", str(NOW)], check=True, capture_output=True, text=True).stdout
    with tempfile.TemporaryDirectory() as tmp:
        path = os.path.join(tmp, "History.db")
        db = sqlite3.connect(path)
        db.executescript(SCHEMA)
        # 10 500 frische Eintraege (1 min Abstand), 500 alte (91..100 Tage), dazu Engagements gleicher Verteilung.
        rows = [(f"https://neu{i}.test/", f"Neu {i}", 1, NOW - i * 60_000) for i in range(10_500)]
        rows += [(f"https://alt{i}.test/", f"Alt {i}", 1, NOW - (91 * DAY_MS) - i * 60_000) for i in range(500)]
        db.executemany("INSERT INTO History (url, title, visit_count, last_visited_time) VALUES (?, ?, ?, ?)", rows)
        db.executemany("INSERT INTO OmniboxEngagements VALUES (?, 0, ?, ?, 1, 0, ?)", [(u, u, u, t) for u, _, _, t in rows])
        db.commit()
        # Wie Database::transaction: alles in einer Transaktion.
        db.executescript("BEGIN IMMEDIATE;" + sql + "COMMIT;")
        db.commit()
        failures = []

        def check(cond, text):
            if not cond:
                failures.append(text)

        count = db.execute("SELECT COUNT(*) FROM History").fetchone()[0]
        oldest = db.execute("SELECT MIN(last_visited_time) FROM History").fetchone()[0]
        check(count == 10_000, f"History: {count} statt 10000")
        check(oldest >= NOW - 90 * DAY_MS, "History: Eintrag aelter als 90 Tage")
        check(db.execute("SELECT COUNT(*) FROM History WHERE url LIKE 'https://alt%'").fetchone()[0] == 0, "alte Eintraege uebrig")
        # Die neuesten bleiben: neu0 .. neu9999, neu10000.. fallen weg.
        check(db.execute("SELECT COUNT(*) FROM History WHERE url = 'https://neu0.test/'").fetchone()[0] == 1, "neuester fehlt")
        check(db.execute("SELECT COUNT(*) FROM History WHERE url = 'https://neu10000.test/'").fetchone()[0] == 0, "Ueberzaehliger da")
        engagements = db.execute("SELECT COUNT(*) FROM OmniboxEngagements").fetchone()[0]
        check(engagements == 10_000, f"OmniboxEngagements: {engagements} statt 10000")
        check(db.execute("PRAGMA integrity_check").fetchone()[0] == "ok", "integrity_check")
        # Zweiter Lauf aendert nichts.
        db.executescript("BEGIN IMMEDIATE;" + sql + "COMMIT;")
        check(db.execute("SELECT COUNT(*) FROM History").fetchone()[0] == 10_000, "zweiter Lauf aendert")
        db.close()
    if failures:
        print("test-history-prune: " + "; ".join(failures), file=sys.stderr)
        return 1
    print("test-history-prune: ok")
    return 0


sys.exit(main())
