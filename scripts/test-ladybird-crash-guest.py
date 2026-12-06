#!/usr/bin/env python3
"""N6-G: beendet Ladybird-Dienste im ZehOS-Gast mit SIGKILL und hält fest, wie Hub, Seite, Desktop und Shell reagieren.

Braucht eine ISO mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true -p:ZehOSLinuxKillProbe=true (Shellbefehl lbprobe) und das signierte
Ladybird-Testrepo samt Linux-Referenz wie scripts/test-ladybird-window-guest.py. Je Dienst und Lauf ein eigener Ladybird-Start:
Bild prüfen, Dienst über die Textshell beenden, Neustart an einer neuen PID desselben Programms erkennen, F5 im Fenster, Bild erneut
vergleichen, Fenster über X schließen. Ein fehlender Neustart ist ein Messergebnis, kein Abbruch; ein nicht mehr bedienbarer Desktop
oder eine stehende Shell bricht ab.
"""

import argparse
import json
import re
import runpy
import time
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
SERVICES = ("WebContent", "RequestServer", "ImageDecoder", "Compositor")
PS_LINE = re.compile(r"LBPROBE PS pid=(\d+) exe=(\S+)")


def processes(guest, rechner) -> dict[int, str]:
    """Liest die lebenden Prozesse des Laufs über lbprobe ps (Textshell muss aktiv sein)."""
    for _ in range(3):
        mark = guest.mark()
        guest.qmp.line("lbprobe ps")
        try:
            guest.wait("LBPROBE PS END", 15, mark)
        except (RuntimeError, TimeoutError):
            continue  # getippte Zeile verloren
        return {int(pid): exe for pid, exe in PS_LINE.findall(rechner.serial_since(guest, mark))}
    raise RuntimeError("lbprobe ps antwortet nicht; Shell nicht bedienbar")


def named(table: dict[int, str], service: str) -> set[int]:
    return {pid for pid, exe in table.items() if exe.rsplit("/", 1)[-1] == service}


def find_window(guest, helpers, window, chrome, background: bytes, name: str, seconds: float):
    """Seitenursprung (unter der Leiste, wie content_origin der Fensterprobe)."""
    picture = helpers["Picture"]
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        frame = picture(guest.shot(name))
        origin = window["content_origin"](frame, background, chrome)
        if origin is not None:
            return frame, origin
        time.sleep(1)
    return None, None


def save_content(guest, window, frame, origin, name: str) -> Path:
    """Seitenbereich ohne Leiste; Größe aus der Ausbaustufe (P1: 798x475)."""
    x, y = origin
    width, height = window["chrome"].page_size()
    content = guest.work / f"{name}.png"
    window["save_rgb_png"](content, (frame.row(row, x, x + width) for row in range(y, y + height)), (width, height))
    return content


def grab(guest, helpers, window, origin, name: str) -> Path:
    """Fensterinhalt am festen Ursprung (das Fenster bewegt sich in der Probe nicht)."""
    return save_content(guest, window, helpers["Picture"](guest.shot(name)), origin, name)


def stable_content(guest, helpers, window, compare, origin, name: str, seconds: float, differ_from: Path | None = None):
    """Inhalt, sobald zwei Aufnahmen im Abstand von 1 s gleich sind (und, falls angegeben, sich von differ_from unterscheiden)."""
    started = time.monotonic()
    previous = None
    step = 0
    while time.monotonic() - started < seconds:
        step += 1
        current = grab(guest, helpers, window, origin, f"{name}-{step}")
        if previous is not None:
            result = compare(previous, current)
            if result is not None and result[3] == 0:
                other = compare(differ_from, current) if differ_from is not None else None
                if differ_from is None or other is None or other[3] > 0:
                    return current
        previous = current
        time.sleep(1)
    return None


def wait_identical(guest, helpers, window, compare, reference: Path, origin, name: str, seconds: float):
    """Wartet auf den Fensterinhalt ohne abweichendes Pixel; (Sekunden oder None, letztes Vergleichsergebnis)."""
    started = time.monotonic()
    result = None
    step = 0
    while time.monotonic() - started < seconds:
        step += 1
        result = compare(reference, grab(guest, helpers, window, origin, f"{name}-{step}"))
        if result is not None and result[3] == 0:
            return time.monotonic() - started, result
        time.sleep(1)
    return None, result


def close_terminal(guest) -> None:
    """Schließt das zuvor geöffnete, nach F4 wieder fokussierte Terminal; sonst verdecken gestaffelte Terminals die Ladybird-Titelleiste."""
    guest.qmp.line("exit")
    time.sleep(1)


def chord(guest, modifier: str, key: str) -> None:
    guest.qmp.key(modifier, True)
    try:
        guest.qmp.tap(key)
    finally:
        guest.qmp.key(modifier, False)


