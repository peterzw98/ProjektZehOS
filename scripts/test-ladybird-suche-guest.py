"""Gastprobe ui-zehos-16 (#831, PR #981): Startseiten-Suche mit eingestellter Suchmaschine (DuckDuckGo; Ziel aus ZEHOS_PAGE beim Fensterende)
und Diagnose Erstklick in die Einstellungsseite (Strg+Komma, Klick nach Strg+T). Braucht ISO mit LinuxRun, Testrepo mit --with-frontend, Netz im Gast.
Grenze: Das Auswahlfeld der Einstellungsseite ist im Gast nicht bedienbar (Popup nicht im Bild, Pfeiltasten scrollen nur), javascript:-Adressen
gelten als Suche; PASS meint daher nur die Standardmaschine Google (Ziel google.com/search?q=...). Engine-Wechsel ungeprueft."""

import argparse
import runpy
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
NET = runpy.run_path(str(ROOT / "scripts/test-ladybird-net-guest.py"))
DUNKEL, HELL, FELD = (168, 353), (90, 353), (288, 497)  # im Fenster, links oben bei 33,120 (Bild 1920x1080)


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
        guest.dhcp()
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

    mark_start = [None]

    def start():
        mark = guest.mark()
        mark_start[0] = mark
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

    # Diagnose Erstklick: Strg+Komma, sofort Klick auf "Dunkel" (kein Vorklick), Leiste muss dunkel werden.
    wx, wy = chrome.window(origin)
    print(f"LADYBIRD_SUCHE Fenster links oben {(wx, wy)}", flush=True)
    guest.qmp.tap("ctrl", "comma")
    wait(changed(base), "Einstellungsseite per Strg+Komma")
    time.sleep(2)
    guest.shot("einst-offen")
    guest.qmp.move(wx + DUNKEL[0], wy + DUNKEL[1], sw, sh)
    time.sleep(1)
    guest.qmp.click(wx + DUNKEL[0], wy + DUNKEL[1], sw, sh)
    time.sleep(2)
    first = tuple(frame().at(*bar_pt)) != light
    print(f"LADYBIRD_ERSTKLICK strg-komma erster-klick={'wirkt' if first else 'WIRKT NICHT'}", flush=True)
    if not first:
        guest.qmp.click(wx + DUNKEL[0], wy + DUNKEL[1], sw, sh)
        time.sleep(2)
        print(f"LADYBIRD_ERSTKLICK strg-komma zweiter-klick={'wirkt' if tuple(frame().at(*bar_pt)) != light else 'WIRKT NICHT'}", flush=True)
    guest.qmp.click(wx + HELL[0], wy + HELL[1], sw, sh)
    time.sleep(2)
    # Neuer Tab (Strg+T), dort about:newtab (die Teststartseite im Testrepo ist nicht die echte start.html); erster Klick = Suchfeld.
    before = frame()
    guest.qmp.tap("ctrl", "t")
    wait(changed(before), "Neuer Tab per Strg+T")
    time.sleep(2)
    guest.qmp.key("ctrl", True)
    try:
        guest.qmp.tap("l")
    finally:
        guest.qmp.key("ctrl", False)
    time.sleep(1)
    guest.qmp.line("about:newtab")
    guest.qmp.move(8, 8, sw, sh)
    time.sleep(4)
    guest.shot("newtab")
    fy = y + 72 + 36 + 20 + 24
    guest.qmp.click(x + width // 2, fy, sw, sh)
    time.sleep(1)
    guest.qmp.text("zehostest")
    time.sleep(1)
    guest.shot("suche-getippt")
    guest.qmp.tap("ret")
    time.sleep(40)  # Google laedt unter KVM bis ~30 s; ZEHOS_PAGE kommt erst bei Ladeende
    guest.shot("suche-ergebnis")
    close(guest, helpers, origin, chrome)
    lines = NET["page_lines"](guest, helpers["rechner"], mark_start[0]).decode("utf-8", "replace")
    urls = [l[len("ZEHOS_PAGE "):] for l in lines.splitlines() if l.startswith("ZEHOS_PAGE ")]
    print("LADYBIRD_SUCHE ZEHOS_PAGE:", urls, flush=True)
    if not ("about:suche?q=zehostest" in urls and any(u.startswith("https://www.google.com/search?q=zehostest") for u in urls)):
        raise RuntimeError("Suche ueber about:suche landete nicht bei google.com/search?q=zehostest")
    print("LADYBIRD_SUCHE PASS startseite -> about:suche -> google (Standardmaschine)", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
