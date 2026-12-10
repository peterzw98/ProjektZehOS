#!/usr/bin/env python3
"""Gastprobe N5-G: NetSurf nativ (pkgs/netsurf, Paket v2 mit entry) ueber das Startmenue des ZehOS-Desktops unter QEMU.

Das ISO muss mit -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich
Testschluessel) in -p:ZehOSPackageKeyPath gebaut sein (wie bei scripts/test-rechner-native-guest.py). --build ist der Ordner
mit den Bauausgaben von scripts/build-native-package.py: Unterordner netsurf, musl, libcurl, ca-certificates.
Das Skript erzeugt eine Test-CA (openssl), haengt sie an das Zertifikatspaket des Testrepositorys (nur dort, nie ins echte Paket),
legt alle Pakete signiert auf eine frische Datenplatte (qcow2; vorhandene Images werden nicht gelesen) und prueft im Gast:
  1. pkg install netsurf (zieht musl, libcurl, ca-certificates nach), Startmenue "NetSurf": Startseite (d8ecff).
  2. HTTP (lokaler Testserver, Gast sieht ihn als 10.0.2.2): Seite und Weiterleitung.
  3. HTTPS mit Zertifikat der Test-CA: Seite erscheint; HTTPS mit selbstsigniertem Zertifikat: Seite erscheint nicht.
  4. Mixed Content: HTTPS-Seite mit http-Stylesheet zeigt die Stylesheet-Farbe nicht, dieselbe Seite ueber HTTP schon.
  5. Maximieren (Seite fuellt die Arbeitsflaeche bis an die Raender), Adresse und Zurueck im maximierten Fenster, Wiederherstellen.
  6. Schliessen ueber X: "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s, kein Signal. Wiederstart und Schliessen.
  7. Mit --wasm-package (Paketordner wie bei scripts/test-netsurf-desktop.py): dieselbe id als Wasm-Paket v1 installiert, das Menue
     startet trotzdem die native Version; "run --pkg netsurf --wasm" oeffnet die Wasm-Version. Bildvergleich der Startseite: Anteil der
     Punkte, die nicht Seitenhintergrund sind, im Seitenbereich nativ gegen Wasm (Abweichung hoechstens WASM_TOLERANCE Prozentpunkte).
Die Seiten unterscheiden sich durch Farbflaechen (Mindestzahl Punkte im Bildschirmfoto). Protokolle und Bilder unter
.tools/netsurf-native-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4). Fenster: erstes Paketfenster 800x560, Inhalt ab 61,148 (Desktop nach #1106; vorher 33,120).
"""
import argparse
import http.server
import importlib.util
from pathlib import Path
import shutil
import ssl
import subprocess
import sys
import threading
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
PACKAGES = ("musl", "libcurl", "ca-certificates", "netsurf")
START = "d8ecff"
HTTP_PAGE, REDIRECTED, HTTPS_PAGE = "00ff40", "ff8000", "ff00c0"
BASE_COLOUR, MIXED_COLOUR, UNTRUSTED = "c0c000", "00a0ff", "ff0040"
# #836: Warnseite (Hintergrund aus pkgs/netsurf/zehos_warn.h), Seiten mit Formular und Antworten auf das Formular.
WARN_COLOUR, FORM_COLOUR, POST_COLOUR, GET_COLOUR = "fff0d8", "40c0c0", "8000ff", "00c080"
MIN_POINTS = 4000
ADDRESS = (61 + 284, 148 + 13)  # Adresszeile im Inhalt (wie test-netsurf-desktop.py)
CLOSE = (841, 128)              # X des ersten Paketfensters
MAXIMIZE, RESTORE = (804, 128), (1864, 20)  # Knopf im ersten Paketfenster / im maximierten Fenster (wie test-netsurf-desktop.py)
LARGE = (1, 40)                 # Inhalt des maximierten Fensters (1918x983 bei 1920x1080)
WASM_TOLERANCE = 0.5
WARN_LINK, WARN_BUTTON = (80, 171), (80, 171)  # Link bzw. Schaltflaeche der Warnseite relativ zur Seitenecke (Bildschirmfoto bestaetigt)


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def page(colour: str, extra: str = "", title: str = "T") -> bytes:
    return (f"<!doctype html><title>{title}</title><style>html,body{{margin:0;background:#{colour}}}</style>{extra}"
            f"<p>{title}</p>").encode()


