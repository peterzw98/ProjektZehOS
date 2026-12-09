#!/usr/bin/env python3
"""#1039: Adresse in einem frisch mit Strg+T geoeffneten Ladybird-Tab unter Host-Last laden und Fehlschlaege einordnen.

Startet --vms Gaeste gleichzeitig (je eine qcow2-Ueberlagerung derselben Platte mit Konto und installiertem Ladybird, die Platte
bleibt unveraendert), oeffnet Ladybird und macht je Gast --rounds Versuche: Strg+T, 1,5 s, Strg+L, 0,6 s, Adresse tippen,
Enter (Ablauf wie im Befund und in test-ladybird-tabs-guest.py), danach Strg+W. Die Adresse zeigt auf einen HTTP-Server dieses
Skripts (Gast: 10.0.2.2); die Seite ist etwa --page-kib KiB gross, damit eine abgebrochene Antwort sichtbar wird, und meldet ihr
"load" mit einer zweiten Anfrage zurueck.

Einordnung je Versuch (wie finab.py im Befund, aber am Server statt im Mitschnitt gemessen):
  ok     Seite meldet "load" innerhalb --deadline s
  a      GET kam an, der Gast brach die Antwort ab (Schreiben am Server scheitert)
  b      kein GET (ob die Eingabe in der UI ankam, zeigen erst die [History]-Zeilen, siehe --auswerten)
  c      GET kam an, Antwort vollstaendig geschrieben, aber kein "load"
  offen  GET kam an, die Antwort war bei Fristende weder fertig geschrieben noch abgebrochen
Die ersten --warmup Versuche je Gast (kalter Start von Ladybird) zaehlt die Summe getrennt ("zaehler_aufwaermen").
"spaeter_geladen" sieht nur etwa 2 s ueber die Frist hinaus, weil der Tab danach mit Strg+W schliesst; ein false
unterscheidet "verloren" darum nicht von "nur langsam".

Platte (--disk): Datenplatte mit angelegtem Konto (Kennwort TEST_PASSWORD der Gastwerkzeuge) und mit "pkg install ladybird"
installiertem Ladybird. Fuer die Laeufe vom 09.12. entstand sie mit "prepare" aus #1029 (Branch fix/lb-1029-hostlast,
scripts/test-ladybird-hostlast-guest.py, noch nicht in master): leere Platte ueber scripts/linux-root-disk.py, erste Anmeldung
legt das Konto an, "net dhcp", "pkg update", "pkg install ladybird", "disk unmount".

Ladybird startet ueber das Startmenue wie im Befund. Fuer die Ursache: ein Pruefbau (-p:ZehOSLinuxRun=true, Spiegel LINUXRUN OUT),
dessen Laufumgebung zusaetzlich LADYBIRD_SESSION_HISTORY_DEBUG=1 setzt, schreibt die "[History]"-Zeilen der UI ins serielle
Protokoll; --decode <arbeitsordner> gibt sie je Gast aus, --auswerten <arbeitsordner> zaehlt daraus je Versuch, in welcher
Ladephase der Startseite die Adresse ankam, und berechnet die Summe aus den ergebnis.json neu. Ohne diesen Pruefbau gibt es keine
[History]-Zeilen; dann bleibt die Phase "unbekannt". Aus einem Terminal startet Ladybird nicht (kein /dev/zehos, ENODEV).

Grenzen: Nur QEMU/KVM; die Last ist die der parallelen Gaeste plus optional --hogs Rechenprozesse am Host. VMware und echte
Hardware sind damit nicht geprueft. Ein "a" belegt nur den Abbruch am Server, nicht, welche Schicht im Gast ihn ausloeste.
"""

import argparse
import http.server
import json
import os
import re
import runpy
import socket
import subprocess
import sys
import threading
import time
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


