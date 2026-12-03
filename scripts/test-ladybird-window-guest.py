#!/usr/bin/env python3
"""Prüft Ladybird-Menüstart, Eingabe, Fensterinhalt und Schließen im ZehOS-Gast."""

import argparse
import re
import runpy
import struct
import time
import zlib
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
FRAME_SIZE = (798, 519)
FRAME_MARK = b"ZEHOS_FRAME 798x519 xrgb8888 stride_px="
FRAME_DIMENSIONS = re.compile(rb"ZEHOS_FRAME (\d+)x(\d+) xrgb8888 stride_px=(\d+)")


def save_rgb_png(path: Path, rows) -> None:
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    header = struct.pack(">IIBBBBB", *FRAME_SIZE, 8, 2, 0, 0, 0)
    raw = b"".join(b"\0" + row for row in rows)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
                     + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def visible_reference(reference: Path, scratch: Path, decode) -> Path:
    width, height, rows, bpp, used = decode(reference)
    if width != FRAME_SIZE[0] or height < FRAME_SIZE[1] or used != 3:
        raise ValueError(f"Unerwartetes Linux-Referenzformat: {width}x{height}, {used} Farbkanäle")
    if height == FRAME_SIZE[1]:
        return reference
    content = scratch / "linux-inhalt.png"
    save_rgb_png(content, (b"".join(row[i:i + 3] for i in range(0, width * bpp, bpp))
                           for row in rows[:FRAME_SIZE[1]]))
    return content


def content_origin(picture, background: bytes, size=FRAME_SIZE):
    width, height = size
    # Die erste Zeile von static.html ist eine gleichfarbige Fläche über die gesamte Viewportbreite.
    # Änderungen hinter dem Fenster, etwa am Taskleistenfokus, ändern diesen Ausschnitt nicht.
    stripe = background * width
    for y in range(40, picture.height - height + 1):
        row = picture.row(y, 0, picture.width)
        offset = row.find(stripe)
        if offset < 0:
            continue
        x = (offset + 2) // 3
        if x < 1 or x + width >= picture.width or row[3 * x:3 * (x + width)] != stripe:
            continue
        if picture.at(x - 1, y) == tuple(background) or picture.at(x + width, y) == tuple(background):
            continue
        if picture.row(y - 1, x, x + width) != stripe:
            return x, y
    return None


def close_window(guest, rechner, origin: tuple[int, int]) -> float:
    x, y = origin
    mark = guest.mark()
    started = time.monotonic()
    guest.qmp.click(x + FRAME_SIZE[0] - 18, y - 20, *guest.size)
    ended = rechner.wait_at(guest, "LINUXRUN END exit 0", 5, mark)
    output = rechner.serial_since(guest, mark)
    if "LINUXRUN WINDOW CLOSED" not in output or "LINUXRUN WINDOW SIG" in output or ended - started > 5:
        raise RuntimeError(f"Fenster nicht geordnet innerhalb 5 s beendet ({ended - started:.2f} s)")
    return ended - started


