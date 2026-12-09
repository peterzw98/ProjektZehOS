#!/usr/bin/env python3
"""Gastprobe der Hilfe (F12) unter QEMU auf einer Wegwerfplatte: Normalbenutzer oeffnet das Handbuch ueber das Startmenue.

Ablauf (normales ISO): Ersteinrichtung des Administrators, zweiter Benutzer "bob" (Nicht-Administrator, Kennwort per Shell),
Abmelden, Anmeldung als bob, Desktop. Win, "Hilfe", Enter oeffnet den Editor mit /sys/doc/bedienung.md (Bild aendert sich,
Titel nennt die Datei), Bild runter blaettert (Bild aendert sich), Bild hoch kehrt zurueck (gleich dem ersten Bild).
Bilder bleiben unter .tools/help-guest/<zufaellig>/. Nur QEMU; VMware und Recovery-Bau sind nicht geprueft.
"""
import argparse
import importlib.util
from pathlib import Path
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("desktop_guest", ROOT / "scripts/test-desktop-guest.py")
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
tools = base.tools
USER, USER_PASSWORD = "bob", "bobkennwort12"


class HelpRun(base.Run):
    def type(self, line: str, pause: float = 1.0) -> None:
        self.guest.qmp.line(line)
        time.sleep(pause)

    def flow(self) -> None:
        guest = self.guest
        self.boot("Desktop ist bereit")
        time.sleep(1)
        guest.login(first=True)
        self.park_pointer()
        self.settle("arbeitsflaeche")
        before = self.screen("vor-terminal", keep=False)
        guest.launch("Terminal")
        self.changed("terminal", before)
        self.type(f"user add {USER} user", 2)
        for value in (USER_PASSWORD, USER_PASSWORD):
            self.type(value, 1)
        time.sleep(8)
        self.type("user list", 2)
        self.screen("user-list")
        guest.shell("logout")
        guest.wait("Benutzer abgemeldet.", 30)
        mark = guest.mark()
        for value in (USER, USER_PASSWORD):
            guest.qmp.line(value)
            time.sleep(0.5)
        guest.wait("Benutzer angemeldet.", 40, mark)
        guest.desktop()
        self.park_pointer()
        empty = self.settle("bob-desktop")
        guest.qmp.tap("meta_l", hold=0.15)
        time.sleep(0.5)
        guest.qmp.text("Hilfe")
        time.sleep(0.5)
        self.screen("startmenue-hilfe")
        guest.qmp.tap("ret")
        self.park_pointer()
        first = self.changed("hilfe-offen", empty)
        for _ in range(3):
            guest.qmp.tap("pgdn")
            time.sleep(0.3)
        self.park_pointer()
        down = self.changed("hilfe-blaettern", first)
        for _ in range(3):
            guest.qmp.tap("pgup")
            time.sleep(0.3)
        self.park_pointer()
        back = self.changed("hilfe-zurueck", down)
        if back != first:
            raise AssertionError("Bild nach Bild-hoch weicht vom ersten Bild ab")
        guest.log("Hilfe als Normalbenutzer ok")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm"], default="kvm")
    parser.add_argument("--boot-timeout", type=float, default=300)
    args = parser.parse_args()
    work = ROOT / ".tools/help-guest" / uuid.uuid4().hex[:12]
    (work / "empty").mkdir(parents=True)
    disk = work / "data.qcow2"
    tools.create_disk(work / "empty", disk)
    run = HelpRun(work, lambda port: tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None),
                  args.boot_timeout, base.relogin_timeout(args.accel))
    try:
        run.flow()
        errors = base.unexpected_errors(run.serial(), False)
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        print("Hilfe-Gastlauf bestanden", flush=True)
    except BaseException:
        run.failed()
        raise
    finally:
        run.stop()
        disk.unlink(missing_ok=True)
        print(f"Bilder und Log: {work}", flush=True)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (AssertionError, TimeoutError, RuntimeError) as error:
        sys.exit(f"FEHLSCHLAG: {error}")