def foreground_share(picture, background: str) -> tuple[float, tuple]:
    """Anteil (Prozent) der Punkte im Rechteck der Hintergrundfarbe, die nicht Hintergrund sind (Text, Bilder), und das Rechteck."""
    box = picture.bbox(tuple(bytes.fromhex(background)))
    if box is None:
        raise RuntimeError(f"Hintergrund #{background} fehlt")
    x0, y0, x1, y1 = box
    needle, total, other = bytes.fromhex(background), 0, 0
    for y in range(y0, y1 + 1):
        row = picture.row(y, x0, x1 + 1)
        for x in range(0, len(row), 3):
            total += 1
            other += row[x:x + 3] != needle
    return 100.0 * other / total, box


def openssl(*arguments: str) -> None:
    subprocess.run(["openssl", *arguments], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def make_certificates(tls: Path) -> None:
    """Test-CA, von ihr signiertes Serverzertifikat (IP 10.0.2.2) und ein selbstsigniertes Zertifikat (nicht vertraut)."""
    tls.mkdir(parents=True)
    openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", str(tls / "ca.key"), "-out", str(tls / "ca.pem"),
            "-days", "2", "-subj", "/CN=ZehOS Test CA", "-addext", "basicConstraints=critical,CA:TRUE",
            "-addext", "keyUsage=critical,keyCertSign,cRLSign")
    (tls / "san.cnf").write_text("subjectAltName=IP:10.0.2.2\nbasicConstraints=CA:FALSE\n", encoding="ascii")
    openssl("req", "-newkey", "rsa:2048", "-nodes", "-keyout", str(tls / "good.key"), "-out", str(tls / "good.csr"),
            "-subj", "/CN=10.0.2.2")
    openssl("x509", "-req", "-in", str(tls / "good.csr"), "-CA", str(tls / "ca.pem"), "-CAkey", str(tls / "ca.key"),
            "-CAcreateserial", "-out", str(tls / "good.pem"), "-days", "2", "-extfile", str(tls / "san.cnf"))
    openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", str(tls / "self.key"), "-out", str(tls / "self.pem"),
            "-days", "2", "-subj", "/CN=10.0.2.2", "-addext", "subjectAltName=IP:10.0.2.2")


