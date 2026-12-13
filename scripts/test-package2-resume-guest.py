#!/usr/bin/env python3
"""Gastprobe P2b: Wiederaufnahme eines abgebrochenen Paketdownloads ("pkg install" ueber HTTPS mit Range).

ISO: Bau mit -p:ZehOSPackageKeyPath=<tls>/public.b64 und -p:ZehOSPackageTestCaPath=<tls>/ca.pem (Umgebungsvariablen). Das Skript legt die
Test-CA und den Schluessel unter --tls an (fehlt er, wird er erzeugt; dann muss das ISO danach gebaut werden). Ein lokaler HTTPS-Server
(Serverzertifikat fuer 10.0.2.2, Range-faehig) liefert das Paket big (--mib MiB Zufallsdaten). Der erste Abruf der Inhaltsdatei wird nach der
Haelfte hart getrennt (Socket zu, statt die Netzkarte zu ziehen); optional folgt ein Neustart des Gastes (--reboot). Der zweite
"pkg install big" muss mit Range ab dem Abbruchpunkt laden und das Paket installieren. Ausgabe: Zeiten und die Abrufe des Servers.
Protokolle unter .tools/package2-resume-guest/.
"""
import argparse
import http.server
import importlib.util
import os
from pathlib import Path
import ssl
import subprocess
import sys
import threading
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class Repo(http.server.BaseHTTPRequestHandler):
    root: Path
    cut_at = 0           # Bytes, nach denen der erste Abruf der Inhaltsdatei abbricht (0 = nie)
    cut_done = threading.Event()
    log: list = []       # (Pfad, Range, gesendete Bytes, abgebrochen)

    def log_message(self, format, *args):
        pass

    def do_GET(self):
        path = self.root / self.path.lstrip("/")
        if not path.is_file():
            self.send_error(404)
            return
        size = path.stat().st_size
        header, start, status = self.headers.get("Range"), 0, 200
        if header and header.startswith("bytes=") and header.endswith("-"):
            start, status = int(header[6:-1]), 206
        length = size - start
        cut = Repo.cut_at > 0 and not Repo.cut_done.is_set() and path.name == "daten" and start == 0
        self.send_response(status)
        self.send_header("Content-Length", str(length))
        if status == 206:
            self.send_header("Content-Range", f"bytes {start}-{size - 1}/{size}")
        self.end_headers()
        sent = 0
        try:
            with path.open("rb") as handle:
                handle.seek(start)
                while sent < length:
                    if cut and sent >= Repo.cut_at:
                        Repo.cut_done.set()
                        self.connection.shutdown(2)
                        break
                    block = handle.read(min(65536, length - sent, (Repo.cut_at - sent) if cut else length))
                    self.wfile.write(block)
                    sent += len(block)
        except OSError:
            pass
        Repo.log.append((self.path, header, sent, cut))