def check_input(guest, picture, run: int) -> None:
    deadline = time.monotonic() + 45
    origin = None
    while time.monotonic() < deadline:
        screen = picture(guest.shot(f"ladybird-formular-{run}"))
        origin = content_origin(screen, b"\xff\xff\xff")
        if origin is not None and screen.at(origin[0] + 42, origin[1] + 40) == (34, 68, 136):
            break
        time.sleep(0.5)
    else:
        raise RuntimeError("Ladybird-Formular wurde nicht sichtbar")

    x, y = origin

    def wait_pixel(test, name: str) -> None:
        until = time.monotonic() + 15
        while time.monotonic() < until:
            frame = picture(guest.shot(f"ladybird-{name}-{run}"))
            if test(frame):
                return
            time.sleep(0.4)
        raise RuntimeError(f"Ladybird-Eingabe ohne sichtbaren Nachweis: {name}")

    def wait_status(color, name: str) -> None:
        wait_pixel(lambda frame: frame.at(x + 42, y + 182) == color, name)

    def scroll(direction: str) -> None:
        guest.qmp.move(x + 500, y + 270, *guest.size)
        for _ in range(3):
            for down in (True, False):
                guest.qmp.command("input-send-event", {
                    "events": [{"type": "btn", "data": {"down": down, "button": f"wheel-{direction}"}}],
                })
            time.sleep(0.15)

    guest.qmp.click(x + 140, y + 130, *guest.size)
    guest.qmp.key("shift", True)
    wait_status((137, 74, 22), "shift-gedrueckt")
    guest.qmp.click(guest.size[0] - 100, guest.size[1] // 2, *guest.size)
    guest.qmp.key("shift", False)
    guest.qmp.click(x + 140, y + 130, *guest.size)
    wait_status((145, 50, 50), "fokus-reset")

    guest.qmp.text("Abc")
    wait_status((37, 85, 164), "formulareingabe")
    scroll("down")
    wait_pixel(lambda frame: any(frame.at(x + 40, row) == (25, 109, 50)
                                 for row in range(y, y + FRAME_SIZE[1])), "rad-ab")
    scroll("up")
    wait_status((37, 85, 164), "rad-auf")
    guest.qmp.click(x + 120, y + 55, *guest.size)
    guest.qmp.move(8, 8, *guest.size)
    print(f"LADYBIRD_INPUT PASS Lauf={run} Formular=Abc Fokusreset=1 Rad=1", flush=True)


def check_navigation(guest, picture, background: bytes, run: int) -> None:
    def wait_screen(check, name: str):
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            frame = picture(guest.shot(f"ladybird-nav-{name}-{run}"))
            if result := check(frame):
                return result
            time.sleep(0.5)
        raise RuntimeError(f"Ladybird-Navigation ohne sichtbaren Nachweis: {name}")

    def chord(modifier: str, key: str) -> None:
        guest.qmp.key(modifier, True)
        try:
            guest.qmp.tap(key)
        finally:
            guest.qmp.key(modifier, False)

    # Der erste Bildmarker kann noch zu einem leeren Dokument gehören.
    def start_origin(frame):
        origin = content_origin(frame, background)
        if origin is not None:
            px, py = origin
            if any(frame.at(px + dx, py + dy) != tuple(background)
                   for dx in (35, 90, 150) for dy in (90, 121, 145, 180)):
                return origin
        return None

    guest.qmp.move(8, 8, *guest.size)
    x, y = wait_screen(start_origin, "start")
    normal = (37, 69, 131)
    changed = (150, 56, 51)
    bar = (18, 41, 63)

    def visible_button(frame, color):
        return frame.at(x + 42, y + 40) == color

    def visible_entry(frame):
        return frame.at(x + 3, y + 3) == bar and any(
            frame.at(x + column, y + row) != bar
            for row in range(6, 20) for column in range(10, 90)
        )

    chord("ctrl", "l")
    wait_screen(visible_entry, "adresszeile")
    guest.qmp.text("abbruch")
    guest.qmp.tap("esc")
    wait_screen(lambda frame: start_origin(frame) == (x, y), "esc")
    guest.qmp.move(8, 8, *guest.size)
    before_move = picture(guest.shot(f"ladybird-nav-zeiger-ausserhalb-{run}"))
    px, py = x + 570, y + 370
    guest.qmp.move(px, py, *guest.size)
    wait_screen(lambda frame: any(frame.row(row, px, px + 18) != before_move.row(row, px, px + 18)
                                  for row in range(py, py + 18)), "zeiger-frei")

    mark = guest.mark()
    guest.qmp.tap("esc")
    guest.wait("Textshell aktiv.", 10, mark)
    guest.desktop()
    wait_screen(lambda frame: start_origin(frame) == (x, y), "desktop-nach-esc")

    chord("ctrl", "l")
    wait_screen(visible_entry, "adresszeile-vor-f4")
    mark = guest.mark()
    guest.qmp.tap("f4")
    guest.wait("Textshell aktiv.", 10, mark)
    guest.desktop()
    wait_screen(lambda frame: start_origin(frame) == (x, y), "desktop-nach-f4")

    chord("ctrl", "l")
    wait_screen(visible_entry, "zweite-adresse")
    guest.qmp.line("file:///usr/lib/ladybird/share/Lagom/ladybird/nav.html")
    wait_screen(lambda frame: visible_button(frame, normal), "enter")
    chord("alt", "left")
    wait_screen(lambda frame: start_origin(frame) == (x, y) and not visible_button(frame, normal), "zurueck")
    chord("alt", "right")
    wait_screen(lambda frame: visible_button(frame, normal), "vor")
    guest.qmp.click(x + 88, y + 55, *guest.size)
    wait_screen(lambda frame: visible_button(frame, changed), "geaendert")
    guest.qmp.tap("f5")
    wait_screen(lambda frame: visible_button(frame, normal), "neu-geladen")
    chord("alt", "left")
    guest.qmp.move(8, 8, *guest.size)


def check_resize(guest, helpers, background: bytes, run: int) -> None:
    picture = helpers["Picture"]
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        screen = picture(guest.shot(f"ladybird-vor-groessenaenderung-{run}"))
        origin = content_origin(screen, background)
        if origin is not None:
            break
        time.sleep(0.5)
    else:
        raise RuntimeError("Ladybird-Fenster vor der Größenänderung fehlt")
    x, y = origin

    def resize(previous, target):
        width, height = previous
        target_width, target_height = target
        guest.qmp.drag(x + width - 1, y + height - 1, x + target_width - 1,
                       y + target_height - 1, *guest.size)
        guest.qmp.move(8, 8, *guest.size)
        until = time.monotonic() + 30
        while time.monotonic() < until:
            frame = picture(guest.shot(f"ladybird-groesse-{target_width}x{target_height}-{run}"))
            if content_origin(frame, background, target) == (x, y):
                return
            time.sleep(0.3)
        raise RuntimeError(f"Kein sichtbarer Ladybird-Inhalt nach Größenänderung auf {target}")

    grown = (958, 615)
    resize(FRAME_SIZE, grown)
    resize(grown, FRAME_SIZE)
    guest.launch("Terminal")
    time.sleep(1)
    guest.pkg("native resolve /usr/bin/ladybird", "v2 resolve usr/lib/ladybird/bin/ladybird-zehos: ladybird ", 30)
    guest.shell()
    guest.pkg("native resolve /usr/bin/ladybird", "v2 resolve usr/lib/ladybird/bin/ladybird-zehos: ladybird ", 30)
    guest.desktop()
    guest.qmp.click(x + 150, y - 20, *guest.size)
    guest.qmp.move(8, 8, *guest.size)


def frame_dimensions(output: str):
    payload = b"".join(bytes.fromhex(value) for value in re.findall(r"LINUXRUN OUT ([0-9A-Fa-f]+)", output))
    return [tuple(map(int, frame.groups())) for frame in FRAME_DIMENSIONS.finditer(payload)]


def check_window(guest, helpers, compare, reference: Path, background: bytes, run: int,
                 *, input_fixture: bool = False, navigation_fixture: bool = False,
                 full_fixture: bool = False) -> None:
    picture = helpers["Picture"]
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", 180, mark)
    guest.wait("LINUXRUN OUT " + FRAME_MARK.hex().upper(), 180, mark)
    output = helpers["rechner"].serial_since(guest, mark)
    payload = b"".join(bytes.fromhex(value) for value in re.findall(r"LINUXRUN OUT ([0-9A-Fa-f]+)", output))
    stride = re.search(FRAME_MARK + rb"(\d+)", payload)
    if not stride or not FRAME_SIZE[0] <= int(stride[1]) <= 4096:
        raise RuntimeError("Kein gueltiger Stride im ersten Frame")

    if input_fixture or full_fixture:
        check_input(guest, picture, run)
    if navigation_fixture or full_fixture:
        check_navigation(guest, picture, background, run)
    if full_fixture:
        check_resize(guest, helpers, background, run)
    if not (input_fixture or navigation_fixture or full_fixture):
        guest.qmp.move(8, 8, *guest.size)
    deadline = time.monotonic() + 45
    result = None
    while time.monotonic() < deadline:
        shot = guest.shot(f"ladybird-{run}")
        frame = picture(shot)
        origin = content_origin(frame, background)
        if origin is not None:
            x, y = origin
            width, height = FRAME_SIZE
            content = guest.work / f"ladybird-inhalt-{run}.png"
            save_rgb_png(content, (frame.row(row, x, x + width) for row in range(y, y + height)))
            result = compare(reference, content)
            if result is not None and result[3] == 0:
                seconds = close_window(guest, helpers["rechner"], origin)
                if full_fixture:
                    frames = frame_dimensions(helpers["rechner"].serial_since(guest, mark))
                    grown = next((i for i, (w, h, stride) in enumerate(frames)
                                  if (w, h) == (958, 615) and w <= stride <= 4096), None)
                    if grown is None or not any((w, h) == FRAME_SIZE and w <= stride <= 4096
                                                for w, h, stride in frames[grown + 1:]):
                        raise RuntimeError(f"Größenwechsel fehlt in präsentierten Bildern: {frames}")
                    print(f"LADYBIRD_RESIZE PASS Lauf={run} Groesse=958x615->798x519 Terminal=1 Textshell=1", flush=True)
                if navigation_fixture or full_fixture:
                    print(f"LADYBIRD_NAV PASS Lauf={run} Enter=1 Esc=1 Zurueck=1 Vor=1 F5=1", flush=True)
                print(f"LADYBIRD_WINDOW PASS Lauf={run} Stride={int(stride[1])} "
                      f"Max-RGB={result[2]} Pixel={result[3]}/{result[4]} Ende={seconds:.2f}s", flush=True)
                return
        time.sleep(2)
    raise RuntimeError(f"Static-Bild weicht ab (Breite, Höhe, Max-RGB, Pixel, Gesamt): {result}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True, help="Linux-Referenz aus dem 798x519-Viewport")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--runs", type=int, default=3)
    fixture = parser.add_mutually_exclusive_group()
    fixture.add_argument("--input-fixture", action="store_true", help="Formular, Fokus, Rad und Link vor dem Bildvergleich")
    fixture.add_argument("--navigation-fixture", action="store_true", help="Adresszeile und Verlauf vor dem Bildvergleich")
    fixture.add_argument("--full-fixture", action="store_true", help="Eingabe, Navigation, Größenänderung und Shell prüfen")
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs muss positiv sein")
    work = args.work.resolve()
    if work.is_relative_to(args.repo.resolve()):
        parser.error("--work darf nicht im Testrepo liegen")
    work.mkdir(parents=True)

    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    reference = visible_reference(args.reference.resolve(), work, png["dekodiere"])
    _, _, rows, bpp, _ = png["dekodiere"](reference)
    background = bytes(rows[0][:3])
    if any(rows[0][i:i + 3] != background for i in range(0, len(rows[0]), bpp)):
        parser.error("Die erste Referenzzeile muss einfarbig sein")
    tools = package_guest["load_tools"]()
    disk = work / "data.qcow2"
    package_guest["create_disk"](args.repo.resolve(), disk)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None, memory="2048M")
    guest = tools.Guest(work, port, "", time.monotonic())
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        packages = package_guest["PACKAGES"] + ("libzehos",)
        guest.pkg("native update --from /data/testrepo", f"Katalog v2 geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "native install --from /data/testrepo ladybird", "v2 installiert:", packages)
        guest.desktop()
        for index in range(1, args.runs + 1):
            check_window(guest, helpers, png["vergleiche"], reference, background, index,
                         input_fixture=args.input_fixture, navigation_fixture=args.navigation_fixture,
                         full_fixture=args.full_fixture)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    raise SystemExit(main())