class Site(http.server.BaseHTTPRequestHandler):
    """Alle Seiten; http_port steht fuer das Stylesheet der Mixed-Content-Probe (Klassenattribut, vor dem Start gesetzt)."""
    http_port = 0
    hits: list = []  # (Port, Methode, Pfad, Rumpf) jedes Abrufs: Vor der Bestaetigung darf nichts am http://-Ziel ankommen

    def record(self, body: bytes = b"") -> None:
        Site.hits.append((self.server.server_address[1], self.command, self.path, body.decode("ascii", "replace")))

    def log_message(self, format, *args):
        pass

    def send(self, status: int, body: bytes, kind: str = "text/html; charset=utf-8", headers=()) -> None:
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        for key, value in headers:
            self.send_header(key, value)
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self) -> None:
        body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
        self.record(body)
        self.send(200, page(POST_COLOUR, title="POST"))

    def do_GET(self) -> None:
        css = f'<link rel="stylesheet" href="http://10.0.2.2:{Site.http_port}/marker.css">'
        target = f"http://10.0.2.2:{Site.http_port}"
        self.record()
        if self.path == "/downgrade":
            self.send(302, b"", headers=[("Location", f"{target}/ziel-herabgestuft.html")])
        elif self.path == "/https-umleitung":
            self.send(302, b"", headers=[("Location", "/ziel.html")])
        elif self.path in ("/formular-post", "/formular-get"):
            method = self.path.rsplit("-", 1)[1]
            # Grosse Schaltflaeche am linken oberen Rand: das Klickziel haengt so nicht vom Seitenaufbau ab.
            form = (f'<form method="{method}" action="{target}/{method}"><input type="hidden" name="feld" value="1">'
                    '<input type="submit" value="Senden" style="width:300px;height:100px"></form>')
            self.send(200, page(FORM_COLOUR, form, "Formular"))
        elif self.path.startswith("/get?"):
            self.send(200, page(GET_COLOUR, title="GET"))
        elif self.path == "/seite.html":
            self.send(200, page(HTTP_PAGE, title="HTTP"))
        elif self.path == "/umleitung":
            self.send(302, b"", headers=[("Location", "/ziel.html")])
        elif self.path in ("/ziel.html", "/ziel-herabgestuft.html"):
            self.send(200, page(REDIRECTED, title="Ziel"))
        elif self.path == "/https.html":
            self.send(200, page(HTTPS_PAGE, title="HTTPS"))
        elif self.path == "/untrusted.html":
            self.send(200, page(UNTRUSTED, title="Nicht vertraut"))
        elif self.path == "/marker.css":
            self.send(200, f"html,body{{background:#{MIXED_COLOUR} !important}}".encode(), "text/css")
        elif self.path in ("/gemischt", "/kontrolle"):
            self.send(200, page(BASE_COLOUR, css, "Gemischt"))
        else:
            self.send(404, page("808080", title="404"))


def serve(port_holder: list, certificate: tuple | None) -> http.server.ThreadingHTTPServer:
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Site)
    if certificate:
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.minimum_version = ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(*certificate)
        server.socket = context.wrap_socket(server.socket, server_side=True)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    port_holder.append(server.server_address[1])
    return server


