#!/usr/bin/env python3
"""Gastprobe N7-B b2: SQLite-Verlauf auf der FAT32-Datenplatte ueber einen Neustart (Entwurf
docs/superpowers/plans/2026-12-06-ladybird-n7-bestand-entwurf.md, Abschnitt b2).

Baut scripts/sqlite-history-probe.c statisch gegen musl (--cc, Standard musl-gcc auf dem Host) mit der SQLite-Amalgamation aus
--sqlite (Ordner mit sqlite3.c und sqlite3.h; nicht im Repository). Das Programm kommt mit linux-root-disk.py auf eine neue
FAT32-Platte (isoliert, nur fuer diesen Lauf). Ablauf:
  Start 1: "write prof 3" (geordnet geschlossen; je Besuch lesen eine zweite Verbindung und ein fork-Kind mit), "read prof 3", "abort prof2 3" (endet ohne sqlite3_close, WAL bleibt), shutdown.
  Host:    Rohkopie der Platte, History.db (+ -wal) mit mcopy holen, Python-sqlite3 zaehlt die Eintraege.
  Start 2: dieselbe Platte, "read prof 3" und "read prof2 3" (prof2: Wiederherstellung aus dem WAL nach dem Neustart);
           jedes read erwartet genau 3 Eintraege und traegt einen Besuch nach. Danach shutdown und Host-Pruefung erneut.
Bestanden, wenn jeder Lauf "SQLPROBE <modus> ok" meldet, mit "LINUXRUN END exit 0" endet und der Kernel nicht anhielt.
CPU-Zahl ueber ZEHOS_QEMU_SMP. Ausgabe: je Schritt "SQLPROBE_STEP {json}", am Ende "ERGEBNIS <bestanden>/<schritte>".
"""
import argparse
import importlib.util
import json
import os
import re
import shutil
import sqlite3
import subprocess
import sys
import tarfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MTOOLS = Path(os.environ.get("ZEHOS_MTOOLS", "/home/peter/.local/opt/zehos-tools/root/usr/bin"))
# linux-root-disk.py legt die FAT32-Partition ab Sektor 2048 an.
PARTITION = "@@1048576"


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def compile_probe(cc: str, sqlite: Path, out: Path) -> None:
    # Die Amalgamation ohne Warnungen (-w), die Probe streng; getrennt uebersetzen, damit -w nur sqlite3.c trifft.
    amalgamation = out.with_name("sqlite3.o")
    defines = ["-DSQLITE_THREADSAFE=1", "-DSQLITE_OMIT_LOAD_EXTENSION"]
    subprocess.run([cc, "-c", "-O2", "-w", *defines, "-o", str(amalgamation), str(sqlite / "sqlite3.c")], check=True)
    subprocess.run([cc, "-static", "-O2", "-Wall", "-Wextra", "-Werror", f"-I{sqlite}", *defines, "-o", str(out),
                    str(ROOT / "scripts/sqlite-history-probe.c"), str(amalgamation), "-lpthread"], check=True)
    amalgamation.unlink()


def make_disk(work: Path, probe: Path, disk: Path) -> None:
    bundle = work / "t.tar"
    with tarfile.open(bundle, "x") as archive:
        archive.add(probe, arcname="sqlprobe")
    subprocess.run([sys.executable, str(ROOT / "scripts/linux-root-disk.py"), str(bundle), str(disk), "--dest", "t",
                    "--free-mib", "64", "--work", str(work)], check=True, stdout=subprocess.DEVNULL)
    bundle.unlink()


def host_check(work: Path, disk: Path, tag: str) -> dict:
    """Liest beide Datenbanken von einer Rohkopie (die Platte selbst bleibt unberuehrt)."""
    raw = work / f"{tag}.raw"
    subprocess.run(["qemu-img", "convert", "-O", "raw", str(disk), str(raw)], check=True)
    result = {}
    for name in ("prof", "prof2"):
        target = work / f"{tag}-{name}"
        target.mkdir()
        listing = subprocess.run([str(MTOOLS / "mdir"), "-i", raw.as_posix() + PARTITION, f"::/t/{name}"],
                                 capture_output=True, text=True).stdout
        files = sorted(set(re.findall(r"(History\.db(?:-wal|-shm)?)\s*$", listing, re.M)))
        for file in files:
            subprocess.run([str(MTOOLS / "mcopy"), "-n", "-i", raw.as_posix() + PARTITION, f"::/t/{name}/{file}",
                            str(target / file)], check=True)
        entry = {"dateien": {f: (target / f).stat().st_size for f in files}}
        if "History.db" in files:
            # Kopie oeffnen: sqlite darf hier ein WAL einspielen, die Gastplatte sieht davon nichts.
            connection = sqlite3.connect(target / "History.db")
            entry["integrity"] = connection.execute("PRAGMA integrity_check").fetchone()[0]
            entry["rows"] = connection.execute("SELECT COUNT(*) FROM History").fetchone()[0]
            entry["visits"] = connection.execute("SELECT SUM(visit_count) FROM History").fetchone()[0]
            connection.close()
        result[name] = entry
    raw.unlink()
    print(f"SQLPROBE_HOST {tag} " + json.dumps(result, ensure_ascii=False), flush=True)
    return result