class Log:
    """Mitschrift des Testservers je Versuch: GET-Zeit, Ende der Antwort (vollstaendig oder abgebrochen), "load"-Meldung."""

    def __init__(self):
        self.lock = threading.Lock()
        self.attempts: dict[int, dict] = {}

    def update(self, number: int, **values) -> None:
        with self.lock:
            entry = self.attempts.setdefault(number, {"gets": 0})
            for key, value in values.items():
                if key == "gets":
                    entry["gets"] += value
                else:
                    entry.setdefault(key, value)

    def get(self, number: int) -> dict:
        with self.lock:
            return dict(self.attempts.get(number, {"gets": 0}))


def classify(entry: dict, deadline: float, entered: float) -> str:
    """Ordnet einen Versuch ein (siehe Moduldoku); entered ist der Zeitpunkt von Enter (time.monotonic)."""
    if "geladen" in entry and entry["geladen"] - entered <= deadline:
        return "ok"
    if not entry.get("gets"):
        return "b"
    if entry.get("antwort") == "abgebrochen":
        return "a"
    if entry.get("antwort") == "vollstaendig":
        return "c"
    # Antwort laeuft noch: weder Abbruch noch "ohne load nach vollstaendiger Antwort" ist belegt.
    return "offen"


def summarize(results: list, warmup: int) -> tuple[dict, dict]:
    """Zaehlt die Ergebnisse aller Gaeste; Versuche bis Nummer warmup (kalter Start) getrennt, damit sie die Auswertung nicht verzerren."""
    counts: dict[str, int] = {}
    warm: dict[str, int] = {}
    for result in results:
        for attempt in result["versuche"]:
            target = warm if attempt["nr"] <= warmup else counts
            target[attempt["ergebnis"]] = target.get(attempt["ergebnis"], 0) + 1
    return counts, warm


def ladybird_lines(content: str) -> list[str]:
    """Setzt die Ladybird-Ausgabe (LINUXRUN OUT) eines seriellen Protokolls zu Zeilen zusammen; lange Zeilen kommen in Stuecken."""
    chunks = [bytes.fromhex(match[1]).decode("utf-8", errors="replace")
              for match in re.finditer(r"^.*?LINUXRUN OUT ([0-9A-Fa-f]+)\s*$", content, re.M) if len(match[1]) % 2 == 0]
    return "".join(chunks).splitlines()


def history_phases(lines: list[str]) -> dict[int, dict]:
    """Ordnet je Versuch ein, in welcher Ladephase der Startseite seines Tabs die Adresse in der UI ankam ([History] reason=load).

    phase: "vor_start" (WebContent hatte die Navigation zur Startseite noch nicht begonnen), "rennen" (begonnen, aber noch nicht
    uebernommen: url ist noch about:blank), "nach_uebernahme" (Startseite schon uebernommen). begonnen: WebContent begann die
    Navigation zur Adresse (did-start-navigation). rueckfall: die Startseite wurde danach im selben Tab noch uebernommen.
    """
    pattern = re.compile(r"\[History\] .*?page=(\d+) .*?reason=(\S+) url='([^']*)'.*?loading_url=(\S+)")
    start_begun: set[str] = set()
    phases: dict[int, dict] = {}
    page_of: dict[str, int] = {}
    for line in lines:
        match = pattern.search(line)
        if not match:
            continue
        page, reason, url, loading = match.groups()
        if reason == "did-start-navigation" and loading.endswith("zehos-start.html"):
            start_begun.add(page)
        if page in page_of and url.endswith("zehos-start.html"):
            phases[page_of[page]]["rueckfall"] = True
        address = re.search(r"/g/(\d+)$", loading)
        if not address:
            continue
        number = int(address[1])
        if reason == "load" and number not in phases:
            if url != "about:blank":
                phase = "nach_uebernahme"
            else:
                phase = "rennen" if page in start_begun else "vor_start"
            phases[number] = {"phase": phase, "begonnen": False, "rueckfall": False}
            page_of[page] = number
        elif reason == "did-start-navigation" and number in phases:
            phases[number]["begonnen"] = True
    return phases