def package(key: Path, repo: Path, build: Path, pid: str, files_dir: Path | None = None) -> None:
    """Signiertes v2-Paket aus der Bauausgabe (manifest.toml ohne Dateizeilen, files/...)."""
    base = files_dir or build / pid / "files"
    files = [f"{path}={path.relative_to(base).as_posix()}"
             for path in sorted(base.rglob("*")) if path.is_file() and not path.is_symlink()]
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(build / pid / "manifest.toml"), *files], check=True, stdout=subprocess.DEVNULL)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--build", type=Path, required=True, help="Ordner mit den Bauausgaben (netsurf, musl, libcurl, ca-certificates)")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    parser.add_argument("--wasm-package", type=Path, help="Ordner des Wasm-Pakets (netsurf.wasm, pages/ ...) fuer Schritt 7")
    args = parser.parse_args()
    if args.wasm_package:
        # N5-K Stufe 2 (#867): pkg installiert keine Wasm-Pakete mehr (install-local entfaellt); der v1-Teil ist nicht mehr pruefbar.
        parser.error("--wasm-package entfaellt mit N5-K Stufe 2 (#867): Wasm-Pakete lassen sich nicht mehr installieren")
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    rechner = load("rechner_guest", "test-rechner-native-guest.py")
    work = ROOT / ".tools/netsurf-native-guest" / uuid.uuid4().hex[:12]
    key, build = args.key.resolve(), args.build.resolve()
    repo = work / "seed" / "repo1"
    tls = work / "tls"
    make_certificates(tls)
    # Zertifikatspaket des Testrepositorys: echtes Buendel plus Test-CA (nur in der Kopie).
    patched = work / "ca-files"
    shutil.copytree(build / "ca-certificates/files", patched, symlinks=True)
    bundle = patched / "etc/ssl/certs/ca-certificates.crt"
    bundle.write_bytes(bundle.read_bytes().rstrip(b"\n") + b"\n" + (tls / "ca.pem").read_bytes())
    for pid in PACKAGES:
        package(key, repo, build, pid, patched if pid == "ca-certificates" else None)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    if args.wasm_package:
        # Wasm-Paket v1 derselben id (N5-H), signiert mit demselben Testschluessel; installiert ueber install-local.
        source = args.wasm_package.resolve()
        files = [f"{path}={path.relative_to(source).as_posix()}" for path in sorted(source.rglob("*")) if path.is_file()]
        subprocess.run([sys.executable, str(ROOT / "scripts/build-package.py"), "package", "--key", str(key),
                        "--repo", str(work / "seed/pkgs"), "--id", "netsurf", "--version", "1.0.0", "--name", "NetSurf",
                        "--entry", "netsurf.wasm", "--network", *files], check=True, stdout=subprocess.DEVNULL)

    ports: list = []
    plain = serve(ports, None)
    Site.http_port = ports[0]
    good = serve(ports, (str(tls / "good.pem"), str(tls / "good.key")))
    selfsigned = serve(ports, (str(tls / "self.pem"), str(tls / "self.key")))
    http_base, https_base, self_base = (f"http://10.0.2.2:{ports[0]}", f"https://10.0.2.2:{ports[1]}", f"https://10.0.2.2:{ports[2]}")

    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)

    def points(colour: str, name: str) -> int:
        return count_colour(rechner.Picture(guest.shot(name)), colour)

    def count_colour(picture, colour: str) -> int:
        needle, total = bytes.fromhex(colour), 0
        for y in range(picture.height):
            row = picture.row(y, 0, picture.width)
            total += sum(1 for x in range(0, len(row), 3) if row[x:x + 3] == needle)
        return total

    def expect(colour: str, name: str, present: bool, timeout: float = 40) -> None:
        deadline = time.monotonic() + timeout
        while True:
            found = points(colour, name) >= MIN_POINTS
            if found == present and (present or time.monotonic() > deadline - timeout + 8):
                return
            if time.monotonic() > deadline:
                raise RuntimeError(f"{name}: Farbe #{colour} {'fehlt' if present else 'ist unerwartet da'}")
            time.sleep(1)

    def address(url: str, origin: tuple = (61, 148)) -> None:
        guest.qmp.click(ADDRESS[0] - 61 + origin[0], ADDRESS[1] - 148 + origin[1], *guest.size)
        guest.qmp.tap("home")
        for _ in range(64):
            guest.qmp.tap("delete", hold=0.005)
        guest.qmp.text(url)
        guest.qmp.tap("ret")

    def wait_at(text: str, mark: int, timeout: float = 30) -> float:
        begun = time.monotonic()
        while time.monotonic() - begun < timeout:
            if text in (vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]:
                return time.monotonic()
            time.sleep(0.1)
        raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")

    def open_app() -> int:
        mark = guest.mark()
        guest.launch("NetSurf")
        guest.wait("LINUXRUN BEGIN /usr/bin/netsurf", 90, mark)
        expect(START, "start", True, 60)
        return mark

    def filled(colour: str, name: str, edges: tuple, present: bool = True, timeout: float = 40) -> None:
        """Wartet, bis die Farbe an allen Randpunkten des maximierten Inhalts steht (oder, mit present=False, an keinem)."""
        needle = tuple(bytes.fromhex(colour))
        deadline = time.monotonic() + timeout
        while True:
            picture = rechner.Picture(guest.shot(name))
            hits = [picture.at(x, y) == needle for x, y in edges]
            if (all(hits) if present else not any(hits)) and count_colour(picture, colour) >= MIN_POINTS:
                return
            if time.monotonic() > deadline:
                raise RuntimeError(f"{name}: Farbe #{colour} an {edges}: {hits}")
            time.sleep(1)

    def click_page(colour: str, name: str, dx: int, dy: int) -> None:
        """Klickt dx/dy Punkte neben der linken oberen Ecke des Seitenbereichs der Hintergrundfarbe."""
        box = rechner.Picture(guest.shot(name)).bbox(tuple(bytes.fromhex(colour)))
        if box is None:
            raise RuntimeError(f"{name}: Hintergrund #{colour} fehlt")
        guest.qmp.click(box[0] + dx, box[1] + dy, *guest.size)

    def reached(port: int, method: str, path: str) -> list:
        return [hit for hit in Site.hits if hit[:3] == (port, method, path)]

    def warning_flow() -> None:
        """#836: HTTPS->HTTP-Weiterleitung und Formulare von HTTPS an http:// warnen; HTTPS->HTTPS und HTTP->HTTP nicht."""
        http_port = ports[0]
        address(f"{https_base}/https-umleitung")
        expect(REDIRECTED, "https-https", True)
        expect(WARN_COLOUR, "https-https-ohne-warnung", False)
        address(f"{https_base}/downgrade")
        expect(WARN_COLOUR, "warnung-weiterleitung", True)
        expect(REDIRECTED, "warnung-weiterleitung-ziel", False)
        if reached(http_port, "GET", "/ziel-herabgestuft.html"):
            raise RuntimeError("Weiterleitung auf http:// erreichte den Server vor der Bestaetigung")
        click_page(WARN_COLOUR, "warnung-weiterleitung", *WARN_LINK)
        expect(REDIRECTED, "warnung-weiterleitung-klick", True)
        for method, colour in (("post", POST_COLOUR), ("get", GET_COLOUR)):
            address(f"{https_base}/formular-{method}")
            expect(FORM_COLOUR, f"formular-{method}", True)
            click_page(FORM_COLOUR, f"formular-{method}", 50, 50)
            expect(WARN_COLOUR, f"warnung-formular-{method}", True)
            expect(colour, f"warnung-formular-{method}-ziel", False)
            if reached(http_port, method.upper(), f"/{method}" + ("?feld=1" if method == "get" else "")):
                raise RuntimeError(f"Formular ({method}) erreichte http:// vor der Bestaetigung")
            click_page(WARN_COLOUR, f"warnung-formular-{method}", *(WARN_BUTTON if method == "post" else WARN_LINK))
            expect(colour, f"warnung-formular-{method}-klick", True)
        post = reached(http_port, "POST", "/post")
        if len(post) != 1 or post[0][3] != "feld=1":
            raise RuntimeError(f"POST am Ziel: {post}")

    def maximize_and_back() -> None:
        # Randpunkte des maximierten Inhalts; das Fenster 800x560 reicht nicht bis dorthin. Der Seitenbereich
        # endet bei x=1900, ab x=1901 liegt die senkrechte Bildlaufleiste (Gastbild KVM, a3e5c2956).
        edges = ((LARGE[0] + 8, LARGE[1] + 860), (LARGE[0] + 1880, LARGE[1] + 460), (LARGE[0] + 1880, LARGE[1] + 860))
        address(f"{http_base}/seite.html")
        expect(HTTP_PAGE, "vor-maximieren", True)
        guest.qmp.click(*MAXIMIZE, *guest.size)
        filled(HTTP_PAGE, "maximiert", edges)
        address(f"{http_base}/umleitung", LARGE)
        filled(REDIRECTED, "maximiert-adresse", edges)
        guest.qmp.click(LARGE[0] + 10, LARGE[1] + 13, *guest.size)
        filled(HTTP_PAGE, "maximiert-zurueck", edges)
        guest.qmp.click(*RESTORE, *guest.size)
        filled(HTTP_PAGE, "wiederhergestellt", edges, present=False)

    def close_app(shift: int = 0) -> float:
        # Das Fenster des Wiederstarts erscheint um eine Kaskadenstufe (28 Punkte) versetzt.
        closed = guest.mark()
        guest.qmp.click(CLOSE[0] + shift, CLOSE[1] + shift, *guest.size)
        t_closed = wait_at("LINUXRUN WINDOW CLOSED", closed)
        t_end = wait_at("LINUXRUN END exit 0", closed)
        if "LINUXRUN WINDOW SIG" in (vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace")[closed:]:
            raise RuntimeError("Signal nach Schliessen des Fensters")
        if t_end - t_closed > 5:
            raise RuntimeError(f"Ende erst {t_end - t_closed:.1f} s nach dem Schliessen")
        return t_end - t_closed

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.dhcp()
        guest.pkg("update --from /data/repo1", f"Katalog geladen (Generation 1, {len(PACKAGES)} Pakete).", 300)
        guest.pkg("install --from /data/repo1 netsurf", "netsurf ", 600)
        if args.wasm_package:
            guest.pkg("install-local /data/pkgs/netsurf/1.0.0", "netsurf 1.0.0 installiert.", 600)
        guest.desktop()
        # Einfuehrungsfenster des ersten Desktop-Starts schliessen (sonst verschiebt es das erste Paketfenster, wie bei test-help-guest.py).
        time.sleep(3)
        for key in ("tab", "tab", "ret"):
            guest.qmp.tap(key)
        time.sleep(1)

        open_app()
        time.sleep(2)
        native_share, native_box = foreground_share(rechner.Picture(guest.shot("start-nativ")), START)
        guest.log(f"Startseite da (Seitenbereich {native_box}, {native_share:.2f} % nicht Hintergrund)")
        address(f"{http_base}/seite.html")
        expect(HTTP_PAGE, "http-seite", True)
        address(f"{http_base}/umleitung")
        expect(REDIRECTED, "http-umleitung", True)
        guest.log("HTTP und Weiterleitung ok")
        address(f"{https_base}/https.html")
        expect(HTTPS_PAGE, "https-testca", True)
        guest.log("HTTPS mit Test-CA ok")
        address(f"{self_base}/untrusted.html")
        expect(UNTRUSTED, "https-selbstsigniert", False)
        guest.log("HTTPS selbstsigniert abgelehnt")
        address(f"{http_base}/kontrolle")
        expect(MIXED_COLOUR, "kontrolle-http", True)
        address(f"{https_base}/gemischt")
        expect(BASE_COLOUR, "gemischt-https", True)
        expect(MIXED_COLOUR, "gemischt-https-css", False)
        guest.log("Mixed Content: http-Stylesheet auf HTTPS-Seite blockiert, Kontrolle ueber HTTP laedt es")
        warning_flow()
        guest.log("HTTPS->HTTP-Weiterleitung und Formulare (POST, GET) an http:// warnen, Klick laedt das Ziel; HTTPS->HTTPS ohne Warnung")
        maximize_and_back()
        guest.log("Maximiert: Seite bis an den Rand, Adresse und Zurueck bedienbar, wiederhergestellt")
        seconds = close_app()
        guest.log(f"NetSurf ueber X beendet (exit 0, {seconds:.1f} s, kein Signal)")

        open_app()
        seconds = close_app(28)
        guest.log(f"Wiederstart ueber X beendet (exit 0, {seconds:.1f} s)")
        compared = ""
        if args.wasm_package:
            # Das Menue hat oben die native Version gestartet (LINUXRUN BEGIN); die Wasm-Version nur auf Anforderung.
            mark = guest.mark()
            guest.shell("run --pkg netsurf --wasm")
            guest.desktop()
            guest.wait("APP netsurf erstes Bild", 180, mark)
            expect(START, "start-wasm", True, 60)
            time.sleep(2)
            wasm_share, wasm_box = foreground_share(rechner.Picture(guest.shot("start-wasm-vergleich")), START)
            guest.log(f"Wasm-Startseite (Seitenbereich {wasm_box}, {wasm_share:.2f} % nicht Hintergrund)")
            if (wasm_box[2] - wasm_box[0], wasm_box[3] - wasm_box[1]) != (native_box[2] - native_box[0], native_box[3] - native_box[1]):
                raise RuntimeError(f"Seitenbereich nativ {native_box} und Wasm {wasm_box} verschieden gross")
            if abs(native_share - wasm_share) > WASM_TOLERANCE:
                raise RuntimeError(f"Startseite nativ {native_share:.2f} % gegen Wasm {wasm_share:.2f} %")
            compared = f", Bild wie Wasm ({native_share:.2f} gegen {wasm_share:.2f} %)"
        print(f"NETSURF_NATIVE_GUEST PASS 2 Starts, maximiert{compared}; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"NETSURF_NATIVE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        for server in (plain, good, selfsigned):
            server.shutdown()
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
