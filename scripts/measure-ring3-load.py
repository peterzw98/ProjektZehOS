#!/usr/bin/env python3
"""Ladybird N1-A (#733): vergleicht rechengebundene Lasten zweier ISOs, ohne und mit den Ring-3-Patches von Cosmos.

Beide ISOs brauchen -p:ZehOSLoadProbe=true (CosmosLoadProbe.cs) und unterscheiden sich nur im Cosmos-Pin. Je Paar startet
jede Seite einmal, die Reihenfolge wechselt von Paar zu Paar (AB, BA, AB, ...). Je Start zaehlt je Last der Median der
Wiederholungen im Gast; je Seite werden Median, Minimum und Maximum ueber die Starts genannt. Verlust = 1 - Zeit(ohne) /
Zeit(mit), also Durchsatzverlust. Vor jedem Start muss der Rechner ruhig sein (kein anderes QEMU, CPU-Last unter --busy),
sonst bricht das Skript ab. Den Lock gegen parallele Laeufe haelt der Aufrufer (flock).

--results sammelt die Starts in einer JSON-Datei; lange Reihen lassen sich so ueber mehrere Aufrufe verteilen
(--first-pair). --summary wertet nur diese Datei aus. "irq" ist eine Diagnose (Kosten je Software-Interrupt), keine
Rechenlast; die 5-%-Zeile am Ende wertet nur die Rechenlasten. Ob "irq" unter die Rueckfallbedingung des A7-Urteils
faellt, entscheidet das Skript nicht.
"""

import argparse
import importlib.util
import json
import os
from pathlib import Path
import re
import statistics
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("user_probe", ROOT / "scripts/test-user-mode-probe.py")
probe = importlib.util.module_from_spec(spec)
spec.loader.exec_module(probe)

RESULT = re.compile(r"LOAD_PROBE result (\w+) repeat=(\d+) ticks=(\d+) check=0x([0-9A-F]+)(?=\s|$)")
FINISHED = re.compile(r"LOAD_PROBE (?:done|FAIL[^\r\n]*)[\r\n]")
DONE = re.compile(r"LOAD_PROBE done(?=\s|$)")
INFO = re.compile(r"LOAD_PROBE info cpus=(\d+) tsc_hz=(\d+)")
DIAGNOSTIC = ("irq",)
SIDES = ("base", "patched")
LIMIT = 5.0


