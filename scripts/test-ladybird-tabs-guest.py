#!/usr/bin/env python3
"""#945: Ladybird mit mehreren Tabs und offen stehenden Seiten im ZehOS-Gast (Absturz nach mehreren Tabs, weißes Bild).

Braucht eine ISO mit -p:ZehOSLinuxRun=true und eine Datenplatte (qcow2), auf der Ladybird installiert ist und das Konto
tester/testkennwort1 existiert, etwa eine Platte nach "pkg install ladybird" aus dem Katalog. Die Platte bleibt unverändert: der
Lauf arbeitet auf einem neuen qcow2-Overlay in --work. Das Netz kommt über user-net (net dhcp); die Seiten sind echte Server.

Ablauf: Ladybird über das Startmenü, dann je Seite aus --idle-urls (Standard google.com und test.de) ein eigener Tab und
--idle Sekunden ohne Eingabe, alle 2 s ein Foto. Danach --rounds Runden: Tabs bis --tabs öffnen, mit Strg+Bild-ab durchwechseln
und bis auf zwei schließen. Fehlschlag sind ein Ende von Ladybird vor dem Schließen, ein abgewiesener Thread ("thread registry
is full"), ein Absturz eines Ladybird-Prozesses (CRASH/panicked im Ausgabestrom) und ein einfarbig weißer Seitenbereich nach dem
Laden. Ergebnis: <work>/ergebnis.json, Fotos und serial.log im selben Ordner.

Grenzen: Der weiße Seitenbereich (PAGE_BOX) und die Tasten gelten für das erste Ladybird-Fenster auf 1920x1080; andere
Auflösungen oder ein verschobenes Fenster prüfen die falsche Stelle. Die Wartezeiten (--load-seconds, 2 s je Tabwechsel, 3 s je
Schließen) sind fest; ein langsamer Gast oder ein verlorener Tastendruck kann einen Fehlschlag oder ein falsches Bestehen ergeben.
Die Seiten kommen aus dem Netz und ändern sich; ein Fehlschlag ist deshalb erst nach einer Wiederholung ein Befund.
"""

import argparse
import json
import os
import re
import runpy
import subprocess
import time
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
IDLE_URLS = ("https://www.google.com", "https://www.test.de")
TAB_URLS = ("https://www.google.com", "https://www.test.de", "https://example.com", "https://en.wikipedia.org/",
            "https://example.org")
# Seitenbereich des ersten Ladybird-Fensters auf 1920x1080 (Fenster bei x 33, Tabs, Leiste, Seite ab y 204; P2-Raster).
PAGE_BOX = (34, 204, 830, 638)
# Höchstens so viele Farben hat ein leerer Seitenbereich (Weiß, Rand, Mauszeiger); geladene Seiten haben Hunderte.
WHITE_MAX_COLOURS = 4
WHITE_SHARE = 0.99
FAILURE_PATTERNS = {
    "thread_abgewiesen": re.compile(r"thread registry is full"),
    "absturz": re.compile(r"CRASH\S*: Received signal|panicked at"),
}


def serial_text(log: str) -> str:
    """Serielles Protokoll mit dekodierten LINUXRUN-OUT-Zeilen (Ausgabe der Ladybird-Prozesse); zerteilte Hexzeilen bleiben roh."""
    lines = []
    for line in log.splitlines():
        found = re.match(r"^.*?LINUXRUN OUT ([0-9A-Fa-f]+)\s*$", line)
        if found and len(found[1]) % 2 == 0:
            line = bytes.fromhex(found[1]).decode("utf-8", "replace")
        lines.append(line)
    return "\n".join(lines)


def failures(text: str) -> dict[str, int]:
    return {name: len(pattern.findall(text)) for name, pattern in FAILURE_PATTERNS.items()}


def page_is_white(width: int, rows, bpp: int, box=PAGE_BOX) -> bool:
    """Ein Seitenbereich ist weiß, wenn fast alle Pixel weiß sind und kaum andere Farben vorkommen (Mauszeiger, Rand)."""
    left, top, right, bottom = box
    colours, white, total = set(), 0, 0
    for y in range(top, min(bottom, len(rows))):
        row = rows[y]
        for x in range(left, min(right, width)):
            pixel = bytes(row[x * bpp:x * bpp + 3])
            colours.add(pixel)
            total += 1
            white += min(pixel) >= 252
    return total > 0 and len(colours) <= WHITE_MAX_COLOURS and white / total >= WHITE_SHARE


