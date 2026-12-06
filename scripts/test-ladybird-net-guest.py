#!/usr/bin/env python3
"""N6-F: Ladybird im ZehOS-Gast laedt Seiten ueber HTTP und HTTPS (Test-CA) vom Host; falsche CA zeigt einen Fehler.

Der Host stellt (an 127.0.0.1, im Gast 10.0.2.2) einen HTTP-Server (Port 18080) und einen HTTPS-Server (Port 18443) bereit.
Das Testrepo (scripts/build-ladybird-net-repo.py) liefert eine Startseite, die http://10.0.2.2:18080/go aufruft; dort
bestimmt der Testlauf per 302, was geladen wird. Drei Stufen je Gast:
  https    Serverzertifikat von der Test-CA, die im Paket ca-certificates steht: Seite mit 40 Bildern (gleichzeitig,
           je 0,3 s verzoegert), Schriftmessung 'DejaVu Sans' gegen Ersatzschrift, Meldung an /report. Bildschirmfoto.
  http     dieselbe Seite ueber HTTP.
  wrongca  Zertifikat einer zweiten, nicht vertrauten CA: TLS-Versuch (Server zaehlt Handshake-Fehler oder ok-ohne-GET), die Seite wird nicht
           ausgeliefert, das Fenster bleibt bedienbar und schliesst mit exit 0 (Hub beendet sich geordnet). Ab N7-B2b zusaetzlich:
           Titel der Fehlerseite "Verbindung nicht sicher" (Marke ZEHOS_TITLE).
  unreachable  N7-B2b: /go leitet auf einen geschlossenen Port (18081). Erwartet die Fehlerseite "Server nicht erreichbar";
           danach oeffnet der Host den Port, Tab + Enter loest "Erneut versuchen" aus, und die Seite meldet sich wie in http.
Bildschirmfotos und Protokolle liegen im Arbeitsordner. Ein Gast je Aufruf; --runs wiederholt die drei Stufen im selben Gast.
Braucht eine ISO mit -p:ZehOSLinuxRun=true (explizit): Erst dann ist der serielle Spiegel LINUXRUN OUT an, den der Test liest;
im Standardbau ist der Linux-Lauf an, der Spiegel aber aus.
"""

import argparse
import http.server
import re
import runpy
import socketserver
import ssl
import struct
import subprocess
import threading
import time
import zlib
from pathlib import Path
from urllib.parse import urlparse, parse_qs

ROOT = Path(__file__).resolve().parents[1]
HTTP_PORT, HTTPS_PORT = 18080, 18443
DOWN_PORT = 18081  # N7-B2b: zunaechst geschlossen, fuer "Erneut versuchen" geoeffnet
IMAGES = 40
CHROME = "P1"  # Leistenstufe: content_origin liefert den Seitenursprung, Klicks brauchen den Fensterursprung
BACKGROUND = bytes((34, 102, 68))
START_PAGE = ('<!doctype html><meta charset="utf-8"><body style="background:#226644">'
              '<script>location.replace("http://10.0.2.2:%d/go")</script>' % HTTP_PORT)
PAGE = """<!doctype html><meta charset="utf-8"><title>N6-F</title>
<body style="margin:0;background:#226644;color:#fff;font:20px 'DejaVu Sans',sans-serif">
<p style="padding:20px">N6-F Netzprobe %(scheme)s</p>
<script>
var loaded=0, failed=0, total=%(images)d;
function width(f){var s=document.createElement('span');s.style.cssText='position:absolute;font-size:40px;font-family:'+f;
  s.textContent='mmmmmmmmmmlli';document.body.appendChild(s);var w=s.getBoundingClientRect().width;s.remove();return w}
function report(){
  var q='scheme=%(scheme)s&imgok='+imgok+'&loaded='+loaded+'&failed='+failed+'&dv='+width("'DejaVu Sans',monospace")+'&mono='+width('monospace')
       +'&dvs='+width("'DejaVu Sans',serif")+'&serif='+width('serif')+'&href='+encodeURIComponent(location.href);
  new Image().src='/report?'+q;
}
var imgok=0, imgbad=0;
function done(){ if(loaded+failed==total && imgok+imgbad==1) report(); }
var probe=new Image(); probe.onload=function(){imgok++;done()}; probe.onerror=function(){imgbad++;done()};
probe.src='/i/probe.png?'+Math.random();
for(var i=0;i<total;i++){
  fetch('/i/'+i+'.png?'+Math.random()).then(function(r){return r.arrayBuffer()}).then(function(b){
    if(b.byteLength>0)loaded++;else failed++;done()}).catch(function(){failed++;done()});}
</script>"""