def boot(t, iso: Path, disk: Path, work: Path, accel: str, first: bool, commands: list[str], steps: list) -> bool:
    work.mkdir()
    port = t.free_port()
    proc = t.start_qemu(iso, disk, work, port, accel, None)
    halted = True
    try:
        g = t.Guest(work, port, "http://127.0.0.1:1", time.monotonic(), accel=accel)
        g.wait("Desktop ist bereit", 900 if accel == "tcg" else 240)
        g.connect(); time.sleep(1); g.login(first=first)
        if first:
            g.shell("security adopt /data/t tester", "security adopt /data/t/sqlprobe tester")
            time.sleep(1); g.desktop()
        g.launch("Terminal"); time.sleep(3)
        g.qmp.line("cd /data/t"); time.sleep(1)
        start = g.mark()
        for command in commands:
            mark = g.mark()
            g.qmp.line(f"run sqlprobe {command}")
            began = time.monotonic()
            try:
                g.wait("LINUXRUN END ", 600 if accel == "tcg" else 120, mark)
                time.sleep(0.5)
            except (TimeoutError, RuntimeError):
                pass
            text = (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
            end = re.search(r"LINUXRUN END (.+)", text)
            payload = b"".join(bytes.fromhex(v) for v in re.findall(r"LINUXRUN OUT ([0-9A-Fa-f]+)", text)).decode("utf-8", "replace")
            lines = [line for line in payload.splitlines() if line.startswith("SQLPROBE")]
            mode = command.split()[0]
            ok = bool(end) and end.group(1).strip() == "exit 0" and any(re.match(rf"SQLPROBE {mode} ok", l) for l in lines)
            entry = {"start": work.name, "befehl": command, "ok": ok, "ende": end.group(1).strip() if end else None,
                     "dauer_s": round(time.monotonic() - began, 1), "ausgabe": lines}
            steps.append(entry)
            print("SQLPROBE_STEP " + json.dumps(entry, ensure_ascii=False), flush=True)
            if not end:
                break
        g.shot("nach-proben")
        text = (work / "serial.log").read_text(encoding="utf-8", errors="replace")[start:]
        halted = "CPU EXCEPTION" in text or "Interrupt Vector" in text or "Textshell aktiv" in text
        print(f"KERNEL {work.name} {'angehalten oder Textshell' if halted else 'ok'}", flush=True)
        g.qmp.line("shutdown")
        proc.wait(timeout=90)
    finally:
        if proc.poll() is None:
            proc.kill(); proc.wait()
            print(f"QEMU {work.name} hart beendet (shutdown kam nicht durch)", flush=True)
    return not halted


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--sqlite", type=Path, required=True, help="Ordner mit sqlite3.c und sqlite3.h (Amalgamation)")
    parser.add_argument("--work", type=Path, required=True, help="neuer Arbeitsordner")
    parser.add_argument("--accel", default="kvm", choices=("kvm", "tcg"))
    parser.add_argument("--cc", default=shutil.which("musl-gcc") or "musl-gcc")
    args = parser.parse_args()
    t = load("doom", "test-wasm-doom-desktop.py")
    work = args.work.resolve()
    work.mkdir(parents=True)
    probe = work / "sqlprobe"
    compile_probe(args.cc, args.sqlite.resolve(), probe)
    disk = work / "data.qcow2"
    make_disk(work, probe, disk)
    steps: list = []
    kernel_ok = boot(t, args.iso.resolve(), disk, work / "start1", args.accel, True,
                     ["write prof 3", "read prof 3", "abort prof2 3"], steps)
    host1 = host_check(work, disk, "nach-start1")
    kernel_ok &= boot(t, args.iso.resolve(), disk, work / "start2", args.accel, False,
                      ["read prof 3", "read prof2 3"], steps)
    host2 = host_check(work, disk, "nach-start2")
    # Erwartung: 3 Eintraege je Datenbank; jeder read traegt einen Besuch nach (prof: 2 reads -> 5, prof2: 1 read -> 4).
    host_ok = (host1.get("prof", {}).get("rows") == 3 and host2.get("prof", {}).get("visits") == 5
               and host2.get("prof2", {}).get("rows") == 3 and host2.get("prof2", {}).get("visits") == 4
               and all(h.get(n, {}).get("integrity") == "ok" for h in (host1, host2) for n in ("prof", "prof2")))
    print(f"HOST {'ok' if host_ok else 'FAIL'}", flush=True)
    passed = sum(step["ok"] for step in steps)
    (work / "ergebnis.json").write_text(json.dumps({"smp": os.environ.get("ZEHOS_QEMU_SMP", "1"), "accel": args.accel,
                                                    "schritte": steps, "host": [host1, host2]},
                                                   ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"ERGEBNIS {passed}/5")
    return 0 if passed == 5 and kernel_ok and host_ok else 1


if __name__ == "__main__":
    sys.exit(main())
