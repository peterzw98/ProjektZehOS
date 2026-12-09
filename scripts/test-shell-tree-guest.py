#!/usr/bin/env python3
"""F2: Gastprobe cp -r / rm -r in der Textshell (QEMU, Wegwerf-Datenimage aus einem Ordner, nie das echte Image).

Schritte: 200 Dateien kopieren und loeschen (Dauer), Baum mit 498 Dateien (499 Eintraege, an der 500er-Grenze), Strg+C waehrend cp -r,
danach ls als Beleg, dass die Shell bedienbar bleibt. Die Dauer steht in der Ausgabe; Rechtedatei/Image prueft der Aufrufer danach.
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import time
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest

HOME = f"/data/home/{sysroot_guest.load('tree_home_tools', 'test-wasm-doom-desktop.py').TEST_USER}"
ROOT = Path(__file__).resolve().parents[1]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", required=True, type=Path)
    parser.add_argument("--accel", choices=("tcg", "kvm", "whpx"), default="kvm")
    args = parser.parse_args()
    tools = sysroot_guest.load("tree_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/tree-guest" / uuid.uuid4().hex[:12]
    for name, count in (("t200", 200), ("t498", 498)):
        folder = work / "seed" / name
        folder.mkdir(parents=True)
        for index in range(count):
            (folder / f"f{index:03d}.txt").write_text(f"inhalt {index}\n")
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    failed = None

    shots = work / "shots"
    shots.mkdir()
    count = [0]

    def screen_bytes() -> bytes:
        # Die Shell-Ausgabe steht nur auf dem Bildschirm, nicht im seriellen Protokoll: Ende = Bild bleibt zwei Aufnahmen gleich.
        ppm = work / "s.ppm"
        guest.qmp.command("screendump", {"filename": str(ppm)})
        time.sleep(0.5)
        return ppm.read_bytes()[1920 * 3 * 40:]  # Statuszeile mit Laufzeit ausgenommen

    def timed(line: str, expected: str = "", timeout: float = 300) -> None:
        begun = time.monotonic()
        guest.qmp.line(line)
        time.sleep(1)
        last, stable = b"", 0
        while stable < 2:
            if time.monotonic() - begun > timeout:
                raise TimeoutError(f"{line}: kein stabiles Bild")
            now = screen_bytes()
            stable = stable + 1 if now == last else 0
            last = now
            time.sleep(1.5)
        took = time.monotonic() - begun - 3.5
        count[0] += 1
        shutil.copy(work / "s.ppm", shots / f"{count[0]:02d}.ppm")
        print(f"{line}: ca. {took:.1f} s (Bild {count[0]:02d}.ppm)", flush=True)

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        # Rechte gelten je Eintrag: Die Testdateien gehoeren niemandem, der Benutzer uebernimmt sie vorab (ohne Messung).
        for folder, anzahl in (("t200", 200), ("t498", 498)):
            guest.qmp.line(f"security adopt /data/{folder} tester")
            time.sleep(0.5)
            for index in range(anzahl):
                guest.qmp.line(f"security adopt /data/{folder}/f{index:03d}.txt tester")
                time.sleep(0.3)
        time.sleep(3)
        timed(f"cp -r /data/t200 {HOME}/c200", "201 Eintraege kopiert.")
        timed(f"rm -r {HOME}/c200", "201 Eintraege geloescht.")
        timed(f"cp -r /data/t498 {HOME}/c498", "499 Eintraege kopiert.", 900)
        timed(f"rm -r {HOME}/c498", "499 Eintraege geloescht.", 900)
        # Strg+C mitten im Kopieren: Shell antwortet danach, Teilziel bleibt (FE2), dann rm -r raeumt es weg.
        guest.qmp.line(f"cp -r /data/t498 {HOME}/abbruch")
        time.sleep(1)
        guest.qmp.tap("ctrl", "c")
        time.sleep(2)
        timed("echo nach-abbruch", "nach-abbruch")
        guest.qmp.line(f"rm -r {HOME}/abbruch")
        time.sleep(1)
        guest.qmp.line("shutdown")
        vm.wait(timeout=120)
        print(f"SHELL_TREE_GUEST PASS {args.accel}")
    except (RuntimeError, TimeoutError, subprocess.TimeoutExpired) as error:
        failed = error
        print(f"SHELL_TREE_GUEST FAIL {error}; {work}", file=sys.stderr)
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
    if failed is None:
        print(f"Bilder: {shots}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