def png_pixel() -> bytes:
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 16, 16, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress((b"\0" + b"\xff\x80\x00" * 16) * 16)) + chunk(b"IEND", b""))


def openssl(*args: str, cwd: Path) -> None:
    subprocess.run(["openssl", *args], cwd=cwd, check=True, capture_output=True)


def make_pki(directory: Path) -> None:
    """Zwei CAs (a vertraut, b nicht) und je ein Serverzertifikat fuer IP 10.0.2.2."""
    directory.mkdir(parents=True, exist_ok=True)
    for name in ("a", "b"):
        openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", f"ca-{name}.key", "-out", f"ca-{name}.pem",
                "-days", "30", "-subj", f"/CN=ZehOS N6-F Test-CA {name.upper()}", cwd=directory)
        openssl("req", "-newkey", "rsa:2048", "-nodes", "-keyout", f"server-{name}.key", "-out", f"server-{name}.csr",
                "-subj", "/CN=10.0.2.2", cwd=directory)
        (directory / f"ext-{name}.cnf").write_text("subjectAltName=IP:10.0.2.2\nbasicConstraints=CA:FALSE\n")
        openssl("x509", "-req", "-in", f"server-{name}.csr", "-CA", f"ca-{name}.pem", "-CAkey", f"ca-{name}.key",
                "-CAcreateserial", "-out", f"server-{name}.pem", "-days", "30", "-extfile", f"ext-{name}.cnf", cwd=directory)


class State:
    def __init__(self, pki: Path):
        self.pki = pki
        self.lock = threading.Lock()
        self.mode = "https"
        self.context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        self.select("a")
        self.reset()

    def select(self, ca: str) -> None:
        self.context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        self.context.load_cert_chain(self.pki / f"server-{ca}.pem", self.pki / f"server-{ca}.key")

    def reset(self) -> None:
        with self.lock:
            self.reports, self.images, self.failed_handshakes = [], 0, 0
            self.tls_ok, self.active, self.peak, self.gets, self.go = 0, 0, 0, [], 0
            self.events, self.t0 = [], time.monotonic()

    def note(self, text: str) -> None:
        """Ereignisprotokoll des Testservers (Annahme, Handshake-Ausgang) fuer die Fehlersuche bei Zeitueberschreitungen."""
        with self.lock:
            self.events.append(f"+{time.monotonic() - self.t0:.1f}s {text}")


def make_handler(state: State, scheme: str):
    class Handler(http.server.BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, *args):
            pass

        def send(self, code, body=b"", kind="text/html", extra=()):
            self.send_response(code)
            self.send_header("Content-Type", kind)
            self.send_header("Content-Length", str(len(body)))
            for key, value in extra:
                self.send_header(key, value)
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            url = urlparse(self.path)
            with state.lock:
                state.gets.append(f"{scheme} {url.path}")
            if url.path == "/go":
                state.go += 1
                if state.mode == "http":
                    target = f"http://10.0.2.2:{HTTP_PORT}/index.html"
                elif state.mode == "unreachable":
                    target = f"http://10.0.2.2:{DOWN_PORT}/index.html"
                else:
                    target = f"https://10.0.2.2:{HTTPS_PORT}/index.html"
                self.send(302, extra=(("Location", target), ("Cache-Control", "no-store")))
            elif url.path == "/index.html":
                self.send(200, (PAGE % {"scheme": scheme, "images": IMAGES}).encode(), extra=(("Cache-Control", "no-store"),))
            elif url.path.startswith("/i/"):
                time.sleep(0.3)  # haelt Verbindungen gleichzeitig offen
                with state.lock:
                    state.images += 1
                self.send(200, png_pixel(), "image/png", (("Cache-Control", "no-store"),))
            elif url.path == "/report":
                with state.lock:
                    state.reports.append({k: v[0] for k, v in parse_qs(url.query).items()})
                self.send(200, png_pixel(), "image/png")
            else:
                self.send(404)

    return Handler


