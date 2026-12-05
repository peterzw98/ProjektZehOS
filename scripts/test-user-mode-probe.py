#!/usr/bin/env python3
"""Gastprobe Ladybird N1-A6/A7: Ring-3-Faelle starten QEMU und werten nur die USER_PROBE-Zeilen des Seriallogs aus.

Braucht ein ISO mit -p:ZehOSUserModeProbe=true (N1-A6). Je Fall schreibt der Kernel `USER_PROBE <name> ok=<0|1> ...`, am
Ende `USER_PROBE done failed=<n>`. Exit 1 bei fehlendem Fall, ok=0, fehlender Schlusszeile, failed>0 oder Zeitlimit.
Jeder Lauf nutzt eine frische Wegwerfplatte unter .tools/user-mode-probe/.
"""

import argparse
import contextlib
import functools
import importlib.util
import os
from pathlib import Path
import re
import signal
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
CASE = re.compile(r"USER_PROBE ([A-Za-z0-9_.-]+) ok=([01])(?=\s|$)")
DONE = re.compile(r"USER_PROBE done failed=(\d+)(?=\s|$)")
HALT_START = "USER_PROBE gegenprobe pf in kernel thread ring3=1"
NMI_OPEN = "USER_PROBE nmi window open"
NMI_CLOSED = "USER_PROBE nmi window closed"
SHOWN = re.compile(r"[^\r\n]*USER_PROBE[^\r\n]*")
PF_HEADER = re.compile(r"^CPU EXCEPTION: Page Fault \(#PF\)\s*$", re.MULTILINE)
PF_VECTOR = re.compile(r"^Interrupt Vector: 14\s*$", re.MULTILINE)
PF_ADDRESS = re.compile(r"^\s*CR2: 0x0\s*$", re.MULTILINE)
HALTED = re.compile(r"^System halted\.\s*$", re.MULTILINE)
INFO_AVX = re.compile(r"USER_PROBE info [^\r\n]*\bavx=([01])(?=\s|$)")
CASE_AVX = re.compile(r"USER_PROBE fault_avx ok=1(?=\s|$)")
OFFERED = re.compile(r"USER_PROBE (smep|umip) ok=[01] offered=([01])(?=\s|$)")
SMSW_OPEN = re.compile(r"USER_PROBE umip ok=1 [^\r\n]*\bsmsw_open=([1-9]\d*)(?=\s|$)")
_tools = None


def tools():
    """Laedt die gemeinsamen QEMU-Helfer erst bei Bedarf; die Auswertung braucht sie nicht."""
    global _tools
    if _tools is None:
        spec = importlib.util.spec_from_file_location("package_guest", ROOT / "scripts/test-wasm-doom-desktop.py")
        _tools = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(_tools)
    return _tools


def parse_args(argv=None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["kvm", "tcg", "whpx"], default="kvm")
    parser.add_argument("--smp", type=int, default=1, help="Anzahl der Gast-CPUs")
    parser.add_argument("--runs", type=int, default=1)
    parser.add_argument("--expect", type=lambda value: [name for name in value.split(",") if name], default=[],
                        help="Faelle, die mit ok=1 vorkommen muessen (kommagetrennt)")
    parser.add_argument("--cpu", help="QEMU-CPU-Modell statt des Standards (setzt ZEHOS_QEMU_CPU), etwa host oder host,+umip")
    parser.add_argument("--require-offered", type=lambda value: [name for name in value.split(",") if name], default=[],
                        help="smep und/oder umip: die CPU muss das Merkmal anbieten, sonst belegt der Fall nichts (FAIL)")
    parser.add_argument("--negative", action="store_true",
                        help="ISO mit ZehOSUserModeProbeNegative: #PF im Kernelthread muss anhalten")
    parser.add_argument("--timeout", type=float, default=300, help="Sekunden je Lauf bis zur Schlusszeile")
    args = parser.parse_args(argv)
    if unknown := sorted(set(args.require_offered) - {"smep", "umip"}):
        parser.error("--require-offered kennt nur smep und umip, nicht " + ",".join(unknown))
    if args.smp < 1 or args.runs < 1 or args.timeout <= 0:
        parser.error("--smp, --runs und --timeout muessen positiv sein")
    return args


def host_has_umip(cpuinfo: Path = Path("/proc/cpuinfo")) -> bool:
    """Meldet die Host-CPU UMIP? Ohne lesbare Datei (etwa unter Windows) gilt nein."""
    try:
        text = cpuinfo.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return False
    return any(line.startswith("flags") and "umip" in line.partition(":")[2].split() for line in text.splitlines())


