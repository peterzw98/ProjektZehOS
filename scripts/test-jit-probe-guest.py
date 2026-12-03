#!/usr/bin/env python3
"""Gastprobe N7-A1: ausführbarer Benutzerspeicher (Plan docs/superpowers/plans/2026-12-02-ladybird-n7a-jit.md, Abschnitt N7-A1).

Das ISO muss mit -p:ZehOSLinuxRun=true gebaut sein (Terminalbefehl "run"; üblich mit -p:ZehOSWasm=true). Das Skript baut
scripts/jit-probe.c statisch gegen musl (--cc, Standard scripts/musl-gcc-container.sh; der Wrapper hängt nur das Arbeitsverzeichnis
ein, deshalb läuft der Übersetzer im Repository-Stamm mit relativen Pfaden), legt das Programm auf eine frische Datenplatte (qcow2
aus vvfat; vorhandene Images werden nicht gelesen) und startet es im Desktop-Terminal --runs-mal in einem Gast.
Je Lauf müssen alle acht Fälle "JITPROBE <fall> ok" melden und der Lauf mit "LINUXRUN END exit 0" enden; danach darf der Kernel
nicht angehalten haben (keine CPU-EXCEPTION-Zeile, kein Wechsel in die Textshell). Die Ausgaben stehen hexkodiert in "LINUXRUN OUT".
CPU-Zahl über ZEHOS_QEMU_SMP (1 und 4), Beschleuniger über --accel (kvm, tcg).
Ausgabe: je Lauf eine Zeile "JITPROBE_RUN {json}", am Ende "ERGEBNIS <bestanden>/<läufe>"; Protokolle unter --work.
"""
import argparse
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CASES = ("rx-flip", "repatch", "cross-cpu", "wx-refused", "nx-fault", "nx-flip", "memfd-dual", "pkey")


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def compile_probe(cc: str, out: Path) -> None:
    scratch = ROOT / ".tools" / "jit-probe-build"
    scratch.mkdir(parents=True, exist_ok=True)
    target = scratch / "jitprobe"
    subprocess.run(["sh", cc, "-static", "-fno-pie", "-no-pie", "-O2", "-Wall", "-Wextra", "-Werror", "-pthread",
                    "-o", str(target.relative_to(ROOT)), "scripts/jit-probe.c"] if cc.endswith(".sh") else
                   [cc, "-static", "-fno-pie", "-no-pie", "-O2", "-Wall", "-Wextra", "-Werror", "-pthread",
                    "-o", str(target), str(ROOT / "scripts/jit-probe.c")], check=True, cwd=ROOT)
    shutil.copy2(target, out)


def parse(text: str) -> dict:
    payload = b"".join(bytes.fromhex(v) for v in re.findall(r"LINUXRUN OUT ([0-9A-Fa-f]+)", text)).decode("utf-8", "replace")
    cases = {}
    for line in payload.splitlines():
        m = re.match(r"JITPROBE (\S+) (ok|FAIL)\s*(.*)", line)
        if m and m.group(1) in CASES:
            cases[m.group(1)] = {"ok": m.group(2) == "ok", "text": m.group(3)}
    return cases


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True, help="neuer Arbeitsordner")
    parser.add_argument("--accel", default="kvm", choices=("kvm", "tcg"))
    parser.add_argument("--runs", type=int, default=10)
    parser.add_argument("--cc", default=str(ROOT / "scripts/musl-gcc-container.sh"))
    parser.add_argument("--rounds", type=int, default=10000, help="Runden für repatch und cross-cpu")
    args = parser.parse_args()
    t = load("doom", "test-wasm-doom-desktop.py")
    work = args.work.resolve()
    work.mkdir(parents=True)
    appdir = work / "appdir"
    (appdir / "t").mkdir(parents=True)
    compile_probe(args.cc, appdir / "t" / "jitprobe")
    disk = work / "app.qcow2"
    t.create_disk(appdir, disk)
    port = t.free_port()
    proc = t.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None)
    per_run_timeout = 600 if args.accel == "tcg" else 120
    passed, runs = 0, []
    try:
        g = t.Guest(work, port, "http://127.0.0.1:1", time.monotonic(), accel=args.accel)
        g.wait("Desktop ist bereit", 900 if args.accel == "tcg" else 240)
        g.connect(); time.sleep(1); g.login(first=True)
        g.shell("security adopt /data/t tester", "security adopt /data/t/jitprobe tester")
        time.sleep(1); g.desktop(); g.launch("Terminal"); time.sleep(3)
        start = g.mark()
        for run in range(1, args.runs + 1):
            mark = g.mark()
            g.qmp.line(f"run /data/t/jitprobe {args.rounds} {args.rounds}")
            began = time.monotonic()
            try:
                g.wait("LINUXRUN END ", per_run_timeout, mark)
                time.sleep(0.5)
            except (TimeoutError, RuntimeError):
                pass
            text = (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
            end = re.search(r"LINUXRUN END (.+)", text)
            cases = parse(text)
            ok = bool(end) and end.group(1).strip() == "exit 0" and all(cases.get(c, {}).get("ok") for c in CASES)
            passed += ok
            entry = {"lauf": run, "ok": ok, "ende": end.group(1).strip() if end else None,
                     "dauer_s": round(time.monotonic() - began, 1),
                     "faelle": {c: (cases[c]["text"] if cases.get(c, {}).get("ok") else "FAIL " + cases.get(c, {}).get("text", "fehlt"))
                                for c in CASES}}
            runs.append(entry)
            print("JITPROBE_RUN " + json.dumps(entry, ensure_ascii=False), flush=True)
            if not end:
                break  # Lauf hängt: weitere Starts sagen nichts
        g.shot("nach-laeufen")
        text = (work / "serial.log").read_text(encoding="utf-8", errors="replace")[start:]
        halted = "CPU EXCEPTION" in text or "Interrupt Vector" in text or "Textshell aktiv" in text
        print(f"KERNEL {'angehalten oder Textshell' if halted else 'ok'}", flush=True)
        if halted:
            passed = 0
        try:
            g.qmp.line("shutdown")
        except Exception:
            pass
        try:
            proc.wait(timeout=60)
        except Exception:
            pass  # finally beendet QEMU notfalls
    finally:
        if proc.poll() is None:
            proc.kill(); proc.wait()
    (work / "ergebnis.json").write_text(json.dumps({"smp": os.environ.get("ZEHOS_QEMU_SMP", "1"), "accel": args.accel,
                                                    "laeufe": runs}, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"ERGEBNIS {passed}/{args.runs}")
    return 0 if passed == args.runs else 1


if __name__ == "__main__":
    sys.exit(main())