class Server(socketserver.ThreadingMixIn, http.server.HTTPServer):
    daemon_threads = True
    allow_reuse_address = True
    request_queue_size = 128

    def __init__(self, port: int, state: State, tls: bool):
        self.state, self.tls = state, tls
        super().__init__(("127.0.0.1", port), make_handler(state, "https" if tls else "http"))

    def finish_request(self, request, client_address):
        state = self.state
        if self.tls:
            state.note(f"TLS-Verbindung angenommen von {client_address[1]}")
            try:
                request.settimeout(20)
                request = state.context.wrap_socket(request, server_side=True)
            except (ssl.SSLError, OSError) as error:
                with state.lock:
                    state.failed_handshakes += 1
                state.note(f"Handshake fehlgeschlagen {client_address[1]}: {type(error).__name__} {error}")
                return
            state.note(f"Handshake ok {client_address[1]}")
            with state.lock:
                state.tls_ok += 1
        with state.lock:
            state.active += 1
            state.peak = max(state.peak, state.active)
        try:
            super().finish_request(request, client_address)
        except OSError:
            pass
        finally:
            with state.lock:
                state.active -= 1


def wait_until(condition, timeout: float, what: str):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        value = condition()
        if value:
            return value
        time.sleep(0.5)
    raise RuntimeError(f"Zeitueberschreitung: {what}")


def page_lines(guest, rechner, mark) -> bytes:
    output = rechner.serial_since(guest, mark)
    # Serielle Zeilen koennen verschraenkt sein (Befund k9 smp4 wrongca): nur ganze Hex-Zeilen mit gerader Laenge, Rest ueberspringen.
    return b"".join(bytes.fromhex(value) for value in re.findall(r"^.*?LINUXRUN OUT ([0-9A-Fa-f]+)\s*$", output, re.M)
                    if len(value) % 2 == 0)


def close_window(guest, rechner, window, origin) -> float:
    """Wie close_window der Fensterprobe, aber mit 15 s statt 5 s: Mit offenen Netzverbindungen dauert das Ende laenger."""
    x, y = window["Chrome"](CHROME).window(origin)
    mark = guest.mark()
    started = time.monotonic()
    guest.qmp.click(x + window["FRAME_SIZE"][0] - 18, y - 20, *guest.size)
    try:
        ended = rechner.wait_at(guest, "LINUXRUN END exit 0", 15, mark)
    except TimeoutError:
        guest.shot("close-retry")
        print("LADYBIRD_NET Hinweis: erster Klick auf Schliessen ohne Wirkung, zweiter Klick", flush=True)
        guest.qmp.click(x + window["FRAME_SIZE"][0] - 18, y - 20, *guest.size)
        ended = rechner.wait_at(guest, "LINUXRUN END exit 0", 30, mark)
    output = rechner.serial_since(guest, mark)
    if "LINUXRUN WINDOW CLOSED" not in output or "LINUXRUN WINDOW SIG" in output:
        raise RuntimeError("Fenster nicht geordnet beendet")
    return ended - started


def titles(guest, rechner, mark) -> list[str]:
    return [line[len("ZEHOS_TITLE "):] for line in page_lines(guest, rechner, mark).decode("utf-8", "replace").splitlines()
            if line.startswith("ZEHOS_TITLE ")]


def wait_error_page(guest, window, picture, name: str) -> tuple:
    """Fehlerseiten haben im hellen Thema weissen Grund; unter TCG kommt das Bild Sekunden nach dem Fehler (siehe wrongca)."""
    time.sleep(8)
    drawn = time.monotonic()
    while True:
        origin = window["content_origin"](picture(guest.shot(f"ladybird-net-{name}")), b"\xff\xff\xff", window["Chrome"](CHROME))
        if origin is not None or time.monotonic() - drawn > 90:
            return origin, time.monotonic() - drawn + 8
        time.sleep(3)