def evaluate(log: str, expect: list[str], require_offered: list[str] | None = None, host_umip: bool = False) -> list[str]:
    """Fehlende Belege eines Laufs; leer heisst bestanden. Andere Zeilen des Logs zaehlen nicht."""
    results: dict[str, list[bool]] = {}
    for name, ok in CASE.findall(log):
        results.setdefault(name, []).append(ok == "1")
    missing = []
    for name in expect:
        if name not in results:
            missing.append(f"Fall {name} fehlt")
    for name, values in results.items():
        if not all(values):
            missing.append(f"Fall {name} ok=0")
    if not results:
        missing.append("kein Fall im Log")
    offered = OFFERED.findall(log)
    for name in require_offered or []:
        values = [value for case, value in offered if case == name]
        if not values or "0" in values:
            missing.append(f"CPU bietet {name} nicht an oder Fall {name} fehlt")
    # Nur ein nachgebildetes UMIP darf smsw offen lassen; mit UMIP in der Host-CPU muss auch smsw trappen.
    if host_umip and SMSW_OPEN.search(log):
        missing.append("smsw lief trotz CR4.UMIP, obwohl die Host-CPU UMIP hat")
    done = DONE.findall(log)
    if not done:
        missing.append("Schlusszeile 'USER_PROBE done' fehlt")
    else:
        failed = int(done[-1])
        bad = sum(not all(values) for values in results.values())
        if failed != 0:
            missing.append(f"Schlusszeile meldet failed={failed}")
        elif bad:
            missing.append("Schlusszeile meldet failed=0, obwohl ein Fall ok=0 hat")
    return missing


def evaluate_negative(log: str) -> list[str]:
    """Gegenprobe: Ring 3 lief, danach haelt ein #PF im Kernelthread das System an."""
    start = log.find(HALT_START)
    if start < 0:
        return ["Gegenprobe nicht begonnen oder Ring 3 lief nicht"]
    after = log[start:]
    missing = []
    if "NOT HALTED" in after:
        missing.append("Kernelthread lief nach dem #PF weiter")
    # Nur der erwartete Fehler zaehlt: #PF (Vektor 14) auf Adresse 0 und danach der Halt; eine andere Ausnahme besteht nicht.
    for pattern, why in ((PF_HEADER, "keine #PF-Meldung"), (PF_VECTOR, "Vektor nicht 14"), (PF_ADDRESS, "CR2 nicht 0"),
                         (HALTED, "keine Haltmeldung")):
        if not pattern.search(after):
            missing.append(why)
    return missing


def notes(log: str) -> list[str]:
    """Hinweise ohne Einfluss auf das Ergebnis: Faelle, die auf dieser CPU nichts belegen."""
    found = []
    avx = INFO_AVX.findall(log)
    if avx and "0" in avx and CASE_AVX.search(log):
        # Ohne AVX in CPUID ist vmovdqa auch bei gesetztem CR4.OSXSAVE ein #UD; der Fall laeuft dann leer (etwa KVM/qemu64).
        found.append("fault_avx ohne Aussage (CPUID avx=0, #UD auch ohne AVX zu erwarten)")
    for name, value in OFFERED.findall(log):
        if value == "0":
            found.append(f"{name} ohne Aussage (CPUID bietet es nicht an)")
    if SMSW_OPEN.search(log):
        found.append("umip: smsw lief trotz CR4.UMIP (KVM bildet UMIP nach und erfasst SMSW nicht), fuer smsw ohne Aussage")
    return found


def wait_for_done(read, timeout: float, clock=None, sleep=None, alive=lambda: True) -> bool:
    """Wartet, bis die Schlusszeile im Log steht; false bei Zeitlimit oder wenn QEMU vorher endet (alive() false, nach einem
    letzten Blick ins Log)."""
    clock = clock or time.monotonic
    sleep = sleep or time.sleep
    deadline = clock() + timeout
    while True:
        if DONE.search(read()):
            return True
        if clock() >= deadline or not alive():
            return DONE.search(read()) is not None
        sleep(1)


def terminate(vm: subprocess.Popen) -> None:
    """Beendet QEMU samt Kindprozessen (der Cosmos-Wrapper startet QEMU als Kind): erst die Prozessgruppe, dann der Prozess."""
    if hasattr(os, "killpg"):
        # vm.pid, nicht getpgid: QEMU ist Sitzungsfuehrer (own_session); ginge das verloren, trifft killpg nie die eigene Gruppe.
        with contextlib.suppress(ProcessLookupError, PermissionError):
            os.killpg(vm.pid, signal.SIGKILL)
    if vm.poll() is None:
        vm.kill()
    vm.wait()


