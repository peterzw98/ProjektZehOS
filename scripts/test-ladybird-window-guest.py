#!/usr/bin/env python3
"""Prüft Ladybird-Menüstart, Leiste, Eingabe, Fensterinhalt und Schließen im ZehOS-Gast."""

import argparse
import hashlib
import re
import runpy
import struct
import time
import zlib
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
# Fensterinhalt (ZEHOS_FRAME): Leiste oben, darunter die Seite.
FRAME_SIZE = (798, 519)
FRAME_MARK = b"ZEHOS_FRAME 798x519 xrgb8888 stride_px="
FRAME_DIMENSIONS = re.compile(rb"ZEHOS_FRAME (\d+)x(\d+) xrgb8888 stride_px=(\d+)")
GROWN_SIZE = (958, 615)

# Fensterraster aus Plan 2026-12-02-ladybird-n7b-oberflaeche.md: (Werkzeugleiste ab, Seite ab).
CHROME_LEVELS = {"P1": (0, 44), "P2": (40, 84), "P3": (40, 116)}
TOOLBAR_HEIGHT = 44
# Helles Leistenthema (ChromeBar.h, light_theme): Leiste, Trennlinie, Akzent (Ring der offenen Zeile, Ladebalken).
BAR = (255, 255, 255)
LINE = (211, 217, 224)
ACCENT = (10, 95, 208)
# Knopfmitten im Fenster: Zurück, Vor, Neu laden (je 32 x 32 ab x 8, 44, 80, y = Werkzeugleiste + 6).
BUTTON_X = {"zurueck": 24, "vor": 60, "neu-laden": 96}
FIELD_X = 400
# Seiten der K5-Bildprobe; alle öffnet die Probe über die Adresszeile (die Startseite ist seit E3 zehos-start.html).
PAGES = ("static", "css", "js", "img")
PAGE_URL = "file:///usr/lib/ladybird/share/Lagom/ladybird/{}.html"
START_BACKGROUND = b"\xff\xff\xff"
OPEN_PAGE_ATTEMPTS = 3
OPEN_PAGE_WAIT = 20
KLICK_PAGE = "file:///usr/lib/ladybird/share/Lagom/ladybird/klick.html"
KLICK_OK = (30, 122, 60)
# WindowManager.cs (PointerDown): Die unteren 5 Fensterzeilen sind Rand für die Größenänderung; davon
# gehören 4 zum Inhalt (ContentHeight endet eine Zeile über dem Fensterrand). Diese Zeilen erreichen
# die App nur im maximierten Fenster. Die tiefste klickbare Seitenzeile liegt deshalb 4 Zeilen höher.
RESIZE_ROWS_IN_CONTENT = 4


# Titelklick am linken Titelrand: Gestaffelte Terminals verdecken das Fenster bis auf wenige Pixel, x+30 traf das Terminal.
TITLE_CLICK_X = 8


class Chrome:
    """Lage der Leiste für eine Ausbaustufe; Koordinaten relativ zum Fensterinhalt."""

    def __init__(self, level: str):
        self.level = level
        self.toolbar, self.page = CHROME_LEVELS[level]

    def page_size(self, window=FRAME_SIZE):
        return window[0], window[1] - self.page

    def window(self, origin):
        """Fensterursprung aus dem Seitenursprung."""
        return origin[0], origin[1] - self.page

    def toolbar_ok(self, picture, x: int, y: int, width: int) -> bool:
        """Rechte Spalte der Werkzeugleiste: Leistenfarbe, unten Trennlinie oder Ladebalken."""
        right = x + width - 1
        top = y - self.page + self.toolbar
        if top < 0:
            return False
        if any(picture.at(right, top + row) != BAR for row in range(TOOLBAR_HEIGHT - 2)):
            return False
        return picture.at(right, top + TOOLBAR_HEIGHT - 1) in (LINE, ACCENT)


def near(colour, expected, tolerance: int = 8) -> bool:
    return all(abs(a - b) <= tolerance for a, b in zip(colour, expected))


def save_rgb_png(path: Path, rows, size=FRAME_SIZE) -> None:
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    header = struct.pack(">IIBBBBB", *size, 8, 2, 0, 0, 0)
    raw = b"".join(b"\0" + row for row in rows)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
                     + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def visible_reference(reference: Path, scratch: Path, decode, size) -> Path:
    width, height, rows, bpp, used = decode(reference)
    if width != size[0] or height < size[1] or used != 3:
        raise ValueError(f"Unerwartetes Linux-Referenzformat: {width}x{height}, {used} Farbkanäle")
    if height == size[1]:
        return reference
    content = scratch / "linux-inhalt.png"
    save_rgb_png(content, (b"".join(row[i:i + 3] for i in range(0, width * bpp, bpp))
                           for row in rows[:size[1]]), size)
    return content


