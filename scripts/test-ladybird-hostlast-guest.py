#!/usr/bin/env python3
"""#1029: "Neuer Tab, Adresse, Enter" in Ladybird zaehlen, wahlweise unter kuenstlicher Host-Last.

Zwei Schritte:
  prepare  legt eine neue Datenplatte an (Konto tester/testkennwort1, net dhcp, "pkg update", "pkg install ladybird" vom
           eingestellten Paketserver) und laesst sie als <work>/ladybird.qcow2 liegen. Braucht Netz und eine ISO mit LinuxRun.
  measure  startet die ISO mit einem qcow2-Overlay dieser Platte (die Platte bleibt unveraendert), oeffnet Ladybird und macht
           --rounds Versuche: Strg+T, 1,5 s, Strg+L, 0,6 s, Adresse tippen, Enter (Ablauf wie test-ladybird-tabs-guest.py),
           danach Strg+W. Die Adresse zeigt auf einen HTTP-Server dieses Skripts (Gast: 10.0.2.2), der jede Anfrage mit Zeit
           mitschreibt. --hogs startet so viele Rechenprozesse auf dem Host, mit --cpus auf dieselben CPUs wie QEMU gelegt.

Ergebnis je Versuch (<work>/ergebnis.json): "ok" (richtige Anfrage innerhalb --deadline s), "spaet" (richtige Anfrage
spaeter, bis --listen s), "falsch" (nur eine andere Adresse kam an: Zeichen fehlen oder sind vertauscht), "keine" (keine
Anfrage). "keine" heisst, Enter erreichte das Adressfeld nicht; das ist das Bild des Frontend-Ueberlaufs aus #1029 (ein Reset
schliesst die Adresszeile, der Rest der Eingabe geht an die Seite). Fehlende Einzelzeichen ("falsch") sprechen dagegen fuer
einen Verlust vor dem Frontend (QEMU-PS/2, Kernel). Bei jedem Fehlschlag ein Foto im Arbeitsordner.

Grenzen: Das Skript belegt nur das Ergebnis je Versuch, nicht, in welcher Schicht eine Eingabe verloren ging. Die Last ist
kuenstlich (Rechenprozesse und CPU-Bindung), nicht die Parallel-VMs des Befunds. Nur QEMU; VMware und echte Hardware offen.
"""

import argparse
import http.server
import json
import os
import runpy
import subprocess
import sys
import tarfile
import threading
import time
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


class Requests:
    """Mitschrift der Anfragen an den Testserver (Pfad und Zeitpunkt)."""

    def __init__(self):
        self.lock = threading.Lock()
        self.seen: list[tuple[float, str]] = []

    def add(self, path: str) -> None:
        with self.lock:
            self.seen.append((time.monotonic(), path))

    def since(self, start: float) -> list[tuple[float, str]]:
        with self.lock:
            return [entry for entry in self.seen if entry[0] >= start]


def serve(requests: Requests) -> http.server.ThreadingHTTPServer:
    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):  # noqa: N802 (Name aus http.server)
            requests.add(self.path)
            body = (f"<!doctype html><meta charset=utf-8><title>Probe</title>"
                    f"<body style='background:#2a6'><h1>{self.path}</h1></body>").encode()
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *_):
            pass

    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


def hogs(count: int, cpus: str | None) -> list[subprocess.Popen]:
    command = [sys.executable, "-c", "while True: pass"]
    if cpus:
        command = ["taskset", "-c", cpus, *command]
    return [subprocess.Popen(command) for _ in range(count)]


def blank_disk(disk: Path, free_mib: int) -> None:
    bundle = disk.with_suffix(".tar")
    leer = disk.parent / "leer"
    leer.mkdir(exist_ok=True)
    (leer / "LIESMICH").write_text("#1029 Datenplatte\n", encoding="utf-8")
    with tarfile.open(bundle, "x") as archive:
        archive.add(leer / "LIESMICH", arcname="LIESMICH")
    try:
        subprocess.run([sys.executable, str(ROOT / "scripts/linux-root-disk.py"), str(bundle), str(disk), "--dest", "probe",
                        "--free-mib", str(free_mib), "--work", str(disk.parent)], check=True)
    finally:
        bundle.unlink(missing_ok=True)


