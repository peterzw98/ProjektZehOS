#!/usr/bin/env python3
"""Gastprobe N7-B Paket 3c (#831): WebContent-Absturz zeigt about:absturz (deutsche Meldung, Neu laden), Neu laden laedt die Seite wieder.

Braucht ISO mit -p:ZehOSLinuxRun=true -p:ZehOSLinuxKillProbe=true (Shellbefehl lbprobe) und ein Testrepo mit --with-frontend
(static.html, zehos-seiten/absturz.html), libzehos wie in test-ladybird-paket6b-guest.py.
Ablauf: static.html laden, Seitenbild merken; im Terminal "lbprobe kill WebContent"; Tab zeigt die Absturzseite (Bild weicht ab,
Neu-laden-Knopf in der Akzentfarbe); Klick auf den Knopf -> Seitenbild wieder wie vorher (URL neu geladen).
Gegenprobe: about:absturz#<file:-Adresse von static.html> ueber die Adresszeile; Klick auf Neu laden laedt static.html nicht (15 s).
Grenzen: Der Wortlaut der Meldung ist nur im Bild (absturz-*.png), nicht maschinell geprueft; helles Design; feste Punkte auf 1920x1080.
"""

import argparse
import runpy
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
ACCENT = bytes((0x0a, 0x5f, 0xd0))  # Knopf "Neu laden" (absturz.html, --accent hell)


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
        print(f"LADYBIRD_ABSTURZ FAIL {error}; Protokolle: {work}", flush=True)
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
        return picture(guest.shot(f"absturz-{next(shots)}"))

    def wait(check, name, seconds=40):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            f = frame()
            if check(f):
                return f
            time.sleep(0.5)
        raise RuntimeError(f"Absturzseite ohne sichtbaren Nachweis: {name}")

    origin = WIN["open_page"](guest, picture, chrome, 1, "static")
    x, y = origin
    width, height = chrome.page_size()
    sw, sh = guest.size

    def page(f):
        return [f.row(r, x, x + width) for r in range(y, y + height, 2)]

    def button(f):  # Mitte des Neu-laden-Knopfs oder None
        rows = [(r, f.row(r, x, x + width).find(ACCENT)) for r in range(y, y + height)]
        hits = [(r, i // 3) for r, i in rows if i >= 0 and i % 3 == 0]
        if not hits:
            return None
        r0, r1 = hits[0][0], hits[-1][0]
        cx = sorted(c for _, c in hits)[len(hits) // 2]
        return x + cx + 20, (r0 + r1) // 2

    guest.qmp.move(8, 8, sw, sh)
    before = page(wait(lambda f: True, "Grundbild"))
    wait(lambda f: page(f) == before, "stabiles Seitenbild")

    for runde in (1, 2):  # 2. Runde: erneuter Absturz, 2. Klick auf Neu laden (ui-zehos-15)
        # 1. WebContent beenden (Textshell im Terminal), danach Ladybird nach vorn.
        guest.launch("Terminal")
        time.sleep(1)
        guest.shell()
        kill_mark = guest.mark()
        guest.qmp.line("lbprobe kill WebContent")
        guest.wait("LBPROBE KILL WebContent n=", 15, kill_mark)
        WIN["close_terminal"](guest)
        guest.qmp.tap("f4")  # zurück vom Textshell-Bildschirm zum Desktop
        time.sleep(2)
        wx, wy = chrome.window(origin)
        guest.qmp.click(wx + 150, wy - 20, sw, sh)  # Titelleiste: Ladybird nach vorn
        guest.qmp.move(8, 8, sw, sh)
        crashed = wait(lambda f: page(f) != before and button(f) is not None, "Absturzseite mit Neu-laden-Knopf", 60)
        print(f"LADYBIRD_ABSTURZ PASS runde={runde} meldung=1 knopf=1 (Wortlaut: absturz-*.png)", flush=True)

        # 2. Klick auf Neu laden: Seite wie vorher.
        bx, by = button(crashed)
        guest.qmp.move(bx, by, sw, sh)
        time.sleep(1)
        guest.qmp.click(bx, by, sw, sh)
        guest.qmp.move(8, 8, sw, sh)
        wait(lambda f: page(f) == before, "Neu laden: Seite wieder da", 60)
        print(f"LADYBIRD_ABSTURZ PASS runde={runde} neu-laden=1", flush=True)

    # 3. Gegenprobe (Sicherheitsfix ui-zehos-13): about:absturz mit einer file:-Adresse im Fragment, ohne Absturz geoeffnet.
    # Das Frontend hat fuer diesen Tab kein Ziel (verbraucht und verfallen); Neu laden darf die Datei nicht laden.
    guest.qmp.key("ctrl", True)
    try:
        guest.qmp.tap("l")
    finally:
        guest.qmp.key("ctrl", False)
    time.sleep(1)
    guest.qmp.line("about:absturz#" + WIN["PAGE_URL"].format("static"))
    guest.qmp.move(8, 8, sw, sh)
    forged = wait(lambda f: page(f) != before and button(f) is not None, "Absturzseite mit Fragment", 40)
    bx, by = button(forged)
    guest.qmp.move(bx, by, sw, sh)
    time.sleep(1)
    guest.qmp.click(bx, by, sw, sh)
    guest.qmp.move(8, 8, sw, sh)
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        if page(frame()) == before:
            raise RuntimeError("Gegenprobe: Neu laden hat die Adresse aus dem Fragment geladen")
        time.sleep(0.5)
    print("LADYBIRD_ABSTURZ PASS fragment-ignoriert=1", flush=True)
    WIN["close_window"](guest, helpers["rechner"], origin, chrome)
    print("LADYBIRD_ABSTURZ PASS", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