def content_origin(picture, background: bytes, chrome: Chrome, window=FRAME_SIZE):
    """Ursprung der Seite (unter der Leiste) auf dem Bildschirm oder None."""
    width, height = chrome.page_size(window)
    # Die erste Zeile von static.html ist eine gleichfarbige Fläche über die gesamte Viewportbreite.
    # Änderungen hinter dem Fenster, etwa am Taskleistenfokus, ändern diesen Ausschnitt nicht.
    # Das helle Leistenthema ist oben ebenfalls weiß; erst die Werkzeugleiste darüber macht den Treffer zur Seite.
    stripe = background * width
    for y in range(40 + chrome.page, picture.height - height + 1):
        row = picture.row(y, 0, picture.width)
        offset = row.find(stripe)
        if offset < 0:
            continue
        x = (offset + 2) // 3
        if x < 1 or x + width >= picture.width or row[3 * x:3 * (x + width)] != stripe:
            continue
        if picture.at(x - 1, y) == tuple(background) or picture.at(x + width, y) == tuple(background):
            continue
        if picture.row(y - 1, x, x + width) != stripe and chrome.toolbar_ok(picture, x, y, width):
            return x, y
    return None


def close_terminal(guest) -> None:
    """Schliesst das nach F4 fokussierte Terminal; gestaffelte Terminals (Kaskade) verdecken sonst das Ladybird-Fenster (content_origin=None)."""
    guest.qmp.line("exit")
    time.sleep(1)
    guest.qmp.move(8, 8, *guest.size)


def close_limit_for(accel: str, override: float | None) -> float:
    """Frist von WINDOW CLOSED bis LINUXRUN END (Hostzeit): KVM/WHPX 5 s (N6-E1), TCG 15 s (Emulation), --close-limit hat Vorrang."""
    if override is not None:
        return override
    return 15.0 if accel == "tcg" else 5.0


def close_window(guest, rechner, origin: tuple[int, int], chrome: Chrome, limit: float = 5.0) -> float:
    x, y = chrome.window(origin)
    mark = guest.mark()
    started = time.monotonic()
    guest.qmp.click(x + FRAME_SIZE[0] - 18, y - 20, *guest.size)
    try:
        closed = rechner.wait_at(guest, "LINUXRUN WINDOW CLOSED", limit, mark)
    except TimeoutError:
        raise RuntimeError(f"LINUXRUN WINDOW CLOSED fehlt nach {limit:.0f} s")
    try:
        ended = rechner.wait_at(guest, "LINUXRUN END exit 0", limit, mark)
    except TimeoutError:
        ended = None
    output = rechner.serial_since(guest, mark)
    sigterm = "LINUXRUN WINDOW SIGTERM" in output
    if ended is None:
        raise RuntimeError(f"Kein LINUXRUN END exit 0 {limit:.0f} s nach WINDOW CLOSED (SIGTERM {'ja' if sigterm else 'nein'})")
    gap = ended - closed
    ticks = round(gap * 10)  # Abfragetakt 100 ms
    print(f"LADYBIRD_CLOSE Frist={limit:.0f}s CLOSED->END={gap:.2f}s Ticks={ticks} SIGTERM={'ja' if sigterm else 'nein'}", flush=True)
    if "LINUXRUN WINDOW SIG" in output or gap > limit or (limit <= 5.0 and ended - started > 5):
        raise RuntimeError(f"Fenster nicht geordnet innerhalb {limit:.0f} s beendet "
                           f"(CLOSED->END {gap:.2f} s, {ticks} Ticks, SIGTERM {'ja' if sigterm else 'nein'})")
    return ended - started


def check_input(guest, picture, chrome: Chrome, run: int) -> None:
    deadline = time.monotonic() + 45
    origin = None
    while time.monotonic() < deadline:
        screen = picture(guest.shot(f"ladybird-formular-{run}"))
        origin = content_origin(screen, b"\xff\xff\xff", chrome)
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
                                 for row in range(y, y + chrome.page_size()[1])), "rad-ab")
    scroll("up")
    wait_status((37, 85, 164), "rad-auf")
    guest.qmp.click(x + 120, y + 55, *guest.size)
    guest.qmp.move(8, 8, *guest.size)
    print(f"LADYBIRD_INPUT PASS Lauf={run} Formular=Abc Fokusreset=1 Rad=1", flush=True)


