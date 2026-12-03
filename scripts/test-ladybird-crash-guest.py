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


def find_window(guest, helpers, window, background: bytes, name: str, seconds: float):
    picture = helpers["Picture"]
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        frame = picture(guest.shot(name))
        origin = window["content_origin"](frame, background)
        if origin is not None:
            return frame, origin
        time.sleep(1)
    return None, None


def compare_content(guest, window, compare, reference: Path, frame, origin, name: str):
    x, y = origin
    width, height = window["FRAME_SIZE"]
    content = guest.work / f"{name}.png"
    window["save_rgb_png"](content, (frame.row(row, x, x + width) for row in range(y, y + height)))
    return compare(reference, content)


def wait_identical(guest, helpers, window, compare, reference: Path, background: bytes, name: str, seconds: float):
    """Wartet auf den Fensterinhalt ohne abweichendes Pixel; liefert (Sekunden, letztes Vergleichsergebnis)."""
    started = time.monotonic()
    result = None
    while time.monotonic() - started < seconds:
        frame, origin = find_window(guest, helpers, window, background, name, 2)
        if origin is not None:
            result = compare_content(guest, window, compare, reference, frame, origin, name)
            if result is not None and result[3] == 0:
                return time.monotonic() - started, result, origin
        time.sleep(1)
    return None, result, None


def cycle(guest, helpers, window, compare, reference: Path, background: bytes, service: str, run: int,
          restart_seconds: float) -> dict:
    rechner = helpers["rechner"]
    row = {"dienst": service, "lauf": run}
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", 180, mark)
    guest.wait("LINUXRUN OUT " + window["FRAME_MARK"].hex().upper(), 180, mark)
    guest.qmp.move(8, 8, *guest.size)
    seconds, result, origin = wait_identical(guest, helpers, window, compare, reference, background,
                                             f"{service}-{run}-start", 60)
    if origin is None:
        raise RuntimeError(f"Startbild weicht ab: {result}")

    # Textshell über ein fokussiertes Terminal (wie die Gesamtprobe in test-ladybird-window-guest.py).
    guest.launch("Terminal")
    time.sleep(1)
    guest.shell()
    before = processes(guest, rechner)
    row["prozesse_vorher"] = len(before)
    old = named(before, service)
    if not old:
        raise RuntimeError(f"{service} läuft nicht: {sorted(set(before.values()))}")
    kill_mark = guest.mark()
    killed_at = time.monotonic()
    guest.qmp.line(f"lbprobe kill {service}")
    guest.wait(f"LBPROBE KILL {service} n=", 15, kill_mark)
    row["beendet"] = sorted(old)

    restarted = None
    after: dict[int, str] = {}
    while time.monotonic() - killed_at < restart_seconds:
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
    row["shell"] = True  # processes() hat in der Textshell geantwortet

    if row["lauf_lebt"]:
        x, y = origin
        guest.qmp.click(x + 150, y - 20, *guest.size)  # Titelleiste: Ladybird nach vorn und fokussiert
        guest.qmp.move(8, 8, *guest.size)
        time.sleep(1)
        guest.qmp.tap("f5")
        seconds, result, origin = wait_identical(guest, helpers, window, compare, reference, background,
                                                 f"{service}-{run}-f5", 60)
        row["f5_bild"] = None if seconds is None else round(seconds, 1)
        row["f5_vergleich"] = None if result is None else list(result)
        if origin is None:
            frame, origin = find_window(guest, helpers, window, background, f"{service}-{run}-fenster", 5)
    close_mark = guest.mark()
    if row["lauf_lebt"] and origin is not None:
        x, y = origin
        started = time.monotonic()
        guest.qmp.click(x + window["FRAME_SIZE"][0] - 18, y - 20, *guest.size)
        try:
            ended = rechner.wait_at(guest, "LINUXRUN END", 20, close_mark)
            row["schliessen_s"] = round(ended - started, 2)
        except TimeoutError:
            row["schliessen_s"] = None
    elif row["lauf_lebt"]:
        row["schliessen_s"] = None  # Fenster nicht gefunden
    output = rechner.serial_since(guest, mark)
    end = re.search(r"LINUXRUN END ([^\r\n]*)", output)
    row["ende"] = end[1] if end else None
    row["fenster_signal"] = re.findall(r"LINUXRUN WINDOW (SIGTERM|SIGKILL)", output)
    row["frames"] = len(window["frame_dimensions"](output))
    if end is None:
        raise RuntimeError(f"Ladybird endet nicht: {row}")
    row["sauber"] = row["ende"].startswith("exit 0") and not row["fenster_signal"]
    return row


def table(rows: list[dict]) -> str:
    lines = ["| Dienst | Lauf | Neustart | F5: Bild gleich | Desktop/Shell | Ende | Schließen |",
             "| --- | ---: | --- | --- | --- | --- | --- |"]
    for r in rows:
        restart = "nein" if r["neustart_s"] is None else f"ja, {r['neustart_s']} s"
        f5 = "—" if "f5_bild" not in r else ("nein" if r["f5_bild"] is None else f"ja, {r['f5_bild']} s")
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
    parser.add_argument("--reference", type=Path, required=True, help="Linux-Referenz aus dem 798x519-Viewport")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--runs", type=int, default=3, help="Läufe je Dienst")
    parser.add_argument("--services", default=",".join(SERVICES))
    parser.add_argument("--restart-seconds", type=float, default=30)
    args = parser.parse_args()
    services = [s for s in args.services.split(",") if s]
    if args.runs < 1 or not services or any(s not in SERVICES for s in services):
        parser.error("--runs positiv, --services aus " + ",".join(SERVICES))
    work = args.work.resolve()
    if work.is_relative_to(args.repo.resolve()):
        parser.error("--work darf nicht im Testrepo liegen")
    work.mkdir(parents=True)

    window = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    reference = window["visible_reference"](args.reference.resolve(), work, png["dekodiere"])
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
        guest.pkg("native update --from /data/testrepo", f"Katalog v2 geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "native install --from /data/testrepo ladybird", "v2 installiert:", packages)
        guest.desktop()
        for run in range(1, args.runs + 1):
            for service in services:
                row = cycle(guest, helpers, window, png["vergleiche"], reference, background, service, run,
                            args.restart_seconds)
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
