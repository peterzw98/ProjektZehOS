#!/usr/bin/env python3
"""Gastprobe L1b: /data bleibt mit zwei gleichzeitigen Linux-Läufen gehalten, bis der letzte endet.

ISO mit -p:ZehOSLinuxRun=true -p:ZehOSMultiRun=true und dem öffentlichen Teil von --key in -p:ZehOSPackageKeyPath (ausschließlich
Testschlüssel). Frische Datenplatte (qcow2 aus vvfat) mit /data/repo1 (Paket lang 1.0.0-r1 wie scripts/test-package2-upgrade-live-guest.py:
"lang r1 start", schläft --sleep Sekunden, liest dann /usr/share/lang/text von /data und gibt "text r1" aus; scheitert das Lesen,
"lang lesen fehlgeschlagen" und exit 3). Vorhandene Images werden nicht gelesen.

Ablauf:
  1. Lauf A in der Textshell, Lauf B im Desktop-Terminal: beide starten (zwei "LINUXRUN BEGIN", kein REFUSED).
  2. "disk unmount" in einem zweiten Terminal, während beide laufen: abgelehnt (kein "Benutzer abgemeldet.").
  3. A endet mit exit 0 und hat nach dem Aushängeversuch von /data gelesen. Sofort danach erneut "disk unmount": weiter abgelehnt,
     weil B /data hält.
  4. B endet mit exit 0 (hat ebenfalls nach beiden Versuchen gelesen). Danach gelingt "disk unmount" ("Benutzer abgemeldet.").
Die Ablehnung zeigt die Shell nur am Bildschirm; belegt wird sie durch das Ausbleiben der Abmeldung und dadurch, dass beide Programme
nach den Versuchen noch von /data lesen. CPU-Zahl über ZEHOS_QEMU_SMP (wie die übrigen Gastproben).
"""
import argparse
import importlib.util
from pathlib import Path
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


live = load("package2_upgrade_live", "test-package2-upgrade-live-guest.py")
base = live.base


def serial_since(guest, mark: int) -> str:
    return (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]


def seen_since(guest, mark: int) -> str:
    """Serielle Zeilen und dahinter die Programmausgabe beider Läufe (LINUXRUN OUT ist hexkodiert, je write ein Stück)."""
    return serial_since(guest, mark) + "\n" + live.output_since(guest, mark)[0]


def wait_count(guest, mark: int, text: str, count: int, timeout: float) -> None:
    deadline = time.monotonic() + timeout
    while seen_since(guest, mark).count(text) < count:
        if time.monotonic() > deadline:
            raise TimeoutError(f"{count}x {text!r} nicht binnen {timeout:.0f} s")
        time.sleep(0.5)


def refused_unmount(guest, label: str) -> None:
    """Tippt disk unmount ins fokussierte Terminal; abgelehnt heißt: keine Abmeldung binnen 8 s."""
    mark = guest.mark()
    guest.qmp.line("disk unmount")
    time.sleep(8)
    guest.shot(label)
    if "Benutzer abgemeldet." in serial_since(guest, mark):
        raise RuntimeError(f"{label}: disk unmount gelang, obwohl ein Lauf /data hält")
    print(f"{label}: disk unmount abgelehnt (keine Abmeldung)", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    parser.add_argument("--sleep", type=int, default=120, help="Schlafdauer je Programm; muss Start von B und den ersten Versuch ueberdauern")
    parser.add_argument("--gap", type=int, default=40, help="Sekunden zwischen dem Start von A und dem von B")
    args = parser.parse_args()
    tools = base.load_tools()
    work = ROOT / ".tools/package2-guest" / ("l1b-" + uuid.uuid4().hex[:12])
    seed = work / "seed"
    base.package(args.key.resolve(), seed / "repo1", work / "scratch", live.lang_package(1, args.sleep))
    base.catalog(args.key.resolve(), seed / "repo1", 1)
    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(seed, vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic())
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 1 Pakete).", 300)
        guest.pkg("install --from /data/repo1 lang", "lang 1.0.0-r1 installiert (nativ).", 300)

        # 1. Lauf A in der Textshell, Lauf B im Desktop-Terminal.
        start = guest.mark()
        guest.qmp.line("run --pkg /usr/bin/lang")
        wait_count(guest, start, "LINUXRUN BEGIN /usr/bin/lang", 1, 120)
        wait_count(guest, start, "lang r1 start", 1, 60)
        # B deutlich später als A, damit zwischen dem Ende von A und dem von B Zeit für den zweiten Versuch bleibt.
        time.sleep(args.gap)
        guest.desktop()
        guest.launch("Terminal")
        time.sleep(4)
        guest.qmp.tap("ret")
        guest.qmp.line("run --pkg /usr/bin/lang")
        wait_count(guest, start, "LINUXRUN BEGIN /usr/bin/lang", 2, 120)
        wait_count(guest, start, "lang r1 start", 2, 60)
        if "LINUXRUN REFUSED" in serial_since(guest, start):
            raise RuntimeError("zweiter Start abgewiesen: " + serial_since(guest, start).split("LINUXRUN REFUSED", 1)[1][:40])
        print("zwei Laeufe gestartet (2x LINUXRUN BEGIN)", flush=True)
        guest.shot("zwei-laeufe")

        # 2. Zweites Terminal (die beiden ersten Sitzungen gehören den Programmen); Aushängen während beide laufen.
        guest.launch("Terminal")
        time.sleep(4)
        guest.qmp.tap("ret")
        refused_unmount(guest, "beide-laufen")

        # 3. A endet; B läuft noch: weiter abgelehnt.
        wait_count(guest, start, "LINUXRUN END exit 0", 1, args.sleep + 120)
        if serial_since(guest, start).count("LINUXRUN END") > 1:
            raise RuntimeError("beide Laeufe endeten zugleich; --sleep erhoehen oder B spaeter starten")
        print("Lauf A: exit 0", flush=True)
        refused_unmount(guest, "einer-laeuft")
        if serial_since(guest, start).count("LINUXRUN END") > 1:
            raise RuntimeError("Lauf B endete vor dem zweiten Versuch; Versuch nicht aussagekraeftig")

        # 4. B endet; erst jetzt gelingt das Aushängen.
        wait_count(guest, start, "LINUXRUN END", 2, args.sleep + 120)
        text = seen_since(guest, start)
        if text.count("LINUXRUN END exit 0") != 2 or "lang lesen fehlgeschlagen" in text or text.count("text r1") < 2:
            raise RuntimeError("ein Lauf las nicht von /data oder endete nicht mit exit 0")
        print("Lauf B: exit 0; beide lasen nach den Aushaengeversuchen von /data (2x text r1)", flush=True)
        mark = guest.mark()
        guest.qmp.line("disk unmount")
        guest.wait("Benutzer abgemeldet.", 60, mark)
        guest.shot("ausgehaengt")
        print("nach dem letzten Lauf: disk unmount gelingt (Benutzer abgemeldet.)", flush=True)
        print(f"L1B_DATAHOLD PASS; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        if vm.poll() is None:
            guest.shot("fehler")
        print(f"L1B_DATAHOLD FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