def check_navigation(guest, picture, background: bytes, chrome: Chrome, run: int) -> None:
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
        origin = content_origin(frame, background, chrome)
        if origin is not None:
            px, py = origin
            if any(frame.at(px + dx, py + dy) != tuple(background)
                   for dx in (35, 90, 150) for dy in (90, 121, 145, 180)):
                return origin
        return None

    guest.qmp.move(8, 8, *guest.size)
    x, y = wait_screen(start_origin, "start")
    wx, wy = chrome.window((x, y))
    toolbar = wy + chrome.toolbar
    normal = (37, 69, 131)
    changed = (150, 56, 51)

    def visible_button(frame, color):
        return frame.at(x + 42, y + 40) == color

    # Offene Zeile: 2-px-Ring in Akzentfarbe um das Adressfeld (Feld ab y 6, Ring y 4-5).
    def editing(frame) -> bool:
        return near(frame.at(wx + FIELD_X, toolbar + 5), ACCENT)

    def closed(frame) -> bool:
        return frame.at(wx + FIELD_X, toolbar + 5) == BAR

    # Aktive Knöpfe zeichnen ihr Symbol in Textfarbe, inaktive in der hellen Linienfarbe.
    def enabled(frame, button: str) -> bool:
        left, top = wx + BUTTON_X[button] - 8, toolbar + 14
        return min(sum(frame.at(left + dx, top + dy)) for dx in range(16) for dy in range(16)) < 300

    def start_shown(frame) -> bool:
        return start_origin(frame) == (x, y) and closed(frame)

    def nav_shown(frame, color=normal) -> bool:
        return visible_button(frame, color) and closed(frame)

    def press(button: str) -> None:
        guest.qmp.click(wx + BUTTON_X[button], toolbar + 22, *guest.size)
        guest.qmp.move(8, 8, *guest.size)

    chord("ctrl", "l")
    wait_screen(editing, "adresszeile")
    guest.qmp.text("abbruch")
    guest.qmp.tap("esc")
    wait_screen(start_shown, "esc")

    guest.qmp.click(wx + FIELD_X, toolbar + 22, *guest.size)
    wait_screen(editing, "feldklick")
    guest.qmp.tap("esc")
    wait_screen(start_shown, "feldklick-esc")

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
    wait_screen(start_shown, "desktop-nach-esc")

    chord("ctrl", "l")
    wait_screen(editing, "adresszeile-vor-f4")
    mark = guest.mark()
    guest.qmp.tap("f4")
    guest.wait("Textshell aktiv.", 10, mark)
    guest.desktop()
    # Fokusverlust schließt die offene Zeile (Plan: Zeigerfang nur bei offener Zeile).
    wait_screen(start_shown, "desktop-nach-f4")

    chord("ctrl", "l")
    wait_screen(editing, "zweite-adresse")
    guest.qmp.line("file:///usr/lib/ladybird/share/Lagom/ladybird/nav.html")
    wait_screen(lambda frame: nav_shown(frame) and enabled(frame, "zurueck") and not enabled(frame, "vor"),
                "enter")
    chord("alt", "left")
    wait_screen(lambda frame: start_shown(frame) and not visible_button(frame, normal)
                and enabled(frame, "vor"), "zurueck")
    chord("alt", "right")
    wait_screen(nav_shown, "vor")
    guest.qmp.click(x + 88, y + 55, *guest.size)
    wait_screen(lambda frame: nav_shown(frame, changed), "geaendert")
    guest.qmp.tap("f5")
    wait_screen(nav_shown, "neu-geladen")

    # Dieselben Schritte über die Knöpfe der Leiste an den Rasterpunkten.
    press("zurueck")
    wait_screen(lambda frame: start_shown(frame) and not visible_button(frame, normal)
                and enabled(frame, "vor"), "klick-zurueck")
    press("vor")
    wait_screen(lambda frame: nav_shown(frame) and not enabled(frame, "vor"), "klick-vor")
    guest.qmp.click(x + 88, y + 55, *guest.size)
    wait_screen(lambda frame: nav_shown(frame, changed), "klick-geaendert")
    press("neu-laden")
    wait_screen(nav_shown, "klick-neu-geladen")
    chord("alt", "left")
    wait_screen(start_shown, "zurueck-zum-start")
    print(f"LADYBIRD_CHROME PASS Lauf={run} Stufe={chrome.level} Feldklick=1 Fokusverlust=1 "
          f"Klick-Zurueck=1 Klick-Vor=1 Klick-Neuladen=1", flush=True)

    # Ein Klick in die erste und die tiefste klickbare Fensterzeile der Seite kommt als Seitenzeile 0
    # und als dieselbe Seitenzeile an (unter ihr liegt der Rand für die Größenänderung).
    width, height = chrome.page_size()
    chord("ctrl", "l")
    wait_screen(editing, "klickseite-adresse")
    bottom = height - 1 - RESIZE_ROWS_IN_CONTENT
    guest.qmp.line(f"{KLICK_PAGE}?breite={width}&hoehe={height}&x={FIELD_X}&unten={bottom}")

    def box(name: str, top: int):
        def shown(frame):
            return closed(frame) and frame.at(x + 240, y + top + 24) == KLICK_OK
        try:
            wait_screen(shown, f"klickseite-{name}")
        except RuntimeError:
            frame = picture(guest.shot(f"ladybird-nav-klickseite-{name}-fehler-{run}"))
            raise RuntimeError(f"Klickprobe {name}: Feld {frame.at(x + 240, y + top + 24)} statt {KLICK_OK}") from None

    box("viewport", 32)
    guest.qmp.click(wx + FIELD_X, wy + chrome.page, *guest.size)
    box("zeile-0", 96)
    guest.qmp.click(wx + FIELD_X, wy + chrome.page + bottom, *guest.size)
    box("letzte-zeile", 160)
    guest.qmp.move(8, 8, *guest.size)
    chord("alt", "left")
    wait_screen(start_shown, "nach-klickseite")
    print(f"LADYBIRD_KLICK PASS Lauf={run} Seite={width}x{height} Fensterzeile={chrome.page}->0 "
          f"Fensterzeile={chrome.page + bottom}->{bottom}", flush=True)
    guest.qmp.move(8, 8, *guest.size)


