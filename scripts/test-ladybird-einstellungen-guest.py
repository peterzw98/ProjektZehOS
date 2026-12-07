#!/usr/bin/env python3
"""Gastprobe N7-B Paket 3 b1 (#831): Einstellungsseite (Menue, Strg+Komma), Design und Startseite speichern, nach Neustart wirksam.

Braucht ISO mit -p:ZehOSLinuxRun=true und ein Testrepo mit --with-frontend (fs.html, einstellungen.html).
Ablauf: (1) Menueknopf klicken -> Panel, Klick auf "Einstellungen" bzw. Strg+Komma -> Seite (Seitenkopf aendert sich).
(2) Klick auf Dunkel: Leiste wird dunkel; Klick ins Feld, Startseite = fs.html, Enter. (3) Fenster schliessen, Ladybird neu starten:
Leiste noch dunkel, Startseite zeigt fs.html (rot). (4) Esc -> Textshell, F4 -> Fenster.
Grenzen: Suchmaschine nicht geprueft (Radioknoepfe), nur Hell->Dunkel; feste Punkte auf 1920x1080; Farbvergleich statt Pixelreferenz.
"""

import argparse
import runpy
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
FS_URL = "file:///usr/lib/ladybird/share/Lagom/ladybird/fs.html"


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
        print(f"LADYBIRD_EINSTELLUNGEN FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


def close(guest, helpers, origin, chrome) -> None:
    """Wie close_window, aber mit 15 s statt 5 s: mit mehreren Tabs dauert das Beenden etwas laenger (eigene Messung 5,2 s)."""
    x, y = chrome.window(origin)
    mark = guest.mark()
    guest.qmp.click(x + WIN["FRAME_SIZE"][0] - 18, y - 20, *guest.size)
    helpers["rechner"].wait_at(guest, "LINUXRUN END exit 0", 15, mark)
    if "LINUXRUN WINDOW SIG" in helpers["rechner"].serial_since(guest, mark):
        raise RuntimeError("Fenster mit Signal beendet")


def probe(guest, helpers, chrome) -> None:
    picture = helpers["Picture"]
    WIN["close_terminal"](guest)
    shots = iter(range(1, 1000))

    def frame():
        return picture(guest.shot(f"einst-{next(shots)}"))

    def wait(check, name, seconds=30):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            f = frame()
            if check(f):
                return f
            time.sleep(0.5)
        raise RuntimeError(f"Einstellungen ohne sichtbaren Nachweis: {name}")

    def start():
        mark = guest.mark()
        guest.launch("Ladybird")
        guest.wait("LINUXRUN OUT " + WIN["FRAME_MARK"].hex().upper(), 180, mark)

    start()
    origin = WIN["open_page"](guest, picture, chrome, 1, "static")
    x, y = origin
    width, height = chrome.page_size()
    sw, sh = guest.size
    bar_pt = (x + width - 1, y - chrome.page + chrome.toolbar + 10)  # Leistenfarbe rechts, hinter dem Menueknopf

    def changed(reference):  # Seitenkopf (Ueberschrift der Einstellungsseite) weicht vom Bezugsbild ab
        rows = range(y + 50, y + 110, 2)
        return lambda f: any(f.row(r, x + 80, x + 700) != reference.row(r, x + 80, x + 700) for r in rows)

    guest.qmp.move(8, 8, sw, sh)
    base = wait(lambda f: True, "Grundbild")
    light = tuple(base.at(*bar_pt))

    # 1. Menue: Knopf (32x32 bei width-40, bar_top+6), Eintrag im Panel (y 94..126 im Fenster).
    wx, wy = chrome.window(origin)
    guest.qmp.click(wx + WIN["FRAME_SIZE"][0] - 24, wy + 40 + 22, sw, sh)
    shade = (wx + WIN["FRAME_SIZE"][0] - 110, wy + 88 + 44 + 4)  # Schatten unter dem Panel
    wait(lambda f: tuple(f.at(*shade)) != tuple(base.at(*shade)), "Menue-Panel offen")
    print("LADYBIRD_MENUE PASS panel=1", flush=True)
    guest.qmp.click(wx + WIN["FRAME_SIZE"][0] - 100, wy + 110, sw, sh)
    wait(changed(base), "Einstellungsseite per Menue")
    print("LADYBIRD_EINSTELLUNGEN PASS menue=1", flush=True)

    # 2. Design Dunkel (Klick auf Radio), Startseite = fs.html (Tab, Text, Enter).
    guest.qmp.click(wx + 400, wy + 300, sw, sh)  # Beobachtet: der erste Klick in die neue Seite wirkt nicht (Fokus); leere Stelle
    time.sleep(1)
    guest.qmp.move(wx + 210, wy + 353, sw, sh)
    time.sleep(1)
    guest.qmp.click(wx + 210, wy + 353, sw, sh)  # Radio "Dunkel" (feste Lage im 798x519-Fenster)
    time.sleep(1)
    dark = wait(lambda f: tuple(f.at(*bar_pt)) != light, "Design dunkel: Leiste dunkel")
    dark_bar = tuple(dark.at(*bar_pt))
    guest.qmp.click(wx + 289, wy + 497, sw, sh)  # Startseitenfeld
    guest.qmp.text(FS_URL)
    guest.qmp.tap("ret")
    time.sleep(2)
    print("LADYBIRD_EINSTELLUNGEN PASS design=dunkel startseite=gesetzt", flush=True)

    # 3. Neustart: gespeichert (~/.ladybird/einstellungen.tsv)?
    close(guest, helpers, origin, chrome)
    start()
    # Das neue Fenster oeffnet versetzt (Kaskade, beobachtet +28/+29): Ursprung verschieben.
    x, y = x + 28, y + 29
    origin = (x, y)
    bar_pt = (x + width - 1, y - chrome.page + chrome.toolbar + 10)
    red = (0xd0, 0x00, 0x00)
    wait(lambda f: tuple(f.at(x + width // 2, y + height - 20)) == red, "Neustart: Startseite fs.html (rot)")
    wait(lambda f: tuple(f.at(*bar_pt)) == dark_bar, "Neustart: Leiste dunkel")
    print("LADYBIRD_EINSTELLUNGEN PASS neustart=1 design=1 startseite=1", flush=True)

    # 4. Strg+Komma im neuen Lauf, dann Esc/F4.
    after_start = frame()
    guest.qmp.tap("ctrl", "comma")
    wait(changed(after_start), "Einstellungsseite per Strg+Komma")
    print("LADYBIRD_EINSTELLUNGEN PASS strg-komma=1", flush=True)
    guest.qmp.tap("esc")
    time.sleep(1)
    guest.qmp.tap("f4")
    wait(lambda f: tuple(f.at(*bar_pt)) == dark_bar, "nach Esc/F4: Fenster")
    print("LADYBIRD_EINSTELLUNGEN PASS esc-f4=1", flush=True)
    close(guest, helpers, origin, chrome)
    print("LADYBIRD_EINSTELLUNGEN PASS", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