def cycle(guest, helpers, window, compare, background: bytes, service: str, run: int, args) -> dict:
    rechner = helpers["rechner"]
    row = {"dienst": service, "lauf": run}
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", 180, mark)
    guest.wait("LINUXRUN OUT " + window["FRAME_MARK"].hex().upper(), 180, mark)
    guest.qmp.move(8, 8, *guest.size)
    chrome = window["chrome"]
    _, origin = find_window(guest, helpers, window, chrome, background, f"{service}-{run}-fenster", 90)
    if origin is None:
        raise RuntimeError("Ladybird-Fenster nicht gefunden")
    # origin ist der Seitenursprung (Textfeld relativ dazu), Titelleiste und X hängen am Fensterursprung.
    x, y = origin
    wx, wy = chrome.window(origin)
    # Vergleichsbild ist der eigene Fensterinhalt nach dem Start, nicht die Linux-Referenz: die Startseite des Testsatzes kann
    # eine andere sein (E2: Formular). F5 muss genau diesen Inhalt wiederherstellen.
    baseline = stable_content(guest, helpers, window, compare, origin, f"{service}-{run}-start", 90)
    if baseline is None:
        raise RuntimeError("Kein stabiles Startbild im Ladybird-Fenster")
    if service == "ImageDecoder" and args.image_url:
        # ImageDecoder startet erst mit dem ersten Bild: Bildseite über die Adresszeile (ab E3).
        chord(guest, "ctrl", "l")
        time.sleep(1)
        guest.qmp.line(args.image_url)
        guest.qmp.move(8, 8, *guest.size)
        baseline = stable_content(guest, helpers, window, compare, origin, f"{service}-{run}-bild", 60, differ_from=baseline)
        row["bildseite"] = baseline is not None
        if baseline is None:
            raise RuntimeError("Bildseite nicht geladen")
    elif args.field:
        # Nachweis, dass F5 wirklich neu lädt: Text im Formularfeld, den nur ein neues Dokument wieder leert.
        fx, fy = args.field
        guest.qmp.click(x + fx, y + fy, *guest.size)
        guest.qmp.text("Abc")
        guest.qmp.move(8, 8, *guest.size)
        row["feld_geaendert"] = stable_content(guest, helpers, window, compare, origin, f"{service}-{run}-feld", 30,
                                               differ_from=baseline) is not None

    # Textshell über ein fokussiertes Terminal (wie die Gesamtprobe in test-ladybird-window-guest.py).
    guest.launch("Terminal")
    time.sleep(1)
    guest.shell()
    before = processes(guest, rechner)
    row["prozesse_vorher"] = len(before)
    old = named(before, service)
    row["lief"] = bool(old)
    if not old:
        # ImageDecoder ohne Bildseite: nichts zu beenden. Das ist ein Ergebnis, kein Abbruch.
        print(f"{service} läuft nicht: {sorted(set(before.values()))}", flush=True)
    killed_at = time.monotonic()
    if old:
        kill_mark = guest.mark()
        guest.qmp.line(f"lbprobe kill {service}")
        guest.wait(f"LBPROBE KILL {service} n=", 15, kill_mark)
    row["beendet"] = sorted(old)

    restarted = None
    after: dict[int, str] = {}
    while old and time.monotonic() - killed_at < args.restart_seconds:
        time.sleep(2)
        after = processes(guest, rechner)
        fresh = named(after, service) - old
        if fresh:
            restarted = time.monotonic() - killed_at
            row["neu"] = sorted(fresh)
            break
    row["neustart_s"] = None if restarted is None else round(restarted, 1)
    row["prozesse_nachher"] = len(after)
    row["lauf_lebt"] = "LINUXRUN END" not in rechner.serial_since(guest, mark)

    mark_desktop = guest.mark()
    guest.desktop()
    row["desktop"] = "Desktop ist bereit" in rechner.serial_since(guest, mark_desktop)
    close_terminal(guest)
    row["shell"] = True  # processes() hat in der Textshell geantwortet

    if row["lauf_lebt"]:
        guest.qmp.click(wx + 150, wy - 20, *guest.size)  # Titelleiste: Ladybird nach vorn und fokussiert
        guest.qmp.move(8, 8, *guest.size)
        time.sleep(1)
        guest.qmp.tap("f5")
        seconds, result = wait_identical(guest, helpers, window, compare, baseline, origin, f"{service}-{run}-f5", 60)
        row["f5_bild"] = None if seconds is None else round(seconds, 1)
        row["f5_vergleich"] = None if result is None else list(result)
        # Nach F5: läuft der Dienst (wieder)? ImageDecoder startet Ladybird erst bei Bedarf neu.
        guest.launch("Terminal")
        time.sleep(1)
        guest.shell()
        row["nach_f5"] = sorted(named(processes(guest, rechner), service))
        guest.desktop()
        close_terminal(guest)
        guest.qmp.click(wx + 150, wy - 20, *guest.size)
        time.sleep(1)
    close_mark = guest.mark()
    if "LINUXRUN END" not in rechner.serial_since(guest, mark):
        started = time.monotonic()
        guest.qmp.click(wx + window["FRAME_SIZE"][0] - 18, wy - 20, *guest.size)
        try:
            ended = rechner.wait_at(guest, "LINUXRUN END", 20, close_mark)
            row["schliessen_s"] = round(ended - started, 2)
        except TimeoutError:
            row["schliessen_s"] = None
    output = rechner.serial_since(guest, mark)
    end = re.search(r"LINUXRUN END ([^\r\n]*)", output)
    row["ende"] = end[1] if end else None
    row["fenster_signal"] = re.findall(r"LINUXRUN WINDOW (SIGTERM|SIGKILL)", output)
    if end is None:
        raise RuntimeError(f"Ladybird endet nicht: {row}")
    row["sauber"] = row["ende"].startswith("exit 0") and not row["fenster_signal"]
    return row