def check_resize(guest, helpers, background: bytes, chrome: Chrome, run: int) -> None:
    picture = helpers["Picture"]
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        screen = picture(guest.shot(f"ladybird-vor-groessenaenderung-{run}"))
        origin = content_origin(screen, background, chrome)
        if origin is not None:
            break
        time.sleep(0.5)
    else:
        raise RuntimeError("Ladybird-Fenster vor der Größenänderung fehlt")
    x, y = chrome.window(origin)

    def resize(previous, target):
        width, height = previous
        target_width, target_height = target
        guest.qmp.drag(x + width - 1, y + height - 1, x + target_width - 1,
                       y + target_height - 1, *guest.size)
        guest.qmp.move(8, 8, *guest.size)
        until = time.monotonic() + 30
        while time.monotonic() < until:
            frame = picture(guest.shot(f"ladybird-groesse-{target_width}x{target_height}-{run}"))
            if content_origin(frame, background, chrome, target) == origin:
                return
            time.sleep(0.3)
        raise RuntimeError(f"Kein sichtbarer Ladybird-Inhalt nach Größenänderung auf {target}")

    resize(FRAME_SIZE, GROWN_SIZE)
    resize(GROWN_SIZE, FRAME_SIZE)
    guest.launch("Terminal")
    time.sleep(1)
    guest.pkg("native resolve /usr/bin/ladybird", "v2 resolve usr/lib/ladybird/bin/ladybird-zehos: ladybird ", 30)
    guest.shell()
    guest.pkg("native resolve /usr/bin/ladybird", "v2 resolve usr/lib/ladybird/bin/ladybird-zehos: ladybird ", 30)
    guest.desktop()
    guest.qmp.click(x + TITLE_CLICK_X, y - 20, *guest.size)
    guest.qmp.move(8, 8, *guest.size)


def frame_dimensions(output: str):
    payload = b"".join(bytes.fromhex(value) for value in re.findall(r"LINUXRUN OUT ([0-9A-Fa-f]+)", output))
    return [tuple(map(int, frame.groups())) for frame in FRAME_DIMENSIONS.finditer(payload)]