def evaluate(work: Path, warmup: int) -> dict:
    """Wertet einen fertigen Lauf aus: Summe aus den ergebnis.json und je Ergebnis die Ladephasen aus den [History]-Zeilen."""
    results = [json.loads(path.read_text(encoding="utf-8")) for path in sorted(work.glob("vm*/ergebnis.json"))]
    counts, warm = summarize(results, warmup)
    phases: dict[str, dict[str, int]] = {}
    for result in results:
        serial = work / f"vm{result['vm']}" / "serial.log"
        history = history_phases(ladybird_lines(serial.read_text(encoding="utf-8", errors="replace"))) if serial.exists() else {}
        for attempt in result["versuche"]:
            found = history.get(attempt["nr"])
            if found is None:
                key = "unbekannt"
            else:
                key = found["phase"] + ("" if found["begonnen"] else "/nicht_begonnen") + ("/rueckfall" if found["rueckfall"] else "")
            bucket = phases.setdefault(attempt["ergebnis"], {})
            bucket[key] = bucket.get(key, 0) + 1
    return {"zaehler": counts, "zaehler_aufwaermen": warm, "phasen_je_ergebnis": phases}


def tab_delay(args, number: int) -> float:
    """Wartezeit nach Strg+T bis Strg+L; mit --sweep reihum 0,1 bis 1,9 s, damit die Adresse die Startseite in verschiedenen Ladephasen trifft.

    Die Adresse selbst kommt erst 1,4 * Wartezeit plus Tippzeit nach Strg+T (siehe run_vm).
    """
    return 0.1 + ((number - 1) % 10) * 0.2 if args.sweep else args.tab_delay


def page(number: int, kib: int) -> bytes:
    head = (f"<!doctype html><meta charset=utf-8><title>Probe {number}</title>"
            f"<script>addEventListener('load',()=>fetch('/r/{number}?'+Math.random()).catch(()=>0))</script>"
            f"<h1>Probe {number}</h1>")
    row = "<p>Absatz {i} der Probe {n}: Text zum Umbrechen der Zeile und fuer ein grosses DOM <a href=#{i}>Verweis</a></p>"
    body = []
    size = len(head)
    i = 0
    while size < kib * 1024:
        line = row.format(i=i, n=number)
        body.append(line)
        size += len(line)
        i += 1
    return (head + "".join(body)).encode()


def serve(log: Log, kib: int) -> http.server.ThreadingHTTPServer:
    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):  # noqa: N802 (Name aus http.server)
            parts = self.path.split("?")[0].strip("/").split("/")
            body = b"ok"
            number = int(parts[1]) if len(parts) == 2 and parts[1].isdigit() else -1
            if parts[0] == "g" and number >= 0:
                log.update(number, gets=1, get=time.monotonic())
                body = page(number, kib)
            elif parts[0] == "r" and number >= 0:
                log.update(number, geladen=time.monotonic())
            try:
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                # In kleinen Stuecken, damit ein Abbruch des Gasts als Schreibfehler hier ankommt.
                for offset in range(0, len(body), 16384):
                    self.wfile.write(body[offset:offset + 16384])
                self.wfile.flush()
                if parts[0] == "g" and number >= 0:
                    log.update(number, antwort="vollstaendig")
            except (BrokenPipeError, ConnectionResetError, socket.timeout):
                if parts[0] == "g" and number >= 0:
                    log.update(number, antwort="abgebrochen")

        def log_message(self, *_):
            pass

    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


def login(guest, tools) -> None:
    # Seit #1092 zeigt die Anmeldung bei einem Konto nur das Kennwortfeld (Konto vorgewaehlt).
    for attempt in range(3):
        mark = guest.mark()
        guest.qmp.line(tools.TEST_PASSWORD)
        try:
            guest.wait("Benutzer angemeldet.", 120, mark)
            return
        except TimeoutError:
            guest.shot("anmeldung")
            if attempt == 2:
                raise


