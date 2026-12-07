"""Gesamtprobe ui-zehos-16..19 (#981-#984): Rechtsklick-Menue, Seitensuche (Strg+F), Adressvorschlaege, Zeiger sichtbar.
Fahrt wie test-ladybird-suche-guest.py (ISO mit LinuxRun, Testrepo --with-frontend --jit). Die Pruefung der Bilder (Menue, Suchzeile,
Zaehler, Liste, Zeiger) ist Sichtprobe an den gespeicherten Bildern gesamt-*.png im --work-Ordner; automatisch pruefbar sind nur die
ZEHOS_PAGE-Adressen (neuer Tab, Zurueck, Vorschlag) und der Fensterschluss."""

import argparse
import os
import runpy
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
NET = runpy.run_path(str(ROOT / "scripts/test-ladybird-net-guest.py"))
SUCHE = runpy.run_path(str(ROOT / "scripts/test-ladybird-suche-guest.py"))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--accel", choices=("kvm", "tcg"), default="kvm")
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
        print(f"LADYBIRD_GESAMT FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


FAKTOR = float(os.environ.get("ZEHOS_GESAMT_FAKTOR", "1"))  # Wartezeiten; unter TCG 4


def nap(seconds):
    time.sleep(seconds * FAKTOR)


def probe(guest, helpers, chrome) -> None:
    picture = helpers["Picture"]
    WIN["close_terminal"](guest)
    q = guest.qmp
    sw, sh = guest.size
    count = iter(range(1, 1000))

    def shot(name):
        guest.shot(f"gesamt-{next(count):02d}-{name}")

    def ctrl(letter):
        q.key("ctrl", True)
        try:
            q.tap(letter)
        finally:
            q.key("ctrl", False)

    def right_click(px, py):
        q.move(px, py, sw, sh)
        nap(0.5)
        for down in (True, False):
            q.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": "right"}}]})
            nap(0.1)
        nap(1.5)

    def click(px, py):
        q.click(px, py, sw, sh)
        nap(1.5)

    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN OUT " + WIN["FRAME_MARK"].hex().upper(), 180, mark)
    origin = WIN["open_page"](guest, picture, chrome, 1, "link")  # Verlauf: Start -> link.html (Zurueck moeglich)
    x, y = origin
    shot("link-seite")
    # 1. Rechtsklick auf den Link: Menue mit 4 Zeilen (Neuer Tab, Kopieren, Zurueck, Neu laden), Zeiger muss sichtbar sein.
    lx, ly = x + 100, y + 50
    right_click(lx, ly)
    shot("menue-link")
    click(lx + 40, ly + 6 + 32 + 16)  # Zeile 1: Link-Adresse kopieren
    ctrl("l")
    nap(1)
    ctrl("v")
    nap(2)
    shot("kopiert-eingefuegt")
    q.tap("ret")  # laedt die eingefuegte Adresse (static.html), wenn Kopieren wirkte
    q.move(8, 8, sw, sh)
    nap(6)
    shot("nach-einfuegen")
    right_click(x + 400, y + 300)  # ohne Link: Zurueck, Neu laden
    shot("menue-zurueck")
    click(x + 400 + 40, y + 300 + 6 + 16)  # Zeile 0 = Zurueck
    nap(5)
    shot("nach-zurueck")
    right_click(lx, ly)
    click(lx + 40, ly + 6 + 16)  # Zeile 0 = Link in neuem Tab oeffnen
    nap(6)
    shot("neuer-tab")
    # 2. Menue auf leerer Seite (neuer Tab static.html): Zurueck/Neu laden; Neu laden waehlen.
    right_click(x + 400, y + 300)
    shot("menue-seite")
    click(x + 400 + 40, y + 300 + 6 + 16 + 32 * 0)  # nur Neu laden, wenn der Tab keinen Verlauf hat
    nap(5)
    shot("nach-neu-laden")
    # 3. Menue schliesst per Klick daneben.
    right_click(x + 300, y + 200)
    shot("menue-offen")
    click(x + 650, y + 150)
    shot("menue-zu")
    # 4. Seitensuche.
    ctrl("f")
    nap(1)
    q.text("Absatz 4")
    nap(2)
    shot("suche-absatz4")
    q.tap("ret")
    nap(1)
    shot("suche-enter")
    q.text("x")
    nap(1)
    shot("suche-null-treffer")
    ctrl("f")  # schliesst bei Fokus
    nap(1)
    shot("suche-zu-strgf")
    ctrl("f")
    nap(1)
    q.text("Abschnitt")
    nap(1.5)
    shot("suche-offen2")
    panel_close = (sw - 8 - 28, 0)  # nur Hinweis; geschlossen wird per Strg+F
    ctrl("f")
    nap(1)
    shot("suche-zu2")
    # 5. Adressvorschlaege aus dem Verlauf: Strg+L, "link" tippen, Liste, Pfeil runter, Enter.
    ctrl("l")
    nap(1)
    q.text("link")
    nap(2.5)
    shot("vorschlaege")
    q.tap("down")
    nap(1)
    shot("vorschlag-gewaehlt")
    q.tap("ret")
    nap(6)
    shot("vorschlag-geladen")
    # 6. Startseiten-Suche (Standardmaschine): neuer Tab, about:newtab -> about:suche.
    ctrl("t")
    nap(2)
    ctrl("l")
    nap(1)
    q.line("about:newtab")
    q.move(8, 8, sw, sh)
    nap(4)
    fy = y + 72 + 36 + 20 + 24
    width, _ = chrome.page_size()
    click(x + width // 2, fy)
    q.text("zehostest")
    nap(1)
    shot("startseite-getippt")
    q.tap("ret")
    nap(40)
    shot("startseite-ergebnis")
    SUCHE["close"](guest, helpers, origin, chrome)
    lines = NET["page_lines"](guest, helpers["rechner"], mark).decode("utf-8", "replace")
    urls = [l[len("ZEHOS_PAGE "):] for l in lines.splitlines() if l.startswith("ZEHOS_PAGE ")]
    print("LADYBIRD_GESAMT ZEHOS_PAGE:", *urls, sep="\n  ", flush=True)
    print("LADYBIRD_GESAMT fertig (Bilder im Arbeitsordner pruefen)", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