def bar_image(frame, origin, chrome: Chrome, path: Path) -> Path:
    """Werkzeugleiste (Fensterbreite x 44) aus dem Bildschirmfoto als PNG."""
    x, y = chrome.window(origin)
    top = y + chrome.toolbar
    save_rgb_png(path, (frame.row(row, x, x + FRAME_SIZE[0]) for row in range(top, top + TOOLBAR_HEIGHT)),
                 (FRAME_SIZE[0], TOOLBAR_HEIGHT))
    return path


def open_page(guest, picture, chrome: Chrome, run: int, page: str):
    """Öffnet static/css/js/img über die Adresszeile und liefert den Seitenursprung der (weißen) Startseite.

    Die Seiten haben keine einfarbige erste Zeile; der Ursprung kommt deshalb von der Startseite und bleibt fest."""
    guest.qmp.move(8, 8, *guest.size)
    deadline = time.monotonic() + 45
    origin = None
    while origin is None and time.monotonic() < deadline:
        origin = content_origin(picture(guest.shot(f"ladybird-start-{run}")), START_BACKGROUND, chrome)
        if origin is None:
            time.sleep(1)
    if origin is None:
        raise RuntimeError("Startseite vor dem Seitenwechsel nicht sichtbar")
    # Strg+L greift unter TCG nicht immer: nach der Eingabe warten und pruefen, ob die weisse Startseite
    # verschwunden ist; sonst Fokus auf die Adresszeile erneut setzen (bis zu 3 Versuche).
    for attempt in range(1, OPEN_PAGE_ATTEMPTS + 1):
        guest.qmp.move(8, 8, *guest.size)
        guest.qmp.key("ctrl", True)
        try:
            guest.qmp.tap("l")
        finally:
            guest.qmp.key("ctrl", False)
        time.sleep(1)
        guest.qmp.line(PAGE_URL.format(page))
        until = time.monotonic() + OPEN_PAGE_WAIT
        while time.monotonic() < until:
            time.sleep(1)
            frame = picture(guest.shot(f"ladybird-seite-{run}-{attempt}"))
            if content_origin(frame, START_BACKGROUND, chrome) is None:
                return origin
        print(f"open_page: Seitenwechsel nach Versuch {attempt} nicht sichtbar", flush=True)
    return origin


