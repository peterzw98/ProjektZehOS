#!/usr/bin/env python3
"""Gastprobe N7-B Paket 4 (#831, PR #978): Verlauf (about:history, Strg+H) merkt besuchte Seiten, Neustart behaelt sie, Loeschen leert ihn.

Braucht ISO mit -p:ZehOSLinuxRun=true und ein Testrepo mit --with-frontend (static.html, zehos-seiten/verlauf.html, einstellungen.html);
ELF mit ui-zehos-14. Das Skript startet selbst einen HTTP-Testserver (127.0.0.1:18081, im Gast 10.0.2.2:18081) mit drei Seiten.
Ablauf: (1) drei http-Seiten ueber die Adresszeile besuchen (Server-GETs, kein Titelabgleich im Seriellprotokoll),
Strg+H -> Titel "Verlauf"; die Seite zeigt drei Zeilen (Zaehlung der Knopfbaender in der Feldfarbe). (2) Fenster schliessen,
neu starten, Strg+H: wieder vier Zeilen (Verlauf auf Platte). Suche "Verlauftest" -> genau die drei Testseiten,
"Eintrag entfernen" -> zwei (ohne Suche passt die Liste nicht ins Fenster: es gibt fuenf Eintraege, sichtbar sind vier). (3) Einstellungen (Strg+Komma),
nach unten rollen, "Verlauf loeschen" zweimal klicken ("Wirklich loeschen?"); danach Verlaufsseite leer (ein Band = nur das Suchfeld);
neu starten, Strg+H: weiter leer. about:-Seiten (Verlauf, Einstellungen) kommen nie als Zeile dazu.
Grenzen: Titeltexte der Zeilen nur im Bild (verlauf-*.png), gezaehlt werden Zeilen; History.db nicht auf dem Host geprueft
(kein sqlite3-Zugriff auf das Gastimage); helles Design; feste Punkte auf 1920x1080; Fensterversatz +28/+29 wie bei den Einstellungen.
"""

import argparse
import http.server
import runpy
import threading
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WIN = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
NET = runpy.run_path(str(ROOT / "scripts/test-ladybird-net-guest.py"))
PORT = 18081
SEITEN = {"/alpha": "Verlauftest Alpha", "/beta": "Verlauftest Beta", "/gamma": "Verlauftest Gamma"}
FIELD = bytes((0xee, 0xf1, 0xf5))  # --field von verlauf.html (hell): Suchfeld und Knoepfe


def serve(gets: list) -> http.server.HTTPServer:
    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            gets.append(self.path)
            title = SEITEN.get(self.path)
            body = f"<!DOCTYPE html><html><head><title>{title}</title></head><body><h1>{title}</h1></body></html>".encode() if title else b""
            self.send_response(200 if title else 404)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    server = http.server.ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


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
    gets: list = []
    server = serve(gets)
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
        guest.dhcp()
        packages = package_guest["PACKAGES"] + ("libzehos",)
        guest.pkg("update --from /data/testrepo", f"Katalog geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "install --from /data/testrepo ladybird", ("ladybird",), packages)
        guest.desktop()
        probe(guest, helpers, chrome, gets)
        return 0
    except (RuntimeError, TimeoutError, IndexError) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"LADYBIRD_VERLAUF FAIL {error}; Server-GETs: {gets}; Protokolle: {work}", flush=True)
        return 1
    finally:
        server.shutdown()
        if vm.poll() is None:
            vm.kill()
            vm.wait()