def make_tls(tls: Path) -> None:
    if (tls / "good.pem").exists():
        return
    tls.mkdir(parents=True, exist_ok=True)

    def run(*arguments):
        subprocess.run(["openssl", *arguments], check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, cwd=tls)
    run("genpkey", "-algorithm", "ed25519", "-out", "key.pem")
    der = subprocess.run(["openssl", "pkey", "-in", "key.pem", "-pubout", "-outform", "DER"], check=True, capture_output=True, cwd=tls).stdout
    import base64
    (tls / "public.b64").write_text(base64.b64encode(der[-32:]).decode() + "\n")
    run("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", "ca.key", "-out", "ca.pem", "-days", "3", "-subj", "/CN=ZehOS Test CA",
        "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "keyUsage=critical,keyCertSign,cRLSign")
    (tls / "san.cnf").write_text("subjectAltName=IP:10.0.2.2\nbasicConstraints=CA:FALSE\n")
    run("req", "-newkey", "rsa:2048", "-nodes", "-keyout", "good.key", "-out", "good.csr", "-subj", "/CN=10.0.2.2")
    run("x509", "-req", "-in", "good.csr", "-CA", "ca.pem", "-CAkey", "ca.key", "-CAcreateserial", "-out", "good.pem", "-days", "3",
        "-extfile", "san.cnf")


def relogin(tools, guest) -> None:
    """Anmeldung nach einem Neustart mit vorhandenem Konto.

    Der Anmeldebildschirm zeigt den Benutzer dann schon an und will nur das Kennwort; Guest.login(first=False) tippt zuerst den Namen,
    der im Kennwortfeld landet ("Zugriff verweigert")."""
    mark = guest.mark()
    guest.qmp.line(tools.TEST_PASSWORD)
    guest.wait("Benutzer angemeldet.", 120, mark)
    time.sleep(1)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--tls", type=Path, default=ROOT / ".tools/p2b-guest/tls")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    parser.add_argument("--mib", type=int, default=100)
    parser.add_argument("--reboot", action="store_true", help="Gast zwischen Abbruch und Wiederholung neu starten")
    args = parser.parse_args()
    make_tls(args.tls)
    tools, base = load("t", "test-wasm-doom-desktop.py"), load("b", "test-package2-guest.py")
    work = ROOT / ".tools/package2-resume-guest" / uuid.uuid4().hex[:12]
    repo = work / "repo"
    size = args.mib * 1024 * 1024
    base.package((args.tls / "key.pem").resolve(), repo, work / "scratch",
                 ("big", "1.0.0", 1, [], [("usr/share/big/daten", os.urandom(size), False)], {}))
    base.catalog((args.tls / "key.pem").resolve(), repo, 1)
    Repo.root, Repo.cut_at = repo, size // 2
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Repo)
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    context.load_cert_chain(args.tls / "good.pem", args.tls / "good.key")
    server.socket = context.wrap_socket(server.socket, server_side=True)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    source = f"https://10.0.2.2:{server.server_address[1]}/"
    seed = work / "seed"
    seed.mkdir()
    (seed / "platzhalter").write_bytes(b"x")
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(seed, vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, source, time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell(f"pkg source {source}")
        guest.dhcp()
        guest.update_catalog()
        if os.environ.get("P2B_CONTROL"):  # Kontrolle: Neustart und Anmeldung ohne Download
            mark = guest.mark()
            guest.qmp.line("reboot")
            guest.wait("Desktop ist bereit", 240, mark)
            time.sleep(5)
            relogin(tools, guest)
            print("KONTROLLE Anmeldung nach Neustart ok")
            return 0
        mark = guest.mark()
        t0 = time.monotonic()
        guest.qmp.line("pkg install big")
        deadline = time.monotonic() + 900
        while not Repo.cut_done.wait(1):
            if time.monotonic() > deadline:
                raise TimeoutError("Server hat die Inhaltsdatei nie ausgeliefert")
        first = time.monotonic() - t0
        time.sleep(20)  # Fehlschlag im Gast abwarten
        print(f"erster Versuch: abgebrochen nach {first:.0f} s", flush=True)
        guest.shot("nach-abbruch")
        if args.reboot:
            mark = guest.mark()
            guest.qmp.line("reboot")
            guest.wait("Desktop ist bereit", 240, mark)
            time.sleep(5)  # Konten und Netz nach dem Start in Ruhe laden lassen
            relogin(tools, guest)
            guest.shell(f"pkg source {source}")
            guest.dhcp()
        t1 = time.monotonic()
        guest.pkg("install big", "big 1.0.0-r1 installiert", 900)
        second = time.monotonic() - t1
        ranges = [entry for entry in Repo.log if entry[0].endswith("/daten")]
        print(f"Abrufe der Inhaltsdatei (Pfad, Range, Bytes, Abbruch): {ranges}", flush=True)
        resumed = [entry for entry in ranges if entry[1] and not entry[1].startswith("bytes=0-")]
        if not resumed:
            raise RuntimeError("zweiter Versuch hat keinen Teilabruf (Range ab Versatz > 0) gesendet")
        guest.pkg("resolve /usr/share/big/daten", "resolve usr/share/big/daten: big 1.0.0-r1", 120)
        print(f"PACKAGE2_RESUME_GUEST PASS {args.mib} MiB, erster Versuch {first:.0f} s bis Abbruch, zweiter {second:.0f} s, "
              f"Teilabruf {resumed[0][1]} lieferte {resumed[0][2]} Bytes, reboot={args.reboot}; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"PACKAGE2_RESUME_GUEST FAIL {error}; Abrufe: {Repo.log}; Protokolle: {work}", flush=True)
        return 1
    finally:
        server.shutdown()
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
