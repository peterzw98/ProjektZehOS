#!/usr/bin/env python3
"""Gastprobe der Desktop-Bedienbarkeit (D1, D2, D4, D7) unter QEMU, wiederholbar statt Handlauf (DE, #1074).

Ablauf auf einer leeren Wegwerfplatte mit dem normalen ISO, Admin, 1920 x 1080:
- Win-Tasten (D2): LWin und RWin einzeln oeffnen das Startmenue und schliessen es wieder (Bild gleich der leeren Flaeche).
- Rechtsklick (D4): Menue auf freier Flaeche, Esc schliesst ohne Aktion (Bild gleich vorher); "Terminal oeffnen" oeffnet das Terminal.
- Andocken per Maus (D1): Titelleiste an den linken, rechten und oberen Rand ziehen. Das Bild muss jeweils gleich dem
  sein, das Win+Links, Win+Rechts und Win+Hoch aus dem nicht angedockten Fenster liefern (Maus und Tastatur landen in
  derselben Geometrie). Greifen des angedockten Fensters loest es wieder.
- Win+D zweimal: leere Flaeche, dann dasselbe Bild wie vorher; Win+E und Win+I oeffnen je ein Fenster.
- Meldung und Verlauf (D7): QMP set_link net0 off zeigt unten rechts eine Meldung, die wieder verschwindet; Klick auf die
  Uhr oeffnet den Verlauf, Esc schliesst ihn (Bild gleich vorher); set_link on bringt die Verbunden-Meldung.
Danach shutdown ueber die Textshell; das serielle Protokoll darf keine Error-Zeile enthalten.

Bilder und Protokolle bleiben unter .tools/desktop-usability-guest/<zufaellig>/. Nicht abgedeckt (Handlauf): Texte in
Menues und Meldungen (nur Bildvergleich), 1024 x 768, Nicht-Admin, Vollbild (F11), VMware.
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

# shortcut: Geometrie nur fuer 1920 x 1080 mit Schrift 16 x 32 (Standard von -vga std); fuer 1024 x 768 hier ableiten.
SIZE = (1920, 1080)
GLYPH_HEIGHT = 32
# UiPopupMenu: Zeile GlyphHeight + 20, Rand 4; Eintraege auf freier Flaeche (Desktop.Context.cs).
ROW, PADDING = GLYPH_HEIGHT + 20, 4
FREE_MENU = ["Hintergrund aendern", "Einstellungen", "Terminal oeffnen"]
# Desktop.cs ClockWidth = 5 * GlyphWidth + 32; DesktopNotices: Kasten 360 breit, Rand 16, unten rechts ueber der Leiste.
CLOCK_WIDTH = 5 * 16 + 32
NOTICE_BOX = (SIZE[0] - 400, SIZE[1] - base.BAR_HEIGHT - 300, SIZE[0], SIZE[1] - base.BAR_HEIGHT)


class Usability(base.Run):
    def button(self, name: str, x: int, y: int) -> None:
        self.guest.qmp.move(x, y, *self.guest.size)
        time.sleep(0.2)
        for down in (True, False):
            self.guest.qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": name}}]})
            time.sleep(0.1)

    def drag(self, x: int, y: int, to_x: int, to_y: int) -> None:
        """Zieht in zehn Schritten; ein Sprung waere fuer den Fenstermanager kein Ziehen ueber den Rand."""
        qmp, size = self.guest.qmp, self.guest.size
        qmp.move(x, y, *size)
        time.sleep(0.2)
        qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": True, "button": "left"}}]})
        for step in range(1, 11):
            time.sleep(0.05)
            qmp.move(x + (to_x - x) * step // 10, y + (to_y - y) * step // 10, *size)
        time.sleep(0.3)
        qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": False, "button": "left"}}]})
        time.sleep(0.3)

    def win(self, *keys: str, right: bool = False) -> None:
        self.guest.qmp.tap("meta_r" if right else "meta_l", *keys, hold=0.15)
        time.sleep(0.3)

    def same(self, name: str, expected: bytes, timeout: float = 30) -> bytes:
        """Wartet, bis der Ausschnitt gleich expected ist.

        Takt 0,37 s statt settle (1 s): Der Terminal-Cursor blinkt mit 500 ms; ein Vielfaches davon traefe immer dieselbe Phase.
        """
        self.park_pointer()
        deadline = time.monotonic() + timeout
        while (current := self.screen(name, keep=False)) != expected:
            if time.monotonic() > deadline:
                self.guest.shot(name)
                raise AssertionError(f"{name}: Bild weicht vom erwarteten ab")
            time.sleep(0.37)
        self.guest.shot(name)
        return current

    def new(self, name: str, previous: bytes, timeout: float = 30) -> bytes:
        self.park_pointer()
        return self.changed(name, previous, timeout)

    def usability_flow(self) -> None:
        guest = self.guest
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.screen("boot")
        if guest.size != SIZE:
            raise AssertionError(f"Aufloesung {guest.size}, das Skript kennt nur {SIZE}")
        guest.login(first=True)
        self.park_pointer()
        intro = self.settle("einfuehrung")
        for key in ("tab", "tab", "ret"):
            guest.qmp.tap(key)
        self.changed("einfuehrung-geschlossen", intro)
        empty = self.same("arbeitsflaeche", self.settle("arbeitsflaeche-roh"))

        # D2: Win allein schaltet das Startmenue um.
        for right in (False, True):
            name = "rwin" if right else "lwin"
            self.win(right=right)
            self.new(f"{name}-menue", empty)
            self.win(right=right)
            self.same(f"{name}-zu", empty)
        guest.log("Win-Tasten ok")

        # D4: Rechtsklick auf freie Flaeche (rechts oben: keine Desktopsymbole), Esc ohne Aktion, dann "Terminal oeffnen".
        x, y = SIZE[0] - 500, 200
        self.button("right", x, y)
        self.new("kontext-frei", empty)
        guest.qmp.tap("esc")
        self.same("kontext-esc", empty)
        self.button("right", x, y)
        self.new("kontext-wieder", empty)
        # Das Menue oeffnet bei (x, y); rechts ist genug Platz, also wird es nicht verschoben.
        self.button("left", x + 40, y + PADDING + FREE_MENU.index("Terminal oeffnen") * ROW + ROW // 2)
        title = (116, 116, 136, 148)
        self.park_pointer()
        terminal = self.settle("kontext-terminal", lambda current: self.patch(current, title) != self.patch(empty, title))
        guest.log("Rechtsklickmenue ok")

        # D1: Maus gegen Tastatur. Terminal liegt bei 112/112; gegriffen wird die Titelleiste links.
        grab = (300, 132)
        for edge, target, keys in (("links", (0, 500), ("left",)), ("rechts", (SIZE[0] - 1, 500), ("right",))):
            self.drag(*grab, *target)
            by_mouse = self.new(f"andocken-{edge}-maus", terminal)
            # Angedocktes Fenster greifen loest es (alte Groesse unter dem Zeiger), dann per Tastatur andocken.
            docked_title = (200 if edge == "links" else SIZE[0] // 2 + 200, 20)
            self.drag(*docked_title, 600, 300)
            self.new(f"andocken-{edge}-geloest", by_mouse)
            self.win(*keys)
            self.same(f"andocken-{edge}-tasten", by_mouse)
            self.win("down")
            # Win+Runter stellt die Lage vor dem Andocken her (RestoreBounds): die Titelleiste liegt unter 600/300.
            terminal = self.new(f"andocken-{edge}-zurueck", by_mouse)
            grab = (600, 300)
        self.drag(*grab, SIZE[0] // 2, 0)
        maximized = self.new("maximiert-maus", terminal)
        # Wiederhergestellt wird die Lage beim Loslassen oben (das Fenster folgt dem Zeiger), nicht die vor dem Ziehen.
        self.win("down")
        terminal = self.new("maximiert-zurueck", maximized)
        self.win("up")
        self.same("maximiert-tasten", maximized)
        self.win("down")
        self.same("wiederhergestellt", terminal)
        guest.log("Andocken per Maus ok")

        # D2: Win+D zeigt die Flaeche und wieder zurueck; Win+E und Win+I oeffnen je ein Fenster.
        self.win("d")
        self.same("win-d", empty)
        self.win("d")
        self.same("win-d-zurueck", terminal)
        self.win("e")
        files = self.new("win-e", terminal)
        self.win("i")
        windows = self.new("win-i", files)
        guest.log("Win-Kuerzel ok")

        # D7: Meldung beim Verbindungsverlust, Verlauf ueber die Uhr.
        notice = lambda image: self.patch(image, NOTICE_BOX)
        guest.qmp.command("set_link", {"name": "net0", "up": False})
        self.park_pointer()
        self.settle("meldung", lambda current: notice(current) != notice(windows), 30)
        self.settle("meldung-weg", lambda current: notice(current) == notice(windows), 30)
        self.button("left", SIZE[0] - CLOCK_WIDTH + 50, SIZE[1] - 28)
        history = self.new("verlauf", windows)
        guest.qmp.tap("esc")
        self.same("verlauf-esc", windows)
        guest.qmp.command("set_link", {"name": "net0", "up": True})
        self.park_pointer()
        # Neue Adresse per DHCP; je nach Abfrage der Netzwerkkarte dauert das.
        self.settle("meldung-verbunden", lambda current: notice(current) != notice(windows), 90)
        self.settle("meldung-verbunden-weg", lambda current: notice(current) == notice(windows), 30)
        self.button("left", SIZE[0] - CLOCK_WIDTH + 50, SIZE[1] - 28)
        if self.new("verlauf-zwei", windows) == history:
            raise AssertionError("Verlauf zeigt nach der zweiten Meldung dasselbe Bild")
        guest.qmp.tap("esc")
        self.same("verlauf-zwei-esc", windows)
        guest.log("Meldung und Verlauf ok")

        self.shutdown_from_textshell(lambda: guest.shell("shutdown"))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm", "whpx"], default="kvm")
    parser.add_argument("--boot-timeout", type=float, default=300, help="Sekunden bis zur Bootmarke")
    args = parser.parse_args()
    iso = args.iso.resolve()
    if not iso.is_file():
        parser.error(f"ISO nicht gefunden: {iso}")
    work = ROOT / ".tools/desktop-usability-guest" / uuid.uuid4().hex[:12]
    (work / "empty").mkdir(parents=True)
    disk = work / "data.qcow2"
    tools.create_disk(work / "empty", disk)
    current = Usability(work, lambda port: tools.start_qemu(iso, disk, work, port, args.accel, None), args.boot_timeout)
    try:
        current.usability_flow()
        errors = base.unexpected_errors(current.serial(), False)
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        current.guest.log("fertig")
        return 0
    except BaseException:
        current.failed()
        for line in base.error_lines(current.serial()):
            print(line, flush=True)
        raise
    finally:
        current.stop()
        disk.unlink(missing_ok=True)
        print(f"Bilder und Log: {work}", flush=True)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (AssertionError, TimeoutError, RuntimeError) as error:
        sys.exit(f"FEHLSCHLAG: {error}")