def unreachable_phase(guest, helpers, window, state: State, run: int, mark):
    rechner, picture = helpers["rechner"], helpers["Picture"]
    name = f"unreachable-{run}"
    wait_until(lambda: state.go >= 1, 150, "kein Aufruf von /go")
    origin, drawn = wait_error_page(guest, window, picture, name)
    if origin is None:
        raise RuntimeError(f"Fehlerseite im Fenster nicht gefunden ({drawn:.0f} s nach /go)")
    if state.reports:
        raise RuntimeError("Seite trotz geschlossenem Port gemeldet")
    retry = Server(DOWN_PORT, state, False)
    threading.Thread(target=retry.serve_forever, daemon=True).start()
    try:
        # Bei geschlossener Adresszeile gehen Tab und Enter an die Seite; der erste Link ist "Erneut versuchen".
        guest.qmp.tap("tab")
        time.sleep(1)
        guest.qmp.tap("ret")
        report = wait_until(lambda: state.reports[0] if state.reports else None, 120, "keine Seitenmeldung nach Erneut versuchen")
        if int(report["loaded"]) != IMAGES or int(report["failed"]) != 0:
            raise RuntimeError(f"Bilder nach Erneut versuchen: {report}")
        found = None
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline and found is None:
            found = window["content_origin"](picture(guest.shot(f"ladybird-net-{name}-retry")), BACKGROUND, window["Chrome"](CHROME))
            time.sleep(1)
        if found is None:
            raise RuntimeError("Fensterinhalt nach Erneut versuchen nicht gefunden")
        seconds = close_window(guest, rechner, window, found)
    finally:
        retry.shutdown()
        retry.server_close()
    seen = wait_until(lambda: (t := titles(guest, rechner, mark)) and "N6-F" in t and t, 15, "Titelmarken")
    if "Server nicht erreichbar" not in seen or seen.index("Server nicht erreichbar") > seen.index("N6-F"):
        raise RuntimeError(f"Fehlerseite 'Server nicht erreichbar' nicht vor der Seite: Titel {seen}")
    print(f"LADYBIRD_NET PASS Lauf={run} Stufe=unreachable Fehlerseite=Server-nicht-erreichbar Fehlerseite-nach={drawn:.0f}s "
          f"Erneut-versuchen=1 Abrufe={report['loaded']}/{IMAGES} Ende={seconds:.2f}s", flush=True)
    return found