@contextlib.contextmanager
def own_session(smp: int, cpu: str | None = None):
    """start_qemu startet QEMU ohne eigene Sitzung und liest die CPU-Zahl aus der Umgebung; beides nur fuer den Aufruf setzen.
    Das Popen-Patch wirkt prozessweit, solange der Block laeuft (nur start_qemu ruft darin Popen auf)."""
    module = tools().subprocess
    original = module.Popen
    previous = os.environ.get("ZEHOS_QEMU_SMP")
    previous_cpu = os.environ.get("ZEHOS_QEMU_CPU")
    module.Popen = functools.partial(original, start_new_session=True)
    os.environ["ZEHOS_QEMU_SMP"] = str(smp)
    if cpu:
        os.environ["ZEHOS_QEMU_CPU"] = cpu
    try:
        yield
    finally:
        module.Popen = original
        if previous is None:
            os.environ.pop("ZEHOS_QEMU_SMP", None)
        else:
            os.environ["ZEHOS_QEMU_SMP"] = previous
        if cpu:
            if previous_cpu is None:
                os.environ.pop("ZEHOS_QEMU_CPU", None)
            else:
                os.environ["ZEHOS_QEMU_CPU"] = previous_cpu


def run(args: argparse.Namespace, number: int) -> bool:
    work = ROOT / ".tools/user-mode-probe" / uuid.uuid4().hex[:12]
    serial = work / "serial.log"
    vm = None

    def text() -> str:
        return serial.read_text(encoding="utf-8", errors="replace") if serial.exists() else ""

    try:
        helper = tools()
        (work / "seed").mkdir(parents=True)
        helper.create_disk(work / "seed", work / "data.qcow2")
        port = helper.free_port()
        with own_session(args.smp, args.cpu):
            vm = helper.start_qemu(args.iso.resolve(), work / "data.qcow2", work, port, args.accel, None)
        if args.negative:
            deadline = time.monotonic() + args.timeout
            while HALT_START not in text() and time.monotonic() < deadline and vm.poll() is None:
                time.sleep(1)
            time.sleep(10)
            log = text()
            missing = evaluate_negative(log)
            print(f"Lauf {number} {args.accel} smp={args.smp} negative: "
                  f"{'PASS' if not missing else 'FAIL ' + '; '.join(missing)} ({work})", flush=True)
            return not missing
        qmp = None

        def read() -> str:
            # Mit einer CPU kann nur der Rechner von aussen einen NMI schicken, waehrend das Programm im Ring 3 ist.
            nonlocal qmp
            log = text()
            if NMI_OPEN in log and NMI_CLOSED not in log:
                qmp = qmp or helper.Qmp(port)
                qmp.command("inject-nmi")
            return log

        finished = wait_for_done(read, args.timeout, sleep=lambda _: time.sleep(0.2), alive=lambda: vm.poll() is None)
        log = text()
        missing = evaluate(log, args.expect, args.require_offered, host_has_umip())
        if not finished:
            why = "QEMU vorzeitig beendet" if vm.poll() is not None else f"Zeitlimit {args.timeout:g} s"
            missing.insert(0, f"{why} ohne Schlusszeile")
        for line in SHOWN.findall(log):
            print("  " + line.strip(), flush=True)
        for note in notes(log):
            print("  Hinweis: " + note, flush=True)
        print(f"Lauf {number} {args.accel} smp={args.smp}: {'PASS' if not missing else 'FAIL ' + '; '.join(missing)} ({work})",
              flush=True)
        return not missing
    except (RuntimeError, OSError, TimeoutError, ConnectionError, subprocess.CalledProcessError) as error:
        print(f"Lauf {number} {args.accel} smp={args.smp}: FAIL {type(error).__name__}: {error} ({work})", flush=True)
        return False
    finally:
        if vm is not None:
            terminate(vm)


def main(argv=None) -> int:
    args = parse_args(argv)
    passed = sum(run(args, number) for number in range(1, args.runs + 1))
    print(f"USER_MODE_PROBE {args.accel} smp={args.smp}: {passed}/{args.runs} bestanden", flush=True)
    return 0 if passed == args.runs else 1


if __name__ == "__main__":
    sys.exit(main())
