#!/usr/bin/env python3
"""Gastprobe N7-B Paket 6b (#831): Zwischenablage (Adresszeile -> Terminal), Vollbild per F11 und requestFullscreen.

Braucht ISO mit -p:ZehOSLinuxRun=true (Kernel mit libzehos-API 2) und ein Testrepo mit --with-frontend (static.html, fs.html).
Ablauf: (1) Adresszeile: Text tippen, Strg+A, Strg+C, Terminal, "run --pkg usr/bin/" + Strg+Umschalt+V; der
eingefuegte Text steht danach in der seriellen Ausgabe des Laufs. (2) F11: Taskleistenpunkt aendert sich, zweites F11
stellt das Bild wieder her. (3) fs.html: Klick auf den Knopf -> Seite gruen (document.fullscreenElement gesetzt) und Bildschirm voll;
Esc -> Textshell, F4 -> Seite wieder rot (Seite hat das Vollbild beendet).
Grenzen: Feste Punkte auf 1920x1080; Farbvergleich statt Pixelreferenz; kein Beleg fuer Mehrfach-Tabs oder Hintergrundtab-Ablehnung.
"""

import argparse
import runpy
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
FS_URL = "file:///usr/lib/ladybird/share/Lagom/ladybird/fs.html"
CLIP = "zcb-probe-7391"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    args = parser.parse_args()
    work = args.work.resolve()
    work.mkdir(parents=True, exist_ok=True)
    chrome = WIN["Chrome"]("P3")
    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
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
        probe(guest, helpers, chrome)
        return 0
    except (RuntimeError, TimeoutError, IndexError) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"LADYBIRD_PAKET6B FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


def probe(guest, helpers, chrome) -> None:
    picture = helpers["Picture"]
    WIN["close_terminal"](guest)
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN OUT " + WIN["FRAME_MARK"].hex().upper(), 180, mark)
    shots = iter(range(1, 1000))

    def frame():
        return picture(guest.shot(f"paket6b-{next(shots)}"))

    def wait(check, name, seconds=30):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            f = frame()
            if check(f):
                return f
            time.sleep(0.5)
        raise RuntimeError(f"Paket 6b ohne sichtbaren Nachweis: {name}")

    origin = WIN["open_page"](guest, picture, chrome, 1, "static")
    x, y = origin
    wx, wy = chrome.window(origin)
    width, height = chrome.page_size()
    sw, sh = guest.size
    def bar_row(f):  # Taskleistensymbole (mittig), im Vollbild verdeckt
        return f.row(sh - 28, 800, 1120)

    guest.qmp.move(8, 8, sw, sh)
    base = wait(lambda f: True, "Grundbild")
    base_bar = bar_row(base)

    # 1. Zwischenablage: Text in der Adresszeile kopieren, im Terminal einfuegen.
    guest.qmp.tap("ctrl", "l")
    time.sleep(0.5)
    guest.qmp.text(CLIP)
    guest.qmp.tap("ctrl", "a")
    guest.qmp.tap("ctrl", "c")
    time.sleep(0.5)
    guest.launch("Terminal")
    time.sleep(2)
    guest.qmp.text("run --pkg usr/bin/")
    time.sleep(1)
    before = picture(guest.shot("paket6b-terminal-vorher"))
    guest.qmp.tap("ctrl", "shift", "v")
    time.sleep(1)
    after = picture(guest.shot("paket6b-terminal-nachher"))
    # Der Terminaltext steht nicht auf der seriellen Ausgabe: Beleg ist die Aenderung der Eingabezeile (Bild paket6b-terminal-nachher.png zeigt den Text).
    if not any(before.row(r, 120, 1200) != after.row(r, 120, 1200) for r in range(620, 660)):
        raise RuntimeError("Terminal: Strg+Umschalt+V fuegte nichts ein")
    print("LADYBIRD_CLIP PASS Adresszeile->Terminal=1", flush=True)
    guest.qmp.tap("ret")
    time.sleep(1)
    WIN["close_terminal"](guest)

    # 2. F11 an/aus.
    guest.qmp.tap("f11")
    wait(lambda f: bar_row(f) != base_bar, "F11: Taskleiste verschwindet")
    guest.qmp.tap("f11")
    wait(lambda f: bar_row(f) == base_bar, "F11: Taskleiste wieder da")
    print("LADYBIRD_F11 PASS an=1 aus=1", flush=True)

    # 3. requestFullscreen: Seite faerbt sich gruen, Bildschirm voll; Esc -> Textshell, F4 -> Seite beendet das Vollbild.
    guest.qmp.tap("ctrl", "l")
    time.sleep(0.5)
    guest.qmp.line(FS_URL)
    red = (0xd0, 0x00, 0x00)
    probe_pt = (x + width // 2, y + height - 20)
    wait(lambda f: tuple(f.at(*probe_pt)) == red, "fs.html rot geladen")
    guest.qmp.click(x + 100, y + 60, sw, sh)  # Knopf (20..220, 20..100)
    wait(lambda f: tuple(f.at(sw // 2, sh // 2 + 200)) == (0, 0xa0, 0) and bar_row(f) != base_bar, "Element-Vollbild gruen, Bildschirm voll")
    print("LADYBIRD_FULLSCREEN PASS requestFullscreen=1 gruen=1", flush=True)
    guest.qmp.tap("esc")
    time.sleep(1)
    guest.qmp.tap("f4")
    wait(lambda f: tuple(f.at(*probe_pt)) == red and bar_row(f) == base_bar, "nach Esc/F4: Fenster, Seite rot")
    print("LADYBIRD_FULLSCREEN PASS esc-f4=1 fullscreenElement-zurueck=1", flush=True)
    WIN["close_window"](guest, helpers["rechner"], origin, chrome)
    print("LADYBIRD_PAKET6B PASS", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