def parse_args(argv=None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--base", type=Path, help="ISO ohne Ring-3-Patches")
    parser.add_argument("--patched", type=Path, help="ISO mit Ring-3-Patches")
    parser.add_argument("--accel", choices=["kvm", "tcg"], default="kvm")
    parser.add_argument("--smp", type=int, default=1)
    parser.add_argument("--pairs", type=int, default=5)
    parser.add_argument("--first-pair", type=int, default=1, help="Nummer des ersten Paars; bestimmt die Reihenfolge")
    parser.add_argument("--results", type=Path, required=True)
    parser.add_argument("--busy", type=float, default=10.0, help="hoechste CPU-Last in Prozent vor einem Start")
    parser.add_argument("--timeout", type=float, default=420)
    parser.add_argument("--summary", action="store_true", help="nur --results auswerten")
    args = parser.parse_args(argv)
    if not args.summary and (not args.base or not args.patched):
        parser.error("--base und --patched fehlen")
    if args.smp < 1 or args.pairs < 1 or args.first_pair < 1:
        parser.error("--smp, --pairs und --first-pair muessen positiv sein")
    return args


def order(pair: int) -> tuple[str, str]:
    return SIDES if pair % 2 else (SIDES[1], SIDES[0])


def parse_log(log: str) -> dict[str, dict]:
    """Je Last die Ticks aller Wiederholungen und die Pruefwerte; ValueError, wenn der Lauf nicht vollstaendig ist."""
    if not DONE.search(log):
        raise ValueError("Schlusszeile 'LOAD_PROBE done' fehlt")
    loads: dict[str, dict] = {}
    for name, _, ticks, check in RESULT.findall(log):
        entry = loads.setdefault(name, {"ticks": [], "checks": []})
        entry["ticks"].append(int(ticks))
        entry["checks"].append(check)
    if not loads:
        raise ValueError("keine Ergebniszeile")
    counts = {len(entry["ticks"]) for entry in loads.values()}
    if len(counts) != 1:
        raise ValueError("unterschiedlich viele Wiederholungen je Last")
    return loads


def cpu_times() -> tuple[int, int]:
    values = [int(value) for value in Path("/proc/stat").read_text().splitlines()[0].split()[1:9]]
    return sum(values), values[3] + values[4]  # gesamt, idle + iowait


def host_busy(seconds: float = 3.0) -> float:
    total, idle = cpu_times()
    time.sleep(seconds)
    total2, idle2 = cpu_times()
    return 100.0 * (1 - (idle2 - idle) / max(1, total2 - total))


def other_guests() -> list[str]:
    found = subprocess.run(["pgrep", "-a", "-f", "^[^ ]*(qemu-system|ilc )"], capture_output=True, text=True)
    return found.stdout.splitlines()


def require_quiet(limit: float) -> float:
    others = other_guests()
    if others:
        raise RuntimeError("anderes QEMU oder ilc laeuft: " + others[0])
    for _ in range(10):
        busy = host_busy()
        if busy <= limit:
            return busy
    raise RuntimeError(f"Rechner nicht ruhig: CPU-Last {busy:.1f} % ueber {limit:g} %")


def boot(args: argparse.Namespace, iso: Path) -> dict:
    work = ROOT / ".tools/load-probe" / uuid.uuid4().hex[:12]
    serial = work / "serial.log"
    vm = None
    busy = require_quiet(args.busy)
    try:
        helper = probe.tools()
        (work / "seed").mkdir(parents=True)
        helper.create_disk(work / "seed", work / "data.qcow2")
        with probe.own_session(args.smp):
            vm = helper.start_qemu(iso.resolve(), work / "data.qcow2", work, helper.free_port(), args.accel, None)

        def text() -> str:
            return serial.read_text(encoding="utf-8", errors="replace") if serial.exists() else ""

        deadline = time.monotonic() + args.timeout
        while not FINISHED.search(text()):
            if vm.poll() is not None or time.monotonic() >= deadline:
                raise RuntimeError(f"keine Schlusszeile ({work})")
            time.sleep(2)  # selten lesen: jede Abfrage nimmt dem Gast Rechenzeit
        # Zwischen zwei Messungen darf kein fremdes QEMU dazugekommen sein.
        strangers = [line for line in other_guests() if line.split()[0] != str(vm.pid)]
        if strangers:
            raise RuntimeError("waehrend des Laufs lief ein anderes QEMU oder ilc: " + strangers[0])
        log = text()
        info = INFO.search(log)
        if not info or int(info[1]) != args.smp:
            raise RuntimeError(f"CPU-Zahl im Gast passt nicht ({work})")
        return {"loads": parse_log(log), "tsc_hz": int(info[2]), "busy_before": round(busy, 1), "work": str(work)}
    finally:
        if vm is not None:
            probe.terminate(vm)


def summarize(runs: list[dict]) -> tuple[list[str], bool]:
    """Tabelle je Beschleuniger, CPU-Zahl und Last; der zweite Wert ist falsch, wenn eine Rechenlast mehr als LIMIT verliert."""
    lines = ["| Beschleuniger | CPUs | Last | Starts ohne/mit | ohne: Median s (min–max) | mit: Median s (min–max) | Verlust |",
             "| --- | --- | --- | --- | --- | --- | --- |"]
    holds = True
    # Zeiten verschiedener Beschleuniger sind nicht vergleichbar und duerfen keinen gemeinsamen Median bilden.
    for accel, smp in sorted({(run["accel"], run["smp"]) for run in runs}):
        selected = [run for run in runs if (run["accel"], run["smp"]) == (accel, smp)]
        names = list(selected[0]["loads"])
        for name in names:
            seconds = {side: [statistics.median(run["loads"][name]["ticks"]) / run["tsc_hz"]
                              for run in selected if run["side"] == side] for side in SIDES}
            if not all(seconds.values()):
                continue
            medians = {side: statistics.median(values) for side, values in seconds.items()}
            loss = 100.0 * (1 - medians["base"] / medians["patched"])
            if name not in DIAGNOSTIC and loss > LIMIT:
                holds = False
            cells = [f"{medians[side]:.3f} ({min(seconds[side]):.3f}–{max(seconds[side]):.3f})" for side in SIDES]
            label = name + (" (Diagnose)" if name in DIAGNOSTIC else "")
            lines.append(f"| {accel} | {smp} | {label} | {len(seconds['base'])}/{len(seconds['patched'])} | {cells[0]} | {cells[1]} "
                         f"| {loss:+.2f} % |")
    return lines, holds


def checks_differ(runs: list[dict]) -> list[str]:
    """Gleiche Arbeit auf beiden Seiten: je CPU-Zahl und Last nur ein Pruefwert."""
    seen: dict[tuple[int, str], set[str]] = {}
    for run in runs:
        for name, entry in run["loads"].items():
            seen.setdefault((run["smp"], name), set()).update(entry["checks"])
    return [f"{name} mit {smp} CPUs: {len(values)} Pruefwerte" for (smp, name), values in sorted(seen.items()) if len(values) > 1]


def main(argv=None) -> int:
    args = parse_args(argv)
    runs = json.loads(args.results.read_text()) if args.results.exists() else []
    if not args.summary:
        isos = {"base": args.base, "patched": args.patched}
        for pair in range(args.first_pair, args.first_pair + args.pairs):
            for side in order(pair):
                result = {"pair": pair, "side": side, "smp": args.smp, "accel": args.accel, **boot(args, isos[side])}
                runs.append(result)
                args.results.write_text(json.dumps(runs, indent=1))
                medians = " ".join(f"{name}={statistics.median(entry['ticks']) / result['tsc_hz']:.3f}"
                                   for name, entry in result["loads"].items())
                print(f"Paar {pair} {side} smp={args.smp} last_vorher={result['busy_before']} %: {medians}", flush=True)
    lines, holds = summarize(runs)
    print("\n".join(lines))
    different = checks_differ(runs)
    for line in different:
        print("Pruefwert abweichend: " + line)
    print(f"Regel (Rechenlasten, hoechstens {LIMIT:g} % Verlust): {'eingehalten' if holds else 'VERLETZT'}")
    return 0 if holds and not different else 1


if __name__ == "__main__":
    sys.exit(main())
