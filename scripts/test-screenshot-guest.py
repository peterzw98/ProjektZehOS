#!/usr/bin/env python3
"""Gastpruefung des Bildschirmfotos (Strg+Alt+P, Bedienbarkeit D8) unter QEMU auf einer Wegwerfplatte.

Ablauf (normales ISO): Ersteinrichtung des Administrators, zweimal Strg+Alt+P; zweiter Benutzer, Abmeldung, Anmeldung
als dieser Benutzer, Desktop (F4), erneut Strg+Alt+P. Danach (QEMU beendet, nur lesen) muessen im Home beider Konten
gueltige BMPs in Bildschirmgroesse liegen, mit verschiedenen Namen im ersten Home. Bilder und Log unter
.tools/screenshot-guest/<zufaellig>/. Nur QEMU; VMware ist nicht geprueft.
"""
import argparse
import importlib.util
from pathlib import Path
import re
import struct
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("konto_guest", ROOT / "scripts/test-konto-guest.py")
konto = importlib.util.module_from_spec(spec)
spec.loader.exec_module(konto)
tools = konto.tools
NAME = re.compile(r"Bildschirmfoto-\d{8}-\d{6}-\d+\.bmp")


class ShotRun(konto.KontoRun):
    def snap(self, shot: str) -> None:
        self.guest.qmp.tap("ctrl", "alt", "p", hold=0.2)
        time.sleep(1.5)  # Meldung ("gespeichert" oder Fehler) ist nur kurz sichtbar
        self.screen(shot)
        time.sleep(3)

    def flow(self) -> None:
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.guest.login(first=True)
        self.park_pointer()
        self.settle("arbeitsflaeche")
        self.snap("foto1")
        self.snap("foto2")
        self.terminal("terminal")
        self.type(f"user add {konto.USER} user", 2)
        for value in (konto.USER_PASSWORD, konto.USER_PASSWORD):
            self.type(value, 1)
        time.sleep(8)
        self.close_terminal()
        self.guest.shell("logout")
        self.guest.wait("Benutzer abgemeldet.", 30)
        if not self.text_login(konto.USER, konto.USER_PASSWORD, "login-bob"):
            raise AssertionError("bob kann sich nicht anmelden")
        self.guest.desktop()
        self.park_pointer()
        self.settle("arbeitsflaeche-bob")
        self.snap("foto3")


def check(disk: Path, user: str, count: int) -> None:
    files = sorted(set(NAME.findall(konto.fetch(disk, "", "--list", f"home/{user}").stdout)))
    if len(files) != count:
        raise AssertionError(f"home/{user}: {len(files)} Bildschirmfotos statt {count}: {files}")
    for name in files:
        if konto.fetch(disk, f"home/{user}/{name}").returncode != 0:
            raise AssertionError(f"{name} nicht lesbar")
        data = (disk.parent / "fetch.bin").read_bytes()
        size, offset, header, width, height, planes, bits = struct.unpack_from("<IxxxxIIiiHH", data, 2)
        if data[:2] != b"BM" or size != len(data) or offset != 54 or (planes, bits) != (1, 24) or abs(height) < 480 or width < 640:
            raise AssertionError(f"{name}: kein gueltiges BMP ({width}x{height}, {len(data)} Byte)")
        print(f"Platte: home/{user}/{name} {width}x{abs(height)} {len(data)} Byte ok", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm"], default="kvm")
    parser.add_argument("--boot-timeout", type=float, default=300)
    args = parser.parse_args()
    work = ROOT / ".tools/screenshot-guest" / uuid.uuid4().hex[:12]
    (work / "empty").mkdir(parents=True)
    disk = work / "data.qcow2"
    tools.create_disk(work / "empty", disk)
    run = ShotRun(work, lambda port: tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None),
                  args.boot_timeout, konto.base.relogin_timeout(args.accel))
    try:
        run.flow()
        run.stop()
        errors = konto.base.unexpected_errors(run.serial(), False)
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        check(disk, tools.TEST_USER, 2)
        check(disk, konto.USER, 1)
        print("Screenshot-Gastlauf bestanden", flush=True)
    except BaseException:
        run.failed()
        raise
    finally:
        run.stop()
        print(f"Bilder und Log: {work}", flush=True)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (AssertionError, TimeoutError, RuntimeError) as error:
        sys.exit(f"FEHLSCHLAG: {error}")