def prepare(args, tools) -> int:
    disk = args.work / "ladybird.qcow2"
    blank_disk(disk, args.free_mib)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, args.work, port, args.accel, None, memory=args.memory)
    guest = tools.Guest(args.work, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.dhcp()
        guest.pkg("update", "Katalog geladen", 900)
        guest.pkg("install ladybird", "ladybird ", 3600)
        guest.shot("installiert")
        guest.qmp.line("disk unmount")
        time.sleep(3)
        print(f"LADYBIRD_HOSTLAST PREPARE PASS {disk}", flush=True)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


def measure(args, tools) -> int:
    requests = Requests()
    server = serve(requests)
    http_port = server.server_address[1]
    disk = args.work / "data.qcow2"
    command, environment = tools.qemu_img()
    subprocess.run([*command, "create", "-q", "-f", "qcow2", "-F", "qcow2", "-b", str(args.disk.resolve()), str(disk)],
                   check=True, env=environment)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, args.work, port, args.accel, None, memory=args.memory)
    if args.cpus:
        # QEMU samt aller vCPU-Threads auf die Last-CPUs legen; die Rechenprozesse teilen sich dieselben.
        subprocess.run(["taskset", "-a", "-c", "-p", args.cpus, str(vm.pid)], check=True, stdout=subprocess.DEVNULL)
    guest = tools.Guest(args.work, port, "", time.monotonic(), accel=args.accel)
    result = {"smp": os.environ.get("ZEHOS_QEMU_SMP", "1"), "hogs": args.hogs, "cpus": args.cpus, "versuche": [],
              "zaehler": {}}
    load: list[subprocess.Popen] = []
    try:
        guest.wait("Desktop ist bereit", 300)
        guest.connect()
        time.sleep(2)
        # Seit #1092 zeigt die Anmeldung bei einem Konto nur das Kennwortfeld (Konto vorgewaehlt).
        for attempt in range(2):
            login = guest.mark()
            guest.qmp.line(tools.TEST_PASSWORD)
            try:
                guest.wait("Benutzer angemeldet.", 120, login)
                break
            except TimeoutError:
                guest.shot("anmeldung")
                if attempt:
                    raise
        time.sleep(1)
        guest.shell()
        guest.dhcp()
        guest.desktop()
        mark = guest.mark()
        guest.launch("ladybird")
        # Das veroeffentlichte Paket (r5) schreibt kein ZEHOS_FRAME ins Protokoll: mit der Marke oder nach --start-seconds weiter;
        # das Foto belegt das offene Fenster.
        try:
            guest.wait("LINUXRUN OUT " + b"ZEHOS_FRAME ".hex().upper(), args.start_seconds, mark)
        except TimeoutError:
            pass
        guest.shot("gestartet")
        time.sleep(5)
        load = hogs(args.hogs, args.cpus)
        time.sleep(2)
        for number in range(1, args.rounds + 1):
            if "LINUXRUN END" in (args.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]:
                result["fehler"] = "Ladybird beendet"
                break
            path = f"/seiten/hostlast/probe-{number:03d}.html"
            address = f"http://10.0.2.2:{http_port}{path}"
            started = time.monotonic()
            guest.qmp.tap("ctrl", "t")
            time.sleep(1.5)
            guest.qmp.tap("ctrl", "l")
            time.sleep(0.6)
            guest.qmp.text(address)
            guest.qmp.tap("ret")
            entered = time.monotonic()
            outcome, seconds, other = "keine", None, []
            while time.monotonic() - entered < args.listen:
                seen = requests.since(started)
                hit = [t for t, p in seen if p == path]
                other = [p for t, p in seen if p != path]
                if hit:
                    seconds = round(hit[0] - entered, 2)
                    outcome = "ok" if seconds <= args.deadline else "spaet"
                    break
                time.sleep(0.2)
            if outcome == "keine" and other:
                outcome = "falsch"
            if outcome != "ok":
                guest.shot(f"versuch-{number:03d}-{outcome}")
            result["versuche"].append({"nr": number, "ergebnis": outcome, "sekunden": seconds, "andere": other})
            result["zaehler"][outcome] = result["zaehler"].get(outcome, 0) + 1
            print(f"Versuch {number}: {outcome} {seconds} {other}", flush=True)
            guest.qmp.tap("ctrl", "w")
            time.sleep(3)
    finally:
        for process in load:
            process.kill()
            process.wait()
        server.shutdown()
        (args.work / "ergebnis.json").write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
        if vm.poll() is None:
            vm.kill()
            vm.wait()
    print("LADYBIRD_HOSTLAST " + json.dumps(result["zaehler"], ensure_ascii=False), flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("step", choices=("prepare", "measure"))
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--disk", type=Path, help="measure: Platte aus prepare (bleibt unveraendert)")
    parser.add_argument("--accel", choices=("kvm", "tcg"), default="kvm")
    parser.add_argument("--memory", default="2560M")
    parser.add_argument("--free-mib", type=int, default=3072, help="prepare: freier Platz der neuen Platte")
    parser.add_argument("--rounds", type=int, default=30)
    parser.add_argument("--start-seconds", type=float, default=90, help="Hoechstens so lange auf das erste Bild warten")
    parser.add_argument("--deadline", type=float, default=5, help="Sekunden bis zur Anfrage fuer 'ok' (wie im Befund)")
    parser.add_argument("--listen", type=float, default=30, help="Sekunden, die auf eine spaete Anfrage gewartet wird")
    parser.add_argument("--hogs", type=int, default=0, help="Rechenprozesse auf dem Host als Last")
    parser.add_argument("--cpus", help="Host-CPUs fuer QEMU und die Rechenprozesse (taskset-Liste, etwa 0,1)")
    args = parser.parse_args()
    if args.step == "measure" and args.disk is None:
        parser.error("measure braucht --disk")
    args.work = args.work.resolve()
    args.work.mkdir(parents=True)
    tools = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))["load_tools"]()
    return prepare(args, tools) if args.step == "prepare" else measure(args, tools)


if __name__ == "__main__":
    raise SystemExit(main())
