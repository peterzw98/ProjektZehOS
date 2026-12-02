#!/usr/bin/env python3
"""Gastprobe N5-G: NetSurf nativ (pkgs/netsurf, Paket v2 mit entry) ueber das Startmenue des ZehOS-Desktops unter QEMU.

Das ISO muss mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich
Testschluessel) in -p:ZehOSPackageKeyPath gebaut sein (wie bei scripts/test-rechner-native-guest.py). --build ist der Ordner
mit den Bauausgaben von scripts/build-native-package.py: Unterordner netsurf, musl, libcurl, openssl, ca-certificates.
Das Skript erzeugt eine Test-CA (openssl), haengt sie an das Zertifikatspaket des Testrepositorys (nur dort, nie ins echte Paket),
legt alle Pakete signiert auf eine frische Datenplatte (qcow2; vorhandene Images werden nicht gelesen) und prueft im Gast:
  1. pkg native install netsurf (zieht musl, libcurl, openssl, ca-certificates nach), Startmenue "NetSurf": Startseite (d8ecff).
  2. HTTP (lokaler Testserver, Gast sieht ihn als 10.0.2.2): Seite und Weiterleitung.
  3. HTTPS mit Zertifikat der Test-CA: Seite erscheint; HTTPS mit selbstsigniertem Zertifikat: Seite erscheint nicht.
  4. Mixed Content: HTTPS-Seite mit http-Stylesheet zeigt die Stylesheet-Farbe nicht, dieselbe Seite ueber HTTP schon.
  5. Schliessen ueber X: "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s, kein Signal. Wiederstart und Schliessen.
Die Seiten unterscheiden sich durch Farbflaechen (Mindestzahl Punkte im Bildschirmfoto). Protokolle und Bilder unter
.tools/netsurf-native-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4). Fenster: erstes Paketfenster 800x560, Inhalt ab 33,120.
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
PACKAGES = ("musl", "libcurl", "openssl", "ca-certificates", "netsurf")
START = "d8ecff"
HTTP_PAGE, REDIRECTED, HTTPS_PAGE = "00ff40", "ff8000", "ff00c0"
BASE_COLOUR, MIXED_COLOUR, UNTRUSTED = "c0c000", "00a0ff", "ff0040"
MIN_POINTS = 4000
ADDRESS = (33 + 284, 120 + 13)  # Adresszeile im Inhalt (wie test-netsurf-desktop.py)
CLOSE = (812, 100)              # X des ersten Paketfensters


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def page(colour: str, extra: str = "", title: str = "T") -> bytes:
    return (f"<!doctype html><title>{title}</title><style>html,body{{margin:0;background:#{colour}}}</style>{extra}"
            f"<p>{title}</p>").encode()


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

    def do_GET(self) -> None:
        css = f'<link rel="stylesheet" href="http://10.0.2.2:{Site.http_port}/marker.css">'
        if self.path == "/seite.html":
            self.send(200, page(HTTP_PAGE, title="HTTP"))
        elif self.path == "/umleitung":
            self.send(302, b"", headers=[("Location", "/ziel.html")])
        elif self.path == "/ziel.html":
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
    parser.add_argument("--build", type=Path, required=True, help="Ordner mit den Bauausgaben (netsurf, musl, libcurl, openssl, ca-certificates)")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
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

    def address(url: str) -> None:
        guest.qmp.click(*ADDRESS, *guest.size)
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
        guest.pkg("native update --from /data/repo1", f"Katalog v2 geladen (Generation 1, {len(PACKAGES)} Pakete).", 300)
        guest.pkg("native install --from /data/repo1 netsurf", "v2 installiert:", 600)
        guest.desktop()

        open_app()
        guest.log("Startseite da")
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
        seconds = close_app()
        guest.log(f"NetSurf ueber X beendet (exit 0, {seconds:.1f} s, kein Signal)")

        open_app()
        seconds = close_app(28)
        guest.log(f"Wiederstart ueber X beendet (exit 0, {seconds:.1f} s)")
        print(f"NETSURF_NATIVE_GUEST PASS 2 Starts; Protokolle: {work}", flush=True)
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
