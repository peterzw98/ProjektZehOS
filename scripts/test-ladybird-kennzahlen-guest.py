#!/usr/bin/env python3
"""N6-H2: misst Ladybird im ZehOS-Gast (Startzeit, PSS-Summe, Dauerlauf, RAM-Stufen) auf dem E2-Testsatz.

Zwei Schritte, damit die Paketinstallation (Minuten) nicht in jeder Messung steckt:

  vorbereiten  Testrepo auf eine neue Datenplatte, im Gast installieren, mit "shutdown" aushängen und ausschalten.
  messen       Wegwerf-Overlay der vorbereiteten Platte, Neustart mit --memory/--smp, dann --runs Zyklen:
               Terminal, Textshell, "lbprobe pss" ohne Lauf (freie Frames vorher) -> Menüstart -> erstes ZEHOS_FRAME (Startzeit)
               -> Startseite sichtbar -> Link zu static.html -> Bild gleich der Linux-Referenz -> Terminal, Textshell,
               "lbprobe pss" (Rss/Pss je Prozess wie smaps_rollup, freie Frames nachher) -> X -> exit 0.

PSS zählt nur die Seiten der Prozesse; Seitentabellen, Kernelstacks und Kernelpuffer des Laufs fehlen darin. frames_mib (freie
Benutzerframes vorher minus nachher, beide mit offenem Terminal) enthält sie, dazu alles, was der Desktop in der Zeit belegt.

Braucht eine ISO mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true -p:ZehOSLinuxKillProbe=true (Shellbefehl lbprobe mit "pss") und dem
Herausgeberschlüssel des Testrepos. Die Fenstergeometrie (kein Leistenbereich, 798x519, Link bei 120,55) gilt für den E2-Satz
(Startseite zehos-start.html); spätere Sätze mit Leiste brauchen eine Anpassung. Ergebnisse als JSON-Zeilen in <work>/ergebnisse.jsonl.
Die Startzeit läuft vom Enter im Startmenü bis zur ersten ZEHOS_FRAME-Ausgabe in den dekodierten LINUXRUN-OUT-Zeilen (Abfrage alle
50 ms); die serielle
Ausgabe kann die Marke etwas verzögern, der Wert ist daher eine obere Schranke.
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
FRAME_SIZE = (798, 519)
FRAME_MARK = b"ZEHOS_FRAME 798x519 xrgb8888 stride_px="
FORM_MARK = ((42, 40), (34, 68, 136))
LINK = (120, 55)
PSS_LINE = re.compile(r"LBPROBE PSS pid=(\d+) exe=(\S+) ((?:\w+=\d+ ?)+)")
PSS_END = re.compile(r"LBPROBE PSS END n=(\d+) frei_mib=(\d+) gesamt_mib=(\d+)")
NORUN = re.compile(r"LBPROBE NORUN frei_mib=(\d+) gesamt_mib=(\d+)")
OUT_LINE = re.compile(r"LINUXRUN OUT ([0-9A-Fa-f]+)")
CLOSE_LIMIT = 5.0


def content_origin(picture, background: bytes):
    """Ursprung des 798x519-Inhalts ohne Leiste (wie test-ladybird-window-guest.py im E2-Stand) oder None."""
    width, height = FRAME_SIZE
    stripe = background * width
    for y in range(40, picture.height - height + 1):
        row = picture.row(y, 0, picture.width)
        offset = row.find(stripe)
        if offset < 0:
            continue
        x = (offset + 2) // 3
        if x < 1 or x + width >= picture.width or row[3 * x:3 * (x + width)] != stripe:
            continue
        if picture.at(x - 1, y) == tuple(background) or picture.at(x + width, y) == tuple(background):
            continue
        if picture.row(y - 1, x, x + width) != stripe:
            return x, y
    return None


def parse_pss(text: str) -> dict:
    """Erste vollständige lbprobe-pss-Antwort in text (Prozesszeilen bis zur ersten Endzeile); Pss-Summe in KiB.

    Mehr oder weniger Prozesszeilen als n= heißt: Zeilen fehlen oder eine verspätete erste Antwort überlappt mit einer neuen.
    """
    end = PSS_END.search(text)
    if end is None:
        raise ValueError("lbprobe pss: keine Endzeile")
    processes = []
    for pid, exe, values in PSS_LINE.findall(text[:end.start()]):
        fields = {key: int(value) for key, value in (item.split("=", 1) for item in values.split())}
        if "Pss" not in fields or "Rss" not in fields:
            raise ValueError(f"lbprobe pss: Pss oder Rss fehlt bei pid {pid}")
        processes.append({"pid": int(pid), "exe": exe, **fields})
    pids = [p["pid"] for p in processes]
    if not processes or int(end[1]) != len(processes) or len(set(pids)) != len(pids):
        raise ValueError(f"lbprobe pss: n={end[1]}, aber {len(processes)} Prozesszeilen (PIDs {pids}); "
                         "Zeilen verloren oder zwei Antworten überlappen")
    services: dict[str, int] = {}
    for p in processes:
        name = p["exe"].rsplit("/", 1)[-1]
        services[name] = services.get(name, 0) + p["Pss"]
    return {"prozesse": processes, "pss_kib": sum(p["Pss"] for p in processes),
            "rss_kib": sum(p["Rss"] for p in processes), "dienste_pss_kib": services,
            "frei_mib": int(end[2]), "gesamt_mib": int(end[3])}


def serial(guest) -> str:
    return (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")


def wait_fast(guest, text: str, timeout: float, mark: int) -> float:
    """Wie rechner.wait_at, aber im 50-ms-Takt; liefert den Zeitpunkt (monotonic) des ersten Treffers."""
    until = time.monotonic() + timeout
    while time.monotonic() < until:
        if text in serial(guest)[mark:]:
            return time.monotonic()
        time.sleep(0.05)
    raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")


def output_bytes(text: str) -> bytes:
    """Programmausgabe aus den LINUXRUN-OUT-Zeilen; seit LinuxRunMirror kann eine Ausgabe auf mehrere Zeilen verteilt sein."""
    data = b""
    for value in OUT_LINE.findall(text):
        try:
            data += bytes.fromhex(value)
        except ValueError:
            continue  # von fremder Debugausgabe zerteilte Zeile
    return data


def wait_frame(guest, timeout: float, mark: int) -> float:
    """Wartet im 50-ms-Takt auf FRAME_MARK in der dekodierten Ausgabe seit mark; liefert den Zeitpunkt des Treffers."""
    until = time.monotonic() + timeout
    while time.monotonic() < until:
        if FRAME_MARK in output_bytes(serial(guest)[mark:]):
            return time.monotonic()
        time.sleep(0.05)
    raise TimeoutError(f"Kein {FRAME_MARK!r} nach {timeout:.0f} s")


def launch(guest, name: str) -> float:
    """Startmenü wie Guest.launch; liefert den Zeitpunkt direkt vor dem Enter (Auswahl im Menü)."""
    guest.qmp.tap("alt", "f1")
    time.sleep(0.5)
    for _ in range(guest.search):
        guest.qmp.tap("backspace", hold=0.02)
    guest.qmp.text(name)
    guest.search = len(name)
    time.sleep(0.5)
    started = time.monotonic()
    guest.qmp.tap("ret")
    return started


def probe_pss(guest) -> dict:
    """lbprobe pss in der Textshell. Eine nach dem Wiederholen doch noch eintreffende erste Antwort erkennt parse_pss als Überlappung."""
    for attempt in range(3):
        mark = guest.mark()
        guest.qmp.line("lbprobe pss")
        try:
            guest.wait("LBPROBE PSS END", 30, mark)
        except (RuntimeError, TimeoutError):
            print(f"lbprobe pss: keine Antwort (Versuch {attempt + 1}), wiederhole", flush=True)
            continue  # getippte Zeile verloren
        time.sleep(0.3)
        return parse_pss(serial(guest)[mark:])
    raise RuntimeError("lbprobe pss antwortet nicht")


def free_before(guest) -> int:
    """Freie Frames ohne Linux-Lauf, im selben Zustand wie die PSS-Aufnahme (Terminal offen, Textshell aktiv)."""
    launch(guest, "Terminal")
    time.sleep(1)
    guest.shell()
    try:
        for attempt in range(3):
            mark = guest.mark()
            guest.qmp.line("lbprobe pss")
            try:
                guest.wait("LBPROBE NORUN", 30, mark)
            except (RuntimeError, TimeoutError):
                print(f"lbprobe pss (ohne Lauf): keine Antwort (Versuch {attempt + 1}), wiederhole", flush=True)
                continue
            time.sleep(0.3)
            found = NORUN.search(serial(guest)[mark:])
            if found is None:
                raise ValueError("LBPROBE NORUN ohne frei_mib (ISO vor N6-H2-Review)")
            return int(found[1])
        raise RuntimeError("lbprobe pss (ohne Lauf) antwortet nicht")
    finally:
        guest.desktop()
        guest.qmp.line("exit")
        time.sleep(1)


def cycle(guest, picture, compare, reference: Path, background: bytes, run: int) -> dict:
    row: dict = {"lauf": run}
    row["frei_vorher_mib"] = free_before(guest)
    mark = guest.mark()
    started = launch(guest, "Ladybird")
    timeout = 600 if guest.accel == "tcg" else 180
    row["begin_s"] = round(wait_fast(guest, "LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", timeout, mark) - started, 2)
    row["erstes_bild_s"] = round(wait_frame(guest, timeout, mark) - started, 2)
    guest.qmp.move(8, 8, *guest.size)

    origin = None
    until = time.monotonic() + 90
    while time.monotonic() < until:
        screen = picture(guest.shot(f"start-{run}"))
        origin = content_origin(screen, b"\xff\xff\xff")
        if origin is not None and screen.at(origin[0] + FORM_MARK[0][0], origin[1] + FORM_MARK[0][1]) == FORM_MARK[1]:
            row["startseite_sichtbar_s"] = round(time.monotonic() - started, 2)
            break
        time.sleep(0.3)
    else:
        raise RuntimeError("Startseite nicht sichtbar")
    x, y = origin

    guest.qmp.click(x + LINK[0], y + LINK[1], *guest.size)
    guest.qmp.move(8, 8, *guest.size)
    clicked = time.monotonic()
    result = None
    until = time.monotonic() + 90
    while time.monotonic() < until:
        frame = picture(guest.shot(f"static-{run}"))
        content = guest.work / f"static-{run}.png"
        rows = (frame.row(r, x, x + FRAME_SIZE[0]) for r in range(y, y + FRAME_SIZE[1]))
        save_png(content, rows)
        result = compare(reference, content)
        if result is not None and result[3] == 0:
            row["static_s"] = round(time.monotonic() - clicked, 2)
            break
        time.sleep(0.5)
    else:
        raise RuntimeError(f"static.html weicht ab (Breite, Höhe, Max-RGB, Pixel, Gesamt): {result}")
    row["pixel"] = f"{result[3]}/{result[4]}"

    launch(guest, "Terminal")
    time.sleep(1)
    guest.shell()
    pss = probe_pss(guest)
    row.update({key: pss[key] for key in ("pss_kib", "rss_kib", "dienste_pss_kib", "frei_mib", "gesamt_mib")})
    row["frames_mib"] = row["frei_vorher_mib"] - pss["frei_mib"]
    row["prozesse"] = len(pss["prozesse"])
    row["pss_je_prozess"] = [{k: p[k] for k in ("pid", "exe", "Rss", "Pss")} for p in pss["prozesse"]]
    guest.desktop()
    guest.qmp.line("exit")  # Terminal schließen, sonst verdeckt es gestaffelt die Ladybird-Titelleiste
    time.sleep(1)

    if "LINUXRUN END" in serial(guest)[mark:]:
        raise RuntimeError("Ladybird endete vor dem Schließen")
    guest.qmp.click(x + 150, y - 20, *guest.size)  # Titelleiste: nach vorn
    time.sleep(1)
    close_mark = guest.mark()
    begun = time.monotonic()
    guest.qmp.click(x + FRAME_SIZE[0] - 18, y - 20, *guest.size)
    try:
        row["schliessen_s"] = round(wait_fast(guest, "LINUXRUN END", 30, close_mark) - begun, 2)
    except TimeoutError:
        row["schliessen_s"] = None
    time.sleep(0.5)
    output = serial(guest)[close_mark:]
    end = re.search(r"LINUXRUN END ([^\r\n]*)", output)
    row["ende"] = end[1] if end else None
    row["fenster_signal"] = re.findall(r"LINUXRUN WINDOW (SIG\w+)", output)
    row["ok"] = bool(end and end[1].startswith("exit 0") and not row["fenster_signal"]
                     and row["schliessen_s"] is not None and row["schliessen_s"] <= CLOSE_LIMIT)
    if end is None:
        raise RuntimeError("Ladybird endet nicht nach X")
    return row


def save_png(path: Path, rows) -> None:
    import struct
    import zlib

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    header = struct.pack(">IIBBBBB", *FRAME_SIZE, 8, 2, 0, 0, 0)
    raw = b"".join(b"\0" + r for r in rows)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def boot(tools, iso: Path, disk: Path, work: Path, accel: str, memory: str, smp: int):
    os.environ["ZEHOS_QEMU_SMP"] = str(smp)
    port = tools.free_port()
    vm = tools.start_qemu(iso, disk, work, port, accel, None, memory=memory)
    guest = tools.Guest(work, port, "", time.monotonic(), accel=accel)
    return vm, guest


def prepare(args, tools, package_guest) -> int:
    disk = args.disk.resolve()
    if disk.exists():
        raise SystemExit(f"{disk} existiert schon")
    package_guest["create_disk"](args.repo.resolve(), disk)
    vm, guest = boot(tools, args.iso.resolve(), disk, args.work, args.accel, "2048M", args.smp)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        packages = package_guest["PACKAGES"] + ("libzehos",)
        guest.pkg("native update --from /data/testrepo", f"Katalog v2 geladen (Generation 1, {len(packages)} Pakete).")
        begun = time.monotonic()
        package_guest["check_packages"](guest, "native install --from /data/testrepo ladybird", "v2 installiert:", packages)
        print(f"KENNZAHL installation_s={time.monotonic() - begun:.0f}", flush=True)
        guest.qmp.line("shutdown")
        vm.wait(timeout=180)
        print(f"KENNZAHL vorbereitet {disk} exit={vm.returncode}", flush=True)
        return 0 if vm.returncode == 0 else 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


def measure(args, tools) -> int:
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    reference = args.reference.resolve()
    width, height, rows, _, used = png["dekodiere"](reference)
    if (width, height, used) != (*FRAME_SIZE, 3):
        raise SystemExit("Referenz muss 798x519 RGB sein")
    background = bytes(rows[0][:3])
    disk = args.work / "overlay.qcow2"
    qemu_img, env = tools.qemu_img()
    subprocess.run([*qemu_img, "create", "-q", "-f", "qcow2", "-b", str(args.disk.resolve()), "-F", "qcow2", str(disk)],
                   check=True, env=env)
    vm, guest = boot(tools, args.iso.resolve(), disk, args.work, args.accel, args.memory, args.smp)
    results = args.work / "ergebnisse.jsonl"
    passed = 0
    try:
        booted = time.monotonic()
        guest.wait("Desktop ist bereit", 600 if args.accel == "tcg" else 240)
        guest.connect()
        time.sleep(1)
        guest.login(first=False)
        print(f"KENNZAHL boot_bis_login_s={time.monotonic() - booted:.0f}", flush=True)
        for run in range(1, args.runs + 1):
            try:
                row = cycle(guest, helpers["Picture"], png["vergleiche"], reference, background, run)
            except (RuntimeError, TimeoutError, ValueError) as error:
                row = {"lauf": run, "ok": False, "fehler": str(error)}
                guest.shot(f"fehler-{run}")
            row.update({"accel": args.accel, "smp": args.smp, "memory": args.memory})
            with results.open("a", encoding="utf-8") as handle:
                handle.write(json.dumps(row, ensure_ascii=False) + "\n")
            brief = {k: row.get(k) for k in ("lauf", "ok", "erstes_bild_s", "startseite_sichtbar_s", "static_s", "pss_kib",
                                             "prozesse", "frei_vorher_mib", "frei_mib", "frames_mib", "schliessen_s", "ende", "fehler")}
            print("KENNZAHL " + json.dumps(brief, ensure_ascii=False), flush=True)
            if not row["ok"]:
                if "fehler" in row:
                    break  # Zustand unbekannt: kein weiterer Lauf in diesem Gast
                continue
            passed += 1
        print(f"KENNZAHL ergebnis {passed}/{args.runs} accel={args.accel} smp={args.smp} memory={args.memory}", flush=True)
        return 0 if passed == args.runs else 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
        disk.unlink(missing_ok=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("schritt", choices=("vorbereiten", "messen"))
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--disk", type=Path, required=True, help="vorbereitete Datenplatte (qcow2); messen ändert sie nicht")
    parser.add_argument("--work", type=Path, required=True, help="neues Arbeitsverzeichnis")
    parser.add_argument("--repo", type=Path, help="Testrepo (nur vorbereiten)")
    parser.add_argument("--reference", type=Path, help="Linux-Referenz static.html, 798x519 (nur messen)")
    parser.add_argument("--accel", choices=("kvm", "tcg"), default="kvm")
    parser.add_argument("--smp", type=int, default=4)
    parser.add_argument("--memory", default="2048M")
    parser.add_argument("--runs", type=int, default=1)
    args = parser.parse_args()
    if args.schritt == "vorbereiten" and args.repo is None:
        parser.error("vorbereiten braucht --repo")
    if args.schritt == "messen" and (args.reference is None or not args.disk.exists()):
        parser.error("messen braucht --reference und eine vorbereitete --disk")
    if args.runs < 1 or args.smp < 1:
        parser.error("--runs und --smp müssen positiv sein")
    args.work = args.work.resolve()
    args.work.mkdir(parents=True)
    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    tools = package_guest["load_tools"]()
    return prepare(args, tools, package_guest) if args.schritt == "vorbereiten" else measure(args, tools)


if __name__ == "__main__":
    raise SystemExit(main())
