#!/usr/bin/env python3
"""Gastprobe der Hilfe (F12) unter QEMU auf einer Wegwerfplatte: Normalbenutzer oeffnet das Handbuch ueber das Startmenue.

Ablauf (normales ISO): Ersteinrichtung des Administrators, zweiter Benutzer "bob" (Nicht-Administrator, Kennwort per Shell),
Abmelden, Anmeldung als bob, Desktop. Win, "Hilfe", Enter oeffnet den Editor mit /sys/doc/bedienung.md (Bild aendert sich,
Titel, Pfad und Ladebestaetigung sind lesbar), Bild runter blaettert, Bild hoch kehrt zum ersten Bild zurueck.
Bilder bleiben unter .tools/help-guest/<zufaellig>/. Nur QEMU; VMware und Recovery-Bau sind nicht geprueft.
"""
import argparse
import importlib.util
from pathlib import Path
import struct
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("desktop_guest", ROOT / "scripts/test-desktop-guest.py")
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
tools = base.tools
USER, USER_PASSWORD = "bob", "bobkennwort12"

FONT = (ROOT / "ProjektZeh.Tests/TestData/DefaultFont.psf").read_bytes()
FONT_HEADER, _, _, GLYPH_SIZE, GLYPH_HEIGHT, GLYPH_WIDTH = struct.unpack_from("<6I", FONT, 8)
GLYPH_STRIDE = (GLYPH_WIDTH + 7) // 8


class HelpRun(base.Run):
    def shows_text(self, screen: bytes, x: int, y: int, text: str) -> bool:
        # Der Gast zeichnet ASCII mit der Cosmos-Standardschrift. Aus dem Ausschnitt nur die Textfarbe auswerten.
        width = len(text) * GLYPH_WIDTH
        pixels = self.patch(screen, (x, y, x + width, y + GLYPH_HEIGHT))
        foreground = (bytes.fromhex("e6e8eb"), bytes.fromhex("1e2329"))
        actual = bytes(pixels[i:i + 3] in foreground for i in range(0, len(pixels), 3))
        expected = bytes(
            bool(FONT[FONT_HEADER + ord(char) * GLYPH_SIZE + row * GLYPH_STRIDE + column // 8]
                 & (0x80 >> (column % 8)))
            for row in range(GLYPH_HEIGHT)
            for char in text
            for column in range(GLYPH_WIDTH)
        )
        return actual == expected

    def handbook_open(self, screen: bytes) -> bool:
        # Desktop.OpenApplication kaskadiert Editorfenster um 28 px. Window und TextEditorApp bestimmen die Textpositionen.
        for offset in (0, 28, 56):
            x, y = 32 + offset, 80 + offset
            if (self.shows_text(screen, x + 42, y + (40 - GLYPH_HEIGHT) // 2, "Texteditor")
                    and self.shows_text(screen, x + 15, y + 54, "/sys/doc/bedienung.md")
                    and self.shows_text(screen, x + 9, y + 553 - GLYPH_HEIGHT, "Datei geoeffnet.")):
                return True
        return False

    def type(self, line: str, pause: float = 1.0) -> None:
        self.guest.qmp.line(line)
        time.sleep(pause)

    def close_intro(self, account: str) -> None:
        self.park_pointer()
        intro = self.settle(f"{account}-einfuehrung")
        for key in ("tab", "tab", "ret"):
            self.guest.qmp.tap(key)
        self.changed(f"{account}-einfuehrung-geschlossen", intro)
        self.park_pointer()

    def flow(self) -> None:
        guest = self.guest
        self.boot("Desktop ist bereit")
        time.sleep(1)
        guest.login(first=True)
        self.close_intro("admin")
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
        self.close_intro(USER)
        empty = self.settle("bob-desktop")
        guest.qmp.tap("meta_l", hold=0.15)
        time.sleep(0.5)
        guest.qmp.text("Hilfe")
        time.sleep(0.5)
        self.screen("startmenue-hilfe")
        guest.qmp.tap("ret")
        self.park_pointer()
        first = self.settle("hilfe-offen", lambda screen: screen != empty and self.handbook_open(screen))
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