def check_window(guest, helpers, compare, reference: Path, background: bytes, chrome: Chrome, run: int,
                 *, bar_reference: Path | None = None, input_fixture: bool = False,
                 navigation_fixture: bool = False, full_fixture: bool = False, page: str = "static",
                 close_limit: float = 5.0) -> None:
    picture = helpers["Picture"]
    close_terminal(guest)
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
        check_input(guest, picture, chrome, run)
    if navigation_fixture or full_fixture:
        check_navigation(guest, picture, background, chrome, run)
    if full_fixture:
        check_resize(guest, helpers, background, chrome, run)
        # Nach check_resize steht ein Terminal/die Textshell vorn: Ladybird-Fenster per Titelklick nach vorn holen (Fokus fuer close_window).
        frame = picture(guest.shot(f"ladybird-vorn-{run}"))
        front = content_origin(frame, background, chrome)
        if front is not None:
            fx, fy = chrome.window(front)
            guest.qmp.click(fx + TITLE_CLICK_X, fy - 20, *guest.size)
            guest.qmp.move(8, 8, *guest.size)
    if not (input_fixture or navigation_fixture or full_fixture):
        guest.qmp.move(8, 8, *guest.size)
    deadline = time.monotonic() + 45
    result = bar = None
    fixed_origin = None if (input_fixture or navigation_fixture or full_fixture) else open_page(guest, picture, chrome, run, page)
    if fixed_origin:
        deadline = time.monotonic() + 45
    while time.monotonic() < deadline:
        shot = guest.shot(f"ladybird-{run}")
        frame = picture(shot)
        origin = fixed_origin or content_origin(frame, background, chrome)
        if origin is not None:
            x, y = origin
            width, height = chrome.page_size()
            content = guest.work / f"ladybird-inhalt-{run}.png"
            save_rgb_png(content, (frame.row(row, x, x + width) for row in range(y, y + height)), (width, height))
            result = compare(reference, content)
            leiste = bar_image(frame, origin, chrome, guest.work / f"ladybird-leiste-{run}.png")
            # Leistenbild gegen die Referenz aus dem Gast: höchstens 1 je Kanal (png-compare, Toleranz 1).
            bar = compare(bar_reference, leiste) if bar_reference else None
            if result is not None and result[3] == 0 and (bar_reference is None or (bar is not None and bar[3] == 0)):
                digest = hashlib.sha256(leiste.read_bytes()).hexdigest()
                seconds = close_window(guest, helpers["rechner"], origin, chrome, close_limit)
                if full_fixture:
                    frames = frame_dimensions(helpers["rechner"].serial_since(guest, mark))
                    grown = next((i for i, (w, h, stride) in enumerate(frames)
                                  if (w, h) == GROWN_SIZE and w <= stride <= 4096), None)
                    if grown is None or not any((w, h) == FRAME_SIZE and w <= stride <= 4096
                                                for w, h, stride in frames[grown + 1:]):
                        raise RuntimeError(f"Größenwechsel fehlt in präsentierten Bildern: {frames}")
                    print(f"LADYBIRD_RESIZE PASS Lauf={run} Groesse=958x615->798x519 Terminal=1 Textshell=1", flush=True)
                if navigation_fixture or full_fixture:
                    print(f"LADYBIRD_NAV PASS Lauf={run} Enter=1 Esc=1 Zurueck=1 Vor=1 F5=1", flush=True)
                leiste_text = (f"Referenz Max-RGB={bar[2]} Pixel={bar[3]}/{bar[4]}" if bar_reference
                               else "ohne Referenz")
                print(f"LADYBIRD_BAR PASS Lauf={run} Stufe={chrome.level} {leiste_text} SHA256={digest} "
                      f"Bild={leiste}", flush=True)
                print(f"LADYBIRD_WINDOW PASS Lauf={run} Stride={int(stride[1])} "
                      f"Max-RGB={result[2]} Pixel={result[3]}/{result[4]} Ende={seconds:.2f}s", flush=True)
                return
        time.sleep(2)
    raise RuntimeError(f"Static-Bild oder Leiste weicht ab (Breite, Höhe, Max-RGB, Pixel, Gesamt): "
                       f"Seite {result}, Leiste {bar}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True,
                        help="Linux-Referenz derselben Seite, mindestens so hoch wie die Seite (P1: 798x475)")
    parser.add_argument("--page", choices=PAGES, default="static",
                        help="Seite im Fenster (K5); --reference muss dieselbe Seite zeigen")
    parser.add_argument("--chrome", choices=sorted(CHROME_LEVELS), default="P1",
                        help="Ausbaustufe der Leiste (Fensterraster im N7b-Plan)")
    parser.add_argument("--bar-reference", type=Path,
                        help="Leistenbild aus einem abgenommenen Gastlauf (Fensterbreite x 44); ohne Angabe nur SHA-256")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--close-limit", type=float, default=None,
                        help="Frist WINDOW CLOSED -> LINUXRUN END in s (Hostzeit); ohne Angabe 5 (kvm/whpx) bzw. 15 (tcg)")
    fixture = parser.add_mutually_exclusive_group()
    fixture.add_argument("--input-fixture", action="store_true", help="Formular, Fokus, Rad und Link vor dem Bildvergleich")
    fixture.add_argument("--navigation-fixture", action="store_true", help="Adresszeile und Verlauf vor dem Bildvergleich")
    fixture.add_argument("--full-fixture", action="store_true", help="Eingabe, Navigation, Größenänderung und Shell prüfen")
    args = parser.parse_args()
    if args.page != "static" and (args.input_fixture or args.navigation_fixture or args.full_fixture):
        parser.error("--page gilt nur ohne Fixture-Schalter")
    if args.runs < 1:
        parser.error("--runs muss positiv sein")
    work = args.work.resolve()
    if work.is_relative_to(args.repo.resolve()):
        parser.error("--work darf nicht im Testrepo liegen")
    work.mkdir(parents=True)

    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    chrome = Chrome(args.chrome)
    reference = visible_reference(args.reference.resolve(), work, png["dekodiere"], chrome.page_size())
    bar_reference = args.bar_reference.resolve() if args.bar_reference else None
    _, _, rows, bpp, _ = png["dekodiere"](reference)
    background = bytes(rows[0][:3])
    if args.page == "static" and any(rows[0][i:i + 3] != background for i in range(0, len(rows[0]), bpp)):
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
            check_window(guest, helpers, png["vergleiche"], reference, background, chrome, index,
                         bar_reference=bar_reference, input_fixture=args.input_fixture,
                         navigation_fixture=args.navigation_fixture, full_fixture=args.full_fixture, page=args.page,
                         close_limit=close_limit_for(args.accel, args.close_limit))
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    raise SystemExit(main())