class Run:
    def __init__(self, args, tools, png):
        self.args, self.tools, self.png = args, tools, png
        self.work = args.work
        self.photos: list[dict] = []

    def serial(self) -> str:
        return serial_text((self.work / "serial.log").read_text(encoding="utf-8", errors="replace"))

    def ended(self) -> bool:
        return "LINUXRUN END" in self.serial()

    def photo(self, guest, label: str, check_white: bool) -> bool:
        path = guest.shot(label)
        width, _, rows, bpp, _ = self.png["dekodiere"](path)
        white = page_is_white(width, rows, bpp)
        self.photos.append({"foto": path.name, "weiss": white, "geprueft": check_white})
        return white and check_white

    def url(self, guest, address: str, new_tab: bool) -> None:
        if new_tab:
            guest.qmp.tap("ctrl", "t")
            time.sleep(1.5)
        guest.qmp.tap("ctrl", "l")
        time.sleep(0.6)
        guest.qmp.text(address)
        guest.qmp.tap("ret")
        guest.qmp.move(8, 8, *guest.size)
        time.sleep(self.args.load_seconds)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--disk", type=Path, required=True, help="Datenplatte (qcow2) mit Ladybird und Konto; bleibt unverändert")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--memory", default="2560M")
    parser.add_argument("--idle-urls", default=",".join(IDLE_URLS))
    parser.add_argument("--idle", type=float, default=60, help="Sekunden je Seite ohne Eingabe")
    parser.add_argument("--tabs", type=int, default=6)
    parser.add_argument("--rounds", type=int, default=3)
    parser.add_argument("--load-seconds", type=float, default=20)
    args = parser.parse_args()
    if not 2 <= args.tabs <= 8:
        parser.error("--tabs zwischen 2 und 8 (Grenze des Frontends)")
    args.work = args.work.resolve()
    args.work.mkdir(parents=True)

    tools = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))["load_tools"]()
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    disk = args.work / "data.qcow2"
    command, environment = tools.qemu_img()
    subprocess.run([*command, "create", "-q", "-f", "qcow2", "-F", "qcow2", "-b", str(args.disk.resolve()), str(disk)],
                   check=True, env=environment)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, args.work, port, args.accel, None, memory=args.memory)
    guest = tools.Guest(args.work, port, "", time.monotonic(), accel=args.accel)
    run = Run(args, tools, png)
    result = {"smp": os.environ.get("ZEHOS_QEMU_SMP", "1"), "seiten": {}, "runden": 0, "fehler": []}
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=False)
        guest.shell()
        guest.dhcp()
        guest.desktop()
        mark = guest.mark()
        guest.launch("ladybird")
        guest.wait("LINUXRUN OUT " + b"ZEHOS_FRAME ".hex().upper(), 180, mark)  # Ausgabe der Prozesse kommt hexkodiert
        time.sleep(5)

        for index, address in enumerate(a for a in args.idle_urls.split(",") if a):
            run.url(guest, address, new_tab=index > 0)
            white = 0
            started = time.monotonic()
            while time.monotonic() - started < args.idle and not run.ended():
                white += run.photo(guest, f"idle-{index}", check_white=True)
                time.sleep(1.4)
            result["seiten"][address] = {"weisse_fotos": white, "ende": run.ended()}
            if white:
                result["fehler"].append(f"{address}: {white} weiße Fotos nach dem Laden")

        tabs = len(result["seiten"])
        for number in range(1, args.rounds + 1):
            if run.ended():
                break
            while tabs < args.tabs:
                run.url(guest, TAB_URLS[(tabs + number) % len(TAB_URLS)], new_tab=True)
                tabs += 1
            for _ in range(tabs):
                guest.qmp.tap("ctrl", "pgdn")
                time.sleep(2)
                if run.photo(guest, f"r{number}-tab", check_white=True):
                    result["fehler"].append(f"Runde {number}: weißer Tab nach dem Wechsel")
            # Bis auf zwei: Geht ein Strg+T verloren, schlösse ein Strg+W zu viel sonst den letzten Tab und damit Ladybird (Ende mit 0).
            while tabs > 2 and not run.ended():
                guest.qmp.tap("ctrl", "w")
                tabs -= 1
                time.sleep(3)
            result["runden"] = number
        if run.ended():
            result["fehler"].append("Ladybird endete vor dem Schließen")
    finally:
        text = run.serial() if (args.work / "serial.log").exists() else ""
        result["marken"] = failures(text)
        for name, count in result["marken"].items():
            if count:
                result["fehler"].append(f"{name}: {count}")
        result["fotos"] = run.photos
        (args.work / "ergebnis.json").write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
        if vm.poll() is None:
            vm.kill()
            vm.wait()
    print(json.dumps({k: v for k, v in result.items() if k != "fotos"}, ensure_ascii=False), flush=True)
    return 1 if result["fehler"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