def probe(guest, helpers, chrome, gets) -> None:
    picture = helpers["Picture"]
    rechner = helpers["rechner"]
    WIN["close_terminal"](guest)
    shots = iter(range(1, 1000))
    sw, sh = guest.size
    state = {"mark": None}
    failed = []

    def frame():
        return picture(guest.shot(f"verlauf-{next(shots)}"))

    def wait(check, name, seconds=40):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            f = frame()
            if check(f):
                return f
            time.sleep(0.5)
        raise RuntimeError(f"Verlauf ohne sichtbaren Nachweis: {name}")

    def start():
        state["mark"] = guest.mark()
        guest.launch("Ladybird")
        guest.wait("LINUXRUN OUT " + WIN["FRAME_MARK"].hex().upper(), 180, state["mark"])

    def wait_title(title, seconds=40):
        # Titelmarken (ZEHOS_TITLE) erscheinen im Gast erst verspaetet (stdout gepuffert, Lauf 7.12.): statt dessen Server-GET + Wartezeit.
        pfade = [p for p, t in SEITEN.items() if t == title]
        deadline = time.monotonic() + seconds
        while pfade and pfade[0] not in gets:
            if time.monotonic() > deadline:
                raise RuntimeError(f"Server-GET fuer '{title}' fehlt: {gets}")
            time.sleep(0.5)
        time.sleep(4)

    def chord(*keys):
        guest.qmp.tap(*keys)
        guest.qmp.move(8, 8, sw, sh)

    def close(origin) -> None:
        # Mit mehreren Tabs dauert das Beenden laenger (15 s wie in der Einstellungsprobe).
        x, y = chrome.window(origin)
        mark = guest.mark()
        guest.qmp.click(x + WIN["FRAME_SIZE"][0] - 18, y - 20, sw, sh)
        rechner.wait_at(guest, "LINUXRUN END exit 0", 15, mark)
        if "LINUXRUN WINDOW SIG" in rechner.serial_since(guest, mark):
            raise RuntimeError("Fenster mit Signal beendet")

    def band_list(f, origin):
        """Zeilenbaender (oben, unten) mit Feldfarbe im Seitenbereich: Suchfeld + je Eintrag ein Knopfband."""
        x, y = origin
        width, height = chrome.page_size()
        found, top = [], None
        for r in range(y, y + height + 1):
            hit = r < y + height and FIELD in f.row(r, x, x + width)
            if hit and top is None:
                top = r
            elif not hit and top is not None:
                found.append((top, r - 1))
                top = None
        return found

    def bands(f, origin):
        return len(band_list(f, origin))

    def entry_button(f, origin, band=1):
        """Punkt im linken Rand des ersten Feldes im Band `band` (0 = Suchfeld, 1 = erster Eintrag: erster Knopf)."""
        found = band_list(f, origin)
        if len(found) <= band:
            raise RuntimeError(f"Band {band} nicht gefunden")
        mid = sum(found[band]) // 2
        x, _ = origin
        width, _ = chrome.page_size()
        cells = f.row(mid, x, x + width)
        left = next(i for i in range(0, len(cells) - 2, 3) if cells[i:i + 3] == FIELD)
        return x + left // 3 + 6, mid

    def open_history(origin):
        before = frame()
        chord("ctrl", "h")
        wait_title("Verlauf")
        time.sleep(2)
        return wait(lambda f: f.row(origin[1] + 60, origin[0], origin[0] + 700) != before.row(origin[1] + 60, origin[0], origin[0] + 700),
                    "Verlaufsseite gezeichnet")

    # 1. Drei Seiten besuchen.
    start()
    origin = WIN["open_page"](guest, picture, chrome, 1, "static")
    guest.qmp.move(8, 8, sw, sh)
    for pfad, titel in SEITEN.items():
        guest.qmp.key("ctrl", True)
        try:
            guest.qmp.tap("l")
        finally:
            guest.qmp.key("ctrl", False)
        time.sleep(1)
        guest.qmp.line(f"http://10.0.2.2:{PORT}{pfad}")
        guest.qmp.move(8, 8, sw, sh)
        wait_title(titel, 60)
    if [g for g in gets if g in SEITEN][:3] != list(SEITEN):
        raise RuntimeError(f"Server-GETs unerwartet: {gets}")
    print("LADYBIRD_VERLAUF PASS besucht=3", flush=True)
    f = open_history(origin)
    n = bands(f, origin)
    if n != 5:
        raise RuntimeError(f"Verlaufsseite: {n} Baender statt 5 (Suchfeld + 3 Testseiten + static)")
    print("LADYBIRD_VERLAUF PASS verlauf-zeigt=4 (3 Testseiten + static) (Titel: verlauf-*.png)", flush=True)

    # 2. Neustart: Verlauf bleibt.
    close(origin)
    start()
    origin = (origin[0] + 28, origin[1] + 29)  # Kaskade des neuen Fensters (beobachtet bei den Einstellungen)
    time.sleep(3)
    f = open_history(origin)
    n = bands(f, origin)
    if n != 5:
        raise RuntimeError(f"Neustart: {n} Baender statt 5")
    print("LADYBIRD_VERLAUF PASS neustart=4", flush=True)
    # Lauf 7.12. (v11): Das Entfernen wirkte (Bild 44 -> 46: oberste Zeile weg), aber die Liste hat fuenf Eintraege (zehos-start.html
    # und static.html heissen beide "static") und das Fenster zeigt nur vier; die Bandzahl blieb deshalb gleich.
    # Die Suche nach dem Titelanfang "Verlauftest" laesst genau die drei Testseiten stehen.
    guest.qmp.click(origin[0] + 650, origin[1] + 60, sw, sh)  # Vorklick auf leere Stelle: der erste Klick in eine neue Seite wirkt nicht (wie Einstellungsprobe)
    time.sleep(1)
    sx, sy = entry_button(f, origin, 0)
    guest.qmp.click(sx + 20, sy, sw, sh)
    time.sleep(1)
    guest.qmp.text("Verlauftest")
    guest.qmp.move(8, 8, sw, sh)
    f = wait(lambda g: bands(g, origin) == 4, "Suche 'Verlauftest': drei Testseiten", 20)
    bx, by = entry_button(f, origin)
    guest.qmp.move(bx, by, sw, sh)
    time.sleep(1)
    guest.qmp.click(bx, by, sw, sh)
    guest.qmp.move(8, 8, sw, sh)
    try:
        f = wait(lambda g: bands(g, origin) == 3, "Eintrag entfernen: zwei Testseiten uebrig", 12)
    except RuntimeError as error:
        # Befund melden, aber die Loeschprobe danach noch laufen lassen (Ergebnis am Ende FAIL).
        print(f"LADYBIRD_VERLAUF FAIL eintrag-entfernt: {error}", flush=True)
        failed.append("eintrag-entfernt")
    if not failed:
        print("LADYBIRD_VERLAUF PASS eintrag-entfernt=2", flush=True)

    # 3. Einstellungen -> Verlauf loeschen (Seite bis unten rollen, Knopf zweimal klicken: "Wirklich loeschen?").
    chord("ctrl", "comma")
    wait_title("Einstellungen")
    time.sleep(2)
    wx, wy = chrome.window(origin)
    guest.qmp.click(wx + 400, wy + 300, sw, sh)  # Vorklick auf leere Stelle (Erst-Klick-Befund)
    time.sleep(1)
    for _ in range(10):
        for down in (True, False):
            guest.qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": "wheel-down"}}]})
        time.sleep(0.15)
    time.sleep(2)
    frame()
    guest.qmp.click(wx + 153, wy + 376, sw, sh)
    time.sleep(1.5)
    frame()
    guest.qmp.click(wx + 153, wy + 376, sw, sh)
    time.sleep(2)
    frame()
    chord("ctrl", "h")
    f = wait(lambda g: bands(g, origin) == 1, "Verlauf nach Loeschen leer", 40)
    print("LADYBIRD_VERLAUF PASS geloescht=1", flush=True)
    close(origin)
    start()
    # Jeder Neustart kaskadiert weiter (Lauf 7.12. v11: zweites Fenster bei +28/+28 gegenueber dem ersten Neustart; der Schliessklick
    # an der alten Stelle traf nicht, deshalb fehlte LINUXRUN END).
    origin = (origin[0] + 28, origin[1] + 29)
    time.sleep(3)
    open_history(origin)
    wait(lambda g: bands(g, origin) == 2, "Neustart nach Loeschen: nur die neue Startseite", 40)  # der Neustart besucht die Startseite wieder
    print("LADYBIRD_VERLAUF PASS nach-neustart-nur-startseite=1", flush=True)
    close(origin)
    if failed:
        raise RuntimeError(f"fehlgeschlagen: {failed}")
    print("LADYBIRD_VERLAUF PASS", flush=True)


if __name__ == "__main__":
    raise SystemExit(main())