def table(rows: list[dict]) -> str:
    lines = ["| Dienst | Lauf | Neustart | F5: Bild gleich | Desktop/Shell | Ende | Schließen |",
             "| --- | ---: | --- | --- | --- | --- | --- |"]
    for r in rows:
        restart = ("lief nicht" if not r["lief"] else "nein" if r["neustart_s"] is None
                   else f"ja, {r['neustart_s']} s")
        f5 = "—" if "f5_bild" not in r else ("nein" if r["f5_bild"] is None else f"ja, {r['f5_bild']} s")
        if r.get("feld_geaendert"):
            f5 += " (Feld geleert)" if r.get("f5_bild") is not None else " (Feld bleibt)"
        signals = "+".join(r["fenster_signal"])
        end = (r["ende"] or "?") + (f" nach {signals}" if signals else "")
        close = "—" if r.get("schliessen_s") is None else f"{r['schliessen_s']} s"
        lines.append(f"| {r['dienst']} | {r['lauf']} | {restart} | {f5} | "
                     f"{'ja' if r['desktop'] and r['shell'] else 'nein'} | {end} | {close} |")
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True, help="Linux-Referenz derselben Seite, mindestens so hoch wie die Seite (P1: 798x475)")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--chrome", default="P1", help="Ausbaustufe der Leiste wie in test-ladybird-window-guest.py")
    parser.add_argument("--runs", type=int, default=3, help="Läufe je Dienst")
    parser.add_argument("--services", default=",".join(SERVICES))
    parser.add_argument("--restart-seconds", type=float, default=30)
    parser.add_argument("--image-url", help="Bildseite für ImageDecoder, über Strg+L geladen (Frontend ab E3)")
    parser.add_argument("--field", type=lambda v: tuple(int(n) for n in v.split(",")), default=(190, 130),
                        help="x,y eines Textfelds der Startseite relativ zum Inhalt (Nachweis für F5)")
    parser.add_argument("--no-field", dest="field", action="store_const", const=None, help="kein Textfeld-Nachweis")
    args = parser.parse_args()
    services = [s for s in args.services.split(",") if s]
    if args.runs < 1 or not services or any(s not in SERVICES for s in services):
        parser.error("--runs positiv, --services aus " + ",".join(SERVICES))
    work = args.work.resolve()
    if work.is_relative_to(args.repo.resolve()):
        parser.error("--work darf nicht im Testrepo liegen")
    work.mkdir(parents=True)

    window = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
    if args.chrome not in window["CHROME_LEVELS"]:
        parser.error("--chrome aus " + ",".join(sorted(window["CHROME_LEVELS"])))
    window["chrome"] = window["Chrome"](args.chrome)
    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    reference = window["visible_reference"](args.reference.resolve(), work, png["dekodiere"],
                                         window["chrome"].page_size())
    _, _, rows, bpp, _ = png["dekodiere"](reference)
    background = bytes(rows[0][:3])
    tools = package_guest["load_tools"]()
    disk = work / "data.qcow2"
    package_guest["create_disk"](args.repo.resolve(), disk)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None, memory="2048M")
    guest = tools.Guest(work, port, "", time.monotonic())
    results: list[dict] = []
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        packages = package_guest["PACKAGES"] + ("libzehos",)
        guest.pkg("update --from /data/testrepo", f"keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "install --from /data/testrepo ladybird", ("ladybird",), packages)
        guest.desktop()
        for run in range(1, args.runs + 1):
            for service in services:
                row = cycle(guest, helpers, window, png["vergleiche"], background, service, run, args)
                results.append(row)
                print("LADYBIRD_CRASH " + json.dumps(row, ensure_ascii=False), flush=True)
                (work / "ergebnis.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")
        print(table(results), flush=True)
        return 0
    finally:
        if results:
            (work / "tabelle.md").write_text(table(results) + "\n", encoding="utf-8")
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    raise SystemExit(main())
