#!/usr/bin/env python3
"""Gastprobe N7-B Paket 1 (#831): Zoom (Strg+Plus/Minus/0, Pille), Dunkel-Schalter, Mittelklick neuer Tab.

Braucht ISO mit -p:ZehOSLinuxRun=true und ein Testrepo mit --with-frontend (link.html), Referenz wie test-ladybird-window-guest.py.
Prüft im P3-Fenster der Startseite static.html: 100 % pixelgleich zur Linux-Referenz, Zoom 150 % (Überschrift 1,4- bis 1,6-fach hoch,
Pille in der Leiste), Strg+0 und Pillenklick stellen das 100-%-Bild exakt wieder her, Strg+Umschalt+D färbt die Leiste dunkel und zurück,
Mittelklick auf einen Link legt einen Tab an (Tableiste ändert sich, Seite bleibt).
"""

import argparse
import runpy
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
LINK_URL = "file:///usr/lib/ladybird/share/Lagom/ladybird/link.html"
PLUS, MINUS = "bracket_right", "slash"  # deutsches Layout des Gasts (guest_keys.py)
PILL = (690, 62)  # Mitte der Zoom-Pille im 798 px breiten P3-Fenster (rechts daneben liegt der Lesezeichenstern)
LINK = (100, 56)  # Mitte des Links in link.html, relativ zur Seite


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True, help="Linux-Screenshot von static.html (wie test-ladybird-window-guest.py)")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    args = parser.parse_args()
    work = args.work.resolve()
    work.mkdir(parents=True)
    chrome = WIN["Chrome"]("P3")
    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    reference = WIN["visible_reference"](args.reference.resolve(), work, png["dekodiere"], chrome.page_size())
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
        guest.pkg("update --from /data/testrepo", f"Katalog geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "install --from /data/testrepo ladybird", ("ladybird",), packages)
        guest.desktop()
        probe(guest, helpers, png, chrome, reference)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


def probe(guest, helpers, png, chrome, reference: Path) -> None:
    picture = helpers["Picture"]
    WIN["close_terminal"](guest)
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN OUT " + WIN["FRAME_MARK"].hex().upper(), 180, mark)
    shots = iter(range(1, 1000))

    def frame():
        return picture(guest.shot(f"paket1-{next(shots)}"))

    origin = WIN["open_page"](guest, picture, chrome, 1, "static")
    x, y = origin
    wx, wy = chrome.window(origin)
    width, height = chrome.page_size()
    tabs_rows = range(wy, wy + chrome.toolbar)

    def page(f):
        return b"".join(f.row(r, x, x + width) for r in range(y, y + height))

    def bar(f):
        return b"".join(f.row(r, wx, wx + width) for r in range(wy + chrome.toolbar, y))

    def tabs(f):
        return b"".join(f.row(r, wx, wx + width) for r in tabs_rows)

    def wait(check, name, seconds=30):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            f = frame()
            if check(f):
                return f
            time.sleep(0.5)
        raise RuntimeError(f"Paket 1 ohne sichtbaren Nachweis: {name}")

    def chord(*keys):
        for key in keys[:-1]:
            guest.qmp.key(key, True)
        try:
            guest.qmp.tap(keys[-1])
        finally:
            for key in reversed(keys[:-1]):
                guest.qmp.key(key, False)

    def heading(f):
        """Höhe des ersten zusammenhängenden Tintenblocks der Seite (Überschrift) in Zeilen."""
        rows = [any(f.row(r, x, x + width)[i:i + 3] != b"\xff\xff\xff" for i in range(0, 3 * width, 3)) for r in range(y, y + height)]
        if True not in rows:
            return 0
        first = rows.index(True)
        return rows.index(False, first) - first if False in rows[first:] else 0

    def same_as_reference(f) -> bool:
        content = guest.work / "paket1-inhalt.png"
        WIN["save_rgb_png"](content, (f.row(r, x, x + width) for r in range(y, y + height)), (width, height))
        result = png["vergleiche"](reference, content)
        return result is not None and result[3] == 0

    guest.qmp.move(8, 8, *guest.size)
    start = wait(same_as_reference, "100 % gleich Referenz")
    base_page, base_bar, base_tabs = page(start), bar(start), tabs(start)
    base_heading = heading(start)

    # Zoom 150 %: fünfmal Strg+Plus (Schritt 10 %).
    for _ in range(5):
        chord("ctrl", PLUS)
        time.sleep(1)
    zoomed = wait(lambda f: bar(f) != base_bar and 1.4 <= heading(f) / base_heading <= 1.6, "Zoom 150 % (Ueberschrift 1,4- bis 1,6-fach, Pille)")
    ratio = heading(zoomed) / base_heading
    print(f"LADYBIRD_ZOOM PASS Zoom=150 Ueberschrift={ratio:.2f}x Pille=1", flush=True)

    # Strg+0 stellt Seite und Leiste exakt her.
    chord("ctrl", "0")
    reset = wait(lambda f: same_as_reference(f) and bar(f) == base_bar, "Strg+0 stellt 100 % her")
    # Strg+Minus: 90 %, Pille an, dann Pillenklick setzt zurück.
    chord("ctrl", MINUS)
    wait(lambda f: page(f) != base_page and bar(f) != base_bar, "Zoom 90 %")
    guest.qmp.click(wx + PILL[0], wy + PILL[1], *guest.size)
    guest.qmp.move(8, 8, *guest.size)
    wait(lambda f: same_as_reference(f) and bar(f) == base_bar, "Pillenklick stellt 100 % her")
    print("LADYBIRD_ZOOM PASS Strg+0=1 Pillenklick=1 Bild=100%-gleich", flush=True)

    # Dunkel-Schalter.
    chord("ctrl", "shift", "d")
    dark = wait(lambda f: bar(f) != base_bar and sum(f.at(wx + 300, wy + chrome.toolbar + 5)) < 300, "dunkle Leiste")
    chord("ctrl", "shift", "d")
    wait(lambda f: bar(f) == base_bar, "Leiste wieder hell")
    print("LADYBIRD_DARK PASS dunkel=1 zurueck=1", flush=True)

    # Mittelklick auf Link: neuer Hintergrundtab.
    chord("ctrl", "l")
    time.sleep(1)
    guest.qmp.line(LINK_URL)
    linked = wait(lambda f: page(f) != base_page, "link.html geladen")
    # Maus weg und Seite ruhig abwarten: Hover und spaetes Malen (smp4) duerfen den Vergleich nicht verfaelschen.
    guest.qmp.move(8, 8, *guest.size)
    prev = []
    settled = wait(lambda f: (prev.append(page(f)), len(prev) > 3 and prev[-1] == prev[-2] == prev[-3])[1], "link.html ruhig", 60)
    link_page, link_tabs = page(settled), tabs(settled)
    guest.qmp.move(x + LINK[0], y + LINK[1], *guest.size)
    time.sleep(0.3)
    for down in (True, False):
        guest.qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": "middle"}}]})
        time.sleep(0.1)
    guest.qmp.move(8, 8, *guest.size)
    after = wait(lambda f: tabs(f) != link_tabs, "Tableiste nach Mittelklick")
    time.sleep(2)
    after = frame()
    if page(after) != link_page:
        raise RuntimeError("Mittelklick wechselte den Tab (Hintergrund erwartet)")
    print("LADYBIRD_MIDDLE PASS neuer-Tab=1 Hintergrund=1", flush=True)
    WIN["close_window"](guest, helpers["rechner"], origin, chrome)
    print("LADYBIRD_PAKET1 PASS", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
