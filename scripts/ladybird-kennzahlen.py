#!/usr/bin/env python3
"""Wertet die N6-H2-Kennzahlen aus: PSS-Summe, Startzeit, Dauerlauf und memory-mib.

Das Skript misst nichts selbst. Es rechnet Rohwerte aus Gastläufen (smaps_rollup-Texte je Prozess, Sekunden)
in die Zahlen des Berichts um, damit die Rechnung (Spitze plus 50 Prozent) nicht von Hand geschieht.
"""

import argparse
import math
import re
import statistics
import sys

PSS_ZEILE = re.compile(r"^Pss:\s+(\d+)\s+kB\s*$", re.MULTILINE)
RESERVE = 1.5


def pss_kib(rollup: str) -> int:
    """Pss-Zeile eines smaps_rollup-Textes in KiB; fehlt sie, ist das Format falsch."""
    treffer = PSS_ZEILE.search(rollup)
    if treffer is None:
        raise ValueError("Keine Pss-Zeile im smaps_rollup-Text")
    return int(treffer[1])


def pss_summe_mib(rollups: list[str]) -> float:
    """PSS aller Prozesse eines Moments; geteilte Frames sind schon anteilig, die Summe zählt sie einmal."""
    if not rollups:
        raise ValueError("Keine Prozesse")
    return sum(pss_kib(text) for text in rollups) / 1024


def streuung(werte: list[float]) -> dict[str, float]:
    if not werte:
        raise ValueError("Keine Werte")
    rang = sorted(werte)
    p95 = rang[min(len(rang) - 1, math.ceil(0.95 * len(rang)) - 1)]
    return {"n": len(rang), "min": rang[0], "median": statistics.median(rang), "p95": p95, "max": rang[-1],
            "stabw": statistics.stdev(rang) if len(rang) > 1 else 0.0}


def memory_mib(spitzen_mib: list[float]) -> int:
    """memory-mib des Pakets: größte gemessene Spitze plus 50 Prozent, aufgerundet."""
    if not spitzen_mib:
        raise ValueError("Keine Spitzen")
    return math.ceil(max(spitzen_mib) * RESERVE)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--startzeiten", type=float, nargs="*", default=[], help="Sekunden Menüklick bis erstes Bild")
    parser.add_argument("--spitzen", type=float, nargs="*", default=[], help="PSS-Summen in MiB je Lauf")
    args = parser.parse_args()
    if args.startzeiten:
        print("Startzeit s:", streuung(args.startzeiten))
    if args.spitzen:
        print("PSS-Summe MiB:", streuung(args.spitzen), "memory-mib:", memory_mib(args.spitzen))
    return 0


if __name__ == "__main__":
    sys.exit(main())
