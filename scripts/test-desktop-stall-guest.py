#!/usr/bin/env python3
"""Gasttest #1034: Der Desktop darf nicht stehen, waehrend eine native App Bilder abgibt und ihre anderen Threads rechnen.

Ursache des Befunds: Der Programmthread kopierte das Bild unter der Sperre des Fensters, die auch der Desktop beim Zeichnen nimmt.
Mit einer CPU wurde er darin verdraengt, und der Desktop wartete, bis der Klassenscheduler den Thread (Normal) hinter allen anderen
rechenbereiten Threads wieder an die Reihe nahm. Die Probe (scripts/zehos-stall-probe.c) gibt laufend 1000x700-Bilder ab und haelt
--threads Threads rechnend; --hog-mib belegt und beschreibt dazu Speicher (mit --memory 6144M ueber der 4-GiB-Grenze).

Ablauf: Paket mit Testschluessel auf eine frische Datenplatte (qcow2 aus vvfat, vorhandene Images werden nicht gelesen), Anmeldung,
pkg install, Desktop, Terminal mit "frametimes on", Probe aus dem Startmenue; sie gibt --seconds lang Bilder ab. Danach
Klick ins Terminal und "frametimes off", waehrend das Fenster der Probe noch offen ist (mit --with-exit erst nach dem Ende des Laufs); gelesen wird der Anteil "desktop" (Zusammensetzen des Bildes, Median/p95/Maximum in ms) der seriellen
Zeile "FRAMETIMES", dazu "schleife" (Abstand zweier Runden der Hauptschleife; mit dieser Probe wartete der Desktop vor der Korrektur
schon in Update auf die Fenstersperre, also ausserhalb von "desktop"). Grenze wie im Issue: beide Maxima unter --limit-ms (150).
Ergebnis als Zeile "DESKTOP_STALL ...".

Das ISO braucht -p:ZehOSLinuxRun=true (Ausgabespiegel "LINUXRUN OUT") und -p:ZehOSPackageKeyPath mit dem oeffentlichen
Teil von --key (nur Testschluessel). CPU-Zahl ueber ZEHOS_QEMU_SMP.
Nur QEMU; VMware und echte Hardware sind damit nicht geprueft. Ladybird selbst laeuft nicht: Die Probe bildet nur dessen Muster nach
(ein Thread gibt Bilder ab, andere rechnen).
"""
import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
# So lange haelt die Probe ihr Fenster nach dem Messabschnitt offen (ohne --with-exit).
LINGER_SECONDS = 30
# Sichtbarer Teil des ersten Terminals (oben links) neben dem mittig gesetzten Fenster der Probe (1000x740 bei 460,142) auf 1920x1080.
TERMINAL_POINT = (250, 400)


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def parse_phase(line: str, phase: str) -> tuple[float, float, float, int]:
    """Median, p95, Maximum (ms) und Anzahl eines Anteils ("desktop", "schleife") aus einer FRAMETIMES-Zeile."""
    found = re.search(r"\b" + phase + r"=(\d+(?:\.\d)?)/(\d+(?:\.\d)?)/(\d+(?:\.\d)?) n=(\d+)", line)
    if not found:
        raise ValueError(f"kein Messwert fuer {phase} in: " + line.strip())
    median, p95, maximum, count = found.groups()
    return float(median), float(p95), float(maximum), int(count)