def run_vm(index: int, args, tools, results: list, failures: list) -> None:
    work = args.work / f"vm{index}"
    work.mkdir()
    log = Log()
    server = serve(log, args.page_kib)
    http_port = server.server_address[1]
    disk = work / "data.qcow2"
    command, environment = tools.qemu_img()
    subprocess.run([*command, "create", "-q", "-f", "qcow2", "-F", "qcow2", "-b", str(args.disk.resolve()), str(disk)],
                   check=True, env=environment)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, work, port, "kvm", None, memory=args.memory)
    guest = tools.Guest(work, port, "", time.monotonic(), accel="kvm")
    attempts = []
    error = None

    def say(text: str) -> None:
        print(f"{time.strftime('%T')} vm{index} {text}", flush=True)

    try:
        guest.wait("Desktop ist bereit", 300)
        guest.connect()
        time.sleep(2)
        login(guest, tools)
        time.sleep(1)
        guest.shell()
        guest.dhcp()
        guest.desktop()
        mark = guest.mark()
        guest.launch("ladybird")
        try:
            guest.wait("LINUXRUN OUT " + b"ZEHOS_FRAME ".hex().upper(), args.start_seconds, mark)
        except TimeoutError:
            pass
        time.sleep(5)
        guest.shot("gestartet")
        for number in range(1, args.rounds + 1):
            if "LINUXRUN END" in (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]:
                raise RuntimeError("Ladybird beendet")
            delay = tab_delay(args, number)
            guest.qmp.tap("ctrl", "t")
            time.sleep(delay)
            guest.qmp.tap("ctrl", "l")
            time.sleep(delay * 0.4)
            guest.qmp.text(f"http://10.0.2.2:{http_port}/g/{number}")
            guest.qmp.tap("ret")
            entered = time.monotonic()
            serial_mark = guest.mark()
            while time.monotonic() - entered < args.deadline and "geladen" not in log.get(number):
                time.sleep(0.2)
            outcome = classify(log.get(number), args.deadline, entered)
            entry = {"nr": number, "ergebnis": outcome, "serial": serial_mark, "verzoegerung": round(delay, 2), **{
                key: (round(value - entered, 2) if isinstance(value, float) else value) for key, value in log.get(number).items()}}
            if outcome != "ok":
                entry["foto"] = guest.shot(f"fehl-{number:03d}-{outcome}").name
                say(f"Versuch {number}: {outcome} {entry}")
            attempts.append(entry)
            guest.qmp.tap("ctrl", "w")
            time.sleep(2)
        say(f"fertig: {sum(a['ergebnis'] != 'ok' for a in attempts)} von {len(attempts)} nicht geladen")
    except BaseException as caught:  # noqa: BLE001 (Lauf als ungueltig festhalten, die anderen Gaeste laufen weiter)
        error = f"{type(caught).__name__}: {caught}"
        say("ABBRUCH " + error)
        try:
            guest.shot("abbruch")
        except Exception:  # noqa: BLE001
            pass
    finally:
        server.shutdown()
        if vm.poll() is None:
            vm.kill()
            vm.wait()
        disk.unlink(missing_ok=True)
    # Spaete "load"-Meldungen nachtragen. Der Tab schliesst 2 s nach der Frist, spaeter kann kein "load" mehr kommen: true heisst
    # "nur langsam", false unterscheidet "verloren" nicht von "noch langsamer".
    for entry in attempts:
        entry["spaeter_geladen"] = entry["ergebnis"] != "ok" and "geladen" in log.get(entry["nr"])
    result = {"vm": index, "versuche": attempts, "fehler": error}
    (work / "ergebnis.json").write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
    results.append(result)
    if error:
        failures.append(index)