def phase(guest, helpers, window, state: State, mode: str, run: int, origin):
    rechner, picture = helpers["rechner"], helpers["Picture"]
    state.mode = mode
    state.select("b" if mode == "wrongca" else "a")
    state.reset()
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", 180, mark)
    name = f"{mode}-{run}"
    if mode == "unreachable":
        return unreachable_phase(guest, helpers, window, state, run, mark)
    if mode == "wrongca":
        waited = time.monotonic()
        try:
            # Bei TLS 1.3 kann der Server den Handshake als "ok" sehen, bevor der Client das Zertifikat ablehnt (Befund TCG 1x,
            # Server: Annahme +79.9 s, "Handshake ok", danach kein GET): Es zaehlt jeder TLS-Versuch, entscheidend ist,
            # dass danach kein HTTPS-GET ankommt und die Fehlerseite erscheint.
            wait_until(lambda: state.failed_handshakes + state.tls_ok >= 1, 150, "kein TLS-Handshake-Versuch")
        except RuntimeError:
            print("LADYBIRD_NET Server-Ereignisse: " + " | ".join(state.events or ["keine"]), flush=True)
            print("LADYBIRD_NET Server-GETs: " + " | ".join(state.gets or ["keine"]), flush=True)
            raise
        waited = time.monotonic() - waited
        # Die Fehlerseite (weisser Grund) wird unter TCG erst Sekunden nach dem Fehlertext gezeichnet (Befund TCG 1x @5745d76d7: nach 8 s
        # noch das leere gruene Fenster): bis zu 90 s alle 3 s neu aufnehmen, Zeit in der PASS-Zeile. Die Fensterposition wandert von
        # Start zu Start.
        time.sleep(8)
        drawn = time.monotonic()
        origin = None
        while True:
            origin = window["content_origin"](picture(guest.shot(f"ladybird-net-{name}")), b"\xff\xff\xff", window["Chrome"](CHROME))
            if origin is not None or time.monotonic() - drawn > 90:
                break
            time.sleep(3)
        drawn = time.monotonic() - drawn + 8
        if origin is None:
            raise RuntimeError(f"Fehlerseite im Fenster nicht gefunden ({drawn:.0f} s nach Handshake-Versuch)")
        # TLS 1.3: "Handshake ok ohne GET" ist gueltig; die Ablehnung belegen kein GET, der SSL-Text und die Fehlerseite (unten).
        if state.reports or state.images or any(get.startswith("https ") for get in state.gets):
            raise RuntimeError("Seite wurde trotz falscher CA ausgeliefert")
        if "LINUXRUN END" in rechner.serial_since(guest, mark):
            raise RuntimeError("Hub beendete sich nach dem Zertifikatsfehler")
        # Der Fehlertext kommt aus der Ausgabe von WebContent (ResourceLoader) im Seriellprotokoll.
        wait_until(lambda: b"SSL verification failed" in page_lines(guest, rechner, mark), 20, "Fehlertext 'SSL verification failed'")
        seconds = close_window(guest, rechner, window, origin)
        # N7-B2b: ui-zehos-6-seiten.patch waehlt fuer "SSL verification failed" die Seite fehler-zertifikat.html.
        seen = wait_until(lambda: titles(guest, rechner, mark), 15, "Titelmarke der Fehlerseite")
        if "Verbindung nicht sicher" not in seen:
            raise RuntimeError(f"Fehlerseite 'Verbindung nicht sicher' fehlt: Titel {seen}")
        print(f"LADYBIRD_NET PASS Lauf={run} Stufe=wrongca Handshake-Fehler={state.failed_handshakes} Handshake-ok-ohne-GET={state.tls_ok} "
              f"Handshake-nach={waited:.0f}s Fehlerseite-nach={drawn:.0f}s Hub-lebt=1 Ende={seconds:.2f}s", flush=True)
        return origin
    report = wait_until(lambda: state.reports[0] if state.reports else None, 180, f"keine Seitenmeldung ({mode})")
    if int(report["loaded"]) != IMAGES or int(report["failed"]) != 0:
        raise RuntimeError(f"Bilder: {report}; Server: Bilder={state.images} peak={state.peak} gets={len(state.gets)}")
    if not (float(report["dv"]) != float(report["mono"]) and float(report["dvs"]) != float(report["serif"])):
        raise RuntimeError(f"DejaVu Sans nicht aufgeloest: {report}")
    if state.failed_handshakes:
        raise RuntimeError(f"{state.failed_handshakes} fehlgeschlagene TLS-Handshakes in Stufe {mode}")
    if state.peak < 2:
        raise RuntimeError(f"Abrufe nicht gleichzeitig (peak={state.peak})")
    expected = f"{mode}://10.0.2.2:{HTTPS_PORT if mode == 'https' else HTTP_PORT}/index.html"
    # Der Seitenbericht belegt die URL auch dann, wenn SMP-Ausgaben einen seriellen Hex-Block teilen.
    if report.get("href") != expected:
        raise RuntimeError(f"URL im Seitenbericht: {report.get('href')!r}, erwartet {expected!r}")
    found = None
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline and found is None:
        frame = picture(guest.shot(f"ladybird-net-{name}"))
        found = window["content_origin"](frame, BACKGROUND, window["Chrome"](CHROME))
        time.sleep(1)
    if found is None:
        raise RuntimeError("Fensterinhalt nicht gefunden")
    seconds = close_window(guest, rechner, window, found)
    extra = f" Verbindungen-gleichzeitig={state.peak} TLS-Handshakes={state.tls_ok}" if mode == "https" else \
        f" Verbindungen-gleichzeitig={state.peak}"
    print(f"LADYBIRD_NET PASS Lauf={run} Stufe={mode} Abrufe={report['loaded']}/{IMAGES} Bilddecoder-Probe={report['imgok']} "
          f"Schrift=dv{report['dv']}/mono{report['mono']}{extra} Ende={seconds:.2f}s", flush=True)
    return found


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True, help="Netz-Testrepo aus build-ladybird-net-repo.py")
    parser.add_argument("--pki", type=Path, required=True, help="Ordner fuer die Test-CAs (wird angelegt, wenn leer)")
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--runs", type=int, default=1)
    parser.add_argument("--modes", default="https,http,wrongca", help="Stufen, zusaetzlich unreachable (N7-B2b)")
    parser.add_argument("--make-pki-only", action="store_true", help="nur CAs und die Startseite pki/start.html anlegen")
    args = parser.parse_args()
    if not (args.pki / "ca-a.pem").exists():
        make_pki(args.pki)
    (args.pki / "start.html").write_text(START_PAGE)
    if args.make_pki_only:
        return 0
    work = args.work.resolve()
    work.mkdir(parents=True)
    state = State(args.pki)
    servers = [Server(HTTP_PORT, state, False), Server(HTTPS_PORT, state, True)]
    for server in servers:
        threading.Thread(target=server.serve_forever, daemon=True).start()

    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    window = runpy.run_path(str(ROOT / "scripts/test-ladybird-window-guest.py"))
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
        guest.dhcp()
        packages = package_guest["PACKAGES"] + ("libzehos",)
        guest.pkg("update --from /data/testrepo", f"keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "install --from /data/testrepo ladybird", ("ladybird",), packages)
        guest.desktop()
        origin = None
        for run in range(1, args.runs + 1):
            for mode in args.modes.split(","):
                origin = phase(guest, helpers, window, state, mode, run, origin)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
        for server in servers:
            server.shutdown()


if __name__ == "__main__":
    raise SystemExit(main())