def build_probe(cc: str, libzehos: Path, out: Path, threads: int, hog_mib: int, seconds: int, linger: int) -> bytes:
    include = out / "include" / "zehos"
    include.mkdir(parents=True)
    include.joinpath("zehos.h").write_bytes((libzehos / "zehos.h").read_bytes())
    target = out / "zlast"
    subprocess.run([cc, "-static", "-O2", "-Wall", "-Wextra", "-Werror", f"-DTHREADS={threads}", f"-DHOG_MIB={hog_mib}",
                    f"-DSECONDS={seconds}", f"-DLINGER={linger}", "-I", str(out / "include"), "-I", str(libzehos), "-o", str(target),
                    str(ROOT / "scripts/zehos-stall-probe.c"), str(libzehos / "libzehos.c"), "-lpthread"], check=True)
    return target.read_bytes()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--libzehos", type=Path, default=ROOT / "pkgs/libzehos")
    parser.add_argument("--cc", default="musl-gcc")
    parser.add_argument("--accel", choices=["tcg", "kvm"], default="kvm")
    parser.add_argument("--memory", default="1024M", help="Wert fuer -m")
    parser.add_argument("--threads", type=int, default=16, help="rechnende Threads der Probe")
    parser.add_argument("--hog-mib", type=int, default=0, help="von der Probe belegter und beschriebener Speicher")
    parser.add_argument("--seconds", type=int, default=60, help="Laufzeit der Probe")
    parser.add_argument("--with-exit", action="store_true",
                        help="Ende des Laufs mitmessen (Probe schliesst das Fenster selbst, danach frametimes off)")
    parser.add_argument("--limit-ms", type=float, default=150.0, help="Grenze fuer das Maximum des Anteils desktop")
    parser.add_argument("--work", type=Path, help="Arbeitsordner (Standard .tools/desktop-stall-guest/<zufaellig>)")
    args = parser.parse_args()
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    window = load("zehos_window_guest", "test-zehos-window-guest.py")
    work = (args.work or ROOT / ".tools/desktop-stall-guest" / uuid.uuid4().hex[:12]).resolve()
    work.mkdir(parents=True)
    elf = build_probe(args.cc, args.libzehos.resolve(), work / "build", args.threads, args.hog_mib, args.seconds,
                      0 if args.with_exit else LINGER_SECONDS)
    repo = work / "seed" / "repo1"
    window.package(args.key.resolve(), repo, work / "scratch", "zlast", elf)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(args.key.resolve()), "--repo",
                    str(repo), "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None, memory=args.memory)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 300)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 1 Pakete).", 300)
        guest.pkg("install --from /data/repo1 zlast", "zlast 1.0.0-r1 installiert (nativ).", 300)
        guest.desktop()
        guest.launch("Terminal")
        time.sleep(3)
        guest.qmp.line("frametimes on")
        time.sleep(1)
        mark = guest.mark()
        guest.launch("zlast")
        guest.wait("LINUXRUN BEGIN /usr/bin/zlast", 60, mark)
        window.wait_output(guest, "ZLAST frame\n", 120 + args.hog_mib / 50, mark)
        ready = next(line for line in window.output_since(guest, mark).splitlines() if line.startswith("ZLAST ready"))
        guest.log(ready)
        guest.shot("probe")
        window.wait_output(guest, "ZLAST done", args.seconds + 120, mark)
        done = next(line for line in window.output_since(guest, mark).splitlines() if line.startswith("ZLAST done"))
        guest.log(done)
        if args.with_exit:
            guest.wait("LINUXRUN END", 60, mark)
            time.sleep(2)
        else:
            # Das Fenster der Probe bleibt offen; ein Klick in den sichtbaren Teil des Terminals links davon gibt ihm den Fokus.
            guest.qmp.click(*TERMINAL_POINT, *guest.size)
            time.sleep(1)
        off = guest.mark()
        guest.qmp.line("frametimes off")
        guest.wait("FRAMETIMES", 60, off)
        if not args.with_exit:
            guest.wait("LINUXRUN END", LINGER_SECONDS + 60, mark)
        time.sleep(0.5)
        line = next(text[text.index("FRAMETIMES"):] for text in window.serial_since(guest, off).splitlines() if "FRAMETIMES" in text)
        guest.log(line.strip())
        desktop, loop = parse_phase(line, "desktop"), parse_phase(line, "schleife")
        verdict = "PASS" if max(desktop[2], loop[2]) < args.limit_ms and desktop[3] >= 100 else "FAIL"
        print(f"DESKTOP_STALL {verdict} desktop={desktop[0]}/{desktop[1]}/{desktop[2]} n={desktop[3]} "
              f"schleife={loop[0]}/{loop[1]}/{loop[2]} n={loop[3]} {ready} {done}; Protokolle: {work}", flush=True)
        return 0 if verdict == "PASS" else 1
    except (RuntimeError, TimeoutError, StopIteration, ValueError) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"DESKTOP_STALL FAIL {error!r}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