def decode(work: Path) -> int:
    """Gibt die Textausgabe von Ladybird (LINUXRUN OUT) je Gast mit der Position im seriellen Protokoll aus."""
    for serial in sorted(work.glob("vm*/serial.log")):
        content = serial.read_text(encoding="utf-8", errors="replace")
        print(f"== {serial}")
        for match in re.finditer(r"^.*?LINUXRUN OUT ([0-9A-Fa-f]+)\s*$", content, re.M):
            if len(match[1]) % 2 == 0:
                text = bytes.fromhex(match[1]).decode("utf-8", errors="replace")
                print(f"{match.start()}: {text}", end="" if text.endswith("\n") else "\n")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, help="ISO mit LinuxRun")
    parser.add_argument("--disk", type=Path, help="Platte mit Konto und installiertem Ladybird (bleibt unveraendert)")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis (mit --decode: vorhandenes)")
    parser.add_argument("--vms", type=int, default=3)
    parser.add_argument("--memory", default="2048M")
    parser.add_argument("--rounds", type=int, default=30)
    parser.add_argument("--page-kib", type=int, default=750)
    parser.add_argument("--deadline", type=float, default=20, help="Sekunden bis zur load-Meldung (wie im Befund)")
    parser.add_argument("--start-seconds", type=float, default=120)
    parser.add_argument("--tab-delay", type=float, default=1.5,
                        help="Sekunden zwischen Strg+T und Strg+L (Befund 1,5); 40 %% davon bis zur Adresse (Befund 0,6). Kuerzer trifft die Startseite "
                             "des neuen Tabs eher mitten im Laden.")
    parser.add_argument("--sweep", action="store_true",
                        help="--tab-delay reihum 0,1 bis 1,9 s in 0,2-s-Schritten statt fest; die Adresse folgt dann 0,14 bis 2,66 s plus Tippzeit "
                             "nach Strg+T")
    parser.add_argument("--warmup", type=int, default=2, help="Versuche je Gast, die als Kaltstart getrennt gezaehlt werden")
    parser.add_argument("--hogs", type=int, default=0, help="Rechenprozesse auf dem Host als zusaetzliche Last")
    parser.add_argument("--decode", action="store_true", help="Nur die Ladybird-Ausgabe eines fertigen Laufs ausgeben")
    parser.add_argument("--auswerten", action="store_true", help="Fertigen Lauf neu zaehlen, mit Ladephasen aus den [History]-Zeilen")
    args = parser.parse_args()
    if args.decode:
        return decode(args.work)
    if args.auswerten:
        print(json.dumps(evaluate(args.work, args.warmup), ensure_ascii=False, indent=1))
        return 0
    if args.iso is None or args.disk is None:
        parser.error("--iso und --disk sind fuer einen Lauf noetig")
    os.environ.setdefault("ZEHOS_QEMU_SMP", "1")
    args.work = args.work.resolve()
    args.work.mkdir(parents=True)
    tools = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))["load_tools"]()
    results: list = []
    failures: list = []
    load = [subprocess.Popen([sys.executable, "-c", "while True: pass"]) for _ in range(args.hogs)]
    try:
        threads = [threading.Thread(target=run_vm, args=(i, args, tools, results, failures)) for i in range(args.vms)]
        for thread in threads:
            thread.start()
            # Versetzt starten: die Gaeste sollen nicht im Gleichschritt tippen.
            time.sleep(7)
        for thread in threads:
            thread.join()
    finally:
        for process in load:
            process.kill()
            process.wait()
    counts, warm = summarize(results, args.warmup)
    summary = {"zaehler": counts, "zaehler_aufwaermen": warm, "ungueltig": sorted(failures), "vms": args.vms, "hogs": args.hogs, "tab_delay": "sweep" if args.sweep else args.tab_delay}
    (args.work / "summe.json").write_text(json.dumps(summary, ensure_ascii=False, indent=1), encoding="utf-8")
    print("LADYBIRD_NEWTAB " + json.dumps(summary, ensure_ascii=False), flush=True)
    return 1 if failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
