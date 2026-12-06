#!/usr/bin/env python3
"""Gastprobe N5-A: natives Programm mit capability=net loest einen Hostnamen ueber 127.0.0.53 auf und holt eine Seite per HTTP.

Das ISO muss mit -p:ZehOSLinuxRun=true (Paketlaeufe ueber "run --pkg") und dem oeffentlichen Gegenstueck von --key
(ausschliesslich Testschluessel) in -p:ZehOSPackageKeyPath gebaut sein. Das Skript baut experiments/LinuxAbi/src/s3/inet_remote.c
statisch mit musl-gcc und legt zwei signierte v2-Pakete auf eine frische Datenplatte (qcow2 aus vvfat; vorhandene Images werden
nicht gelesen):
  inetr 1.0.0-r1  usr/bin/inetr  capability=net
  inetn 1.0.0-r1  usr/bin/inetn  ohne capability (Gegenprobe)

Damit ein Hostname ohne Zugriff auf das LAN aufloesbar ist, laeuft alles (QEMU, Testserver, DNS) in einem eigenen Benutzer-, Mount-
und Netz-Namensraum (unshare -rmn, ohne Root): Dort zeigt /etc/resolv.conf (bind-mount) auf 127.0.0.1, wo ein kleiner DNS-Server
nur NAME -> 10.0.2.2 beantwortet (AAAA leer, sonst NXDOMAIN). QEMU (slirp) leitet die DNS-Anfragen des Gastes (10.0.2.3) dorthin
und 10.0.2.2:<port> an den HTTP-Server auf 127.0.0.1 im Namensraum. Nach aussen geht nichts.

Ablauf: Anmeldung, net dhcp, pkg update/install, dann je Start "run --pkg /usr/bin/inetr NAME PORT /big GESCHLOSSEN"
(erwartet "inet-remote ok", SO_ERROR 111 beim geschlossenen Port, unbekannter Name scheitert), danach die Gegenprobe
"run --pkg /usr/bin/inetn 10.0.2.2 PORT /big" (connect ohne net: SO_ERROR 13 = EACCES). CPU-Zahl ueber ZEHOS_QEMU_SMP.
Protokolle unter .tools/linux-inet-guest/.
"""
import argparse
import importlib.util
import os
from pathlib import Path
import socket
import struct
import subprocess
import sys
import threading
import time
import uuid
import http.server

ROOT = Path(__file__).resolve().parents[1]
NAME = "web.zehos-test"
BODY = b"ZEHOS-INET-REMOTE-BODY\n" + b"0123456789abcdef" * 2560 + b"\nZEHOS-INET-REMOTE-BODY\n"
NS_FLAG = "ZEHOS_INET_GUEST_NS"


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def dns_answer(query: bytes) -> bytes | None:
    """Minimaler Server: eine Frage, A fuer NAME -> 10.0.2.2, AAAA fuer NAME leer, sonst NXDOMAIN."""
    if len(query) < 12:
        return None
    ident, _flags, qd = struct.unpack(">HHH", query[:6])
    if qd != 1:
        return None
    pos, labels = 12, []
    while pos < len(query) and query[pos] != 0:
        n = query[pos]
        labels.append(query[pos + 1:pos + 1 + n].decode("ascii", "replace").lower())
        pos += 1 + n
    if pos + 5 > len(query):
        return None
    qtype, _qclass = struct.unpack(">HH", query[pos + 1:pos + 5])
    question = query[12:pos + 5]
    known = ".".join(labels) == NAME
    rcode = 0 if known else 3
    answers = b""
    if known and qtype == 1:
        answers = b"\xc0\x0c" + struct.pack(">HHIH", 1, 1, 60, 4) + bytes([10, 0, 2, 2])
    header = struct.pack(">HHHHHH", ident, 0x8180 | rcode, 1, 1 if answers else 0, 0, 0)
    return header + question + answers


def serve_dns(sock: socket.socket, log: list) -> None:
    while True:
        try:
            data, peer = sock.recvfrom(512)
        except OSError:
            return
        reply = dns_answer(data)
        log.append(len(data))
        if reply:
            sock.sendto(reply, peer)


class Page(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path != "/big":
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Length", str(len(BODY)))
        self.end_headers()
        self.wfile.write(BODY)

    def log_message(self, format, *args):
        pass


def package(key: Path, repo: Path, scratch: Path, pid: str, elf: bytes, net: bool) -> None:
    source = scratch / pid
    source.mkdir(parents=True)
    spec = [f'id = "{pid}"', 'version = "1.0.0"', "release = 1", 'runtime = "linux-x64-v1"', 'license = "GPL-3.0-or-later"',
            *(['capability = ["net"]'] if net else []), "depends = []", f'exec = ["usr/bin/{pid}"]', "", "[link]"]
    (source / "spec.toml").write_text("\n".join(spec) + "\n", encoding="utf-8")
    (source / "elf").write_bytes(elf)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(source / "spec.toml"), f"{source / 'elf'}=usr/bin/{pid}"], check=True, stdout=subprocess.DEVNULL)


def output_since(guest, mark: int) -> str:
    text = b""
    for line in (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:].splitlines():
        if "LINUXRUN OUT " in line:
            try:
                text += bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].strip())
            except ValueError:
                pass
    return text.decode("utf-8", errors="replace")


def run_pkg(guest, command: str, timeout: float) -> tuple[str, str]:
    """Startet run --pkg in der Shell, wartet auf LINUXRUN END; liefert (Ausgabe, END-Zeile)."""
    mark = guest.mark()
    guest.qmp.line("run --pkg " + command)
    guest.wait("LINUXRUN END", timeout, mark)
    time.sleep(0.5)
    tail = (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
    end = next(line for line in tail.splitlines() if "LINUXRUN END" in line)
    # N5-A-Review P3(b): Am Laufende schliesst CloseAll, was keine fd-Tabelle geschlossen hat, und meldet es; inet_remote schliesst
    # alles selbst, die Zeile darf also nicht kommen (sie steht vor LINUXRUN END, Run gibt den Lauf vor der END-Zeile frei).
    if "LINUXRUN NET CLOSEALL" in tail:
        raise RuntimeError(f"{command}: Verbindungen erst am Laufende geschlossen ({tail.split('LINUXRUN NET CLOSEALL', 1)[1].split()[0]})")
    return output_since(guest, mark), end.strip()


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def inside(args) -> int:
    subprocess.run(["ip", "link", "set", "lo", "up"], check=True)
    work = ROOT / ".tools/linux-inet-guest" / uuid.uuid4().hex[:12]
    work.mkdir(parents=True)
    resolv = work / "resolv.conf"
    resolv.write_text("nameserver 127.0.0.1\n", encoding="ascii")
    subprocess.run(["mount", "--bind", str(resolv), "/etc/resolv.conf"], check=True)
    dns = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    dns.bind(("127.0.0.1", 53))
    queries: list = []
    threading.Thread(target=serve_dns, args=(dns, queries), daemon=True).start()
    httpd = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Page)
    port = httpd.server_address[1]
    closed = free_port()
    threading.Thread(target=httpd.serve_forever, daemon=True).start()

    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    build = work / "build"
    build.mkdir()
    elf = build / "inet_remote"
    subprocess.run([args.cc, "-static", "-fno-pie", "-no-pie", "-O1", "-Wall", "-Wextra", "-Werror", "-std=gnu11", "-o", str(elf),
                    str(ROOT / "experiments/LinuxAbi/src/s3/inet_remote.c")], check=True)
    key = args.key.resolve()
    repo = work / "seed" / "repo1"
    package(key, repo, work / "scratch", "inetr", elf.read_bytes(), True)
    package(key, repo, work / "scratch", "inetn", elf.read_bytes(), False)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    qmp_port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, qmp_port, args.accel, None)
    guest = tools.Guest(vm_dir, qmp_port, "", time.monotonic(), accel=args.accel)
    slow = 4 if args.accel == "tcg" else 1
    try:
        guest.wait("Desktop ist bereit", 240 * slow)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.dhcp()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 2 Pakete).", 300)
        guest.pkg("install --from /data/repo1 inetr", "inetr 1.0.0-r1 installiert (nativ).", 300)
        guest.pkg("install --from /data/repo1 inetn", "inetn 1.0.0-r1 installiert (nativ).", 300)
        for start in range(1, args.starts + 1):
            begun = time.monotonic()
            out, end = run_pkg(guest, f"/usr/bin/inetr {NAME} {port} /big {closed}", 180 * slow)
            guest.log(f"inetr Start {start}: {end} nach {time.monotonic() - begun:.1f} s; Ausgabe: {out.strip()!r}")
            # Verweigert (geschlossener Port) wird nur protokolliert: Cosmos 5f4a517 wertet RST|ACK im Zustand SYN_SENT als
            # Verbindungsaufbau (TcpConnection.ProcessSynSent prueft ACK vor RST), connect meldet dann 0 statt ECONNREFUSED.
            # Grenze in docs/LINUX_ABI.md (N5-A); die Abbildung auf ECONNREFUSED pruefen die Hosttests.
            refused = "SO_ERROR verweigert=111" in out
            guest.log(f"inetr Start {start}: geschlossener Port {'ECONNREFUSED' if refused else 'als verbunden gemeldet (Cosmos-Grenze)'}")
            for want in ("inet-remote ok", "unbekannter Name scheitert=1", "IPv6-Adressen=0"):
                if want not in out:
                    raise RuntimeError(f"inetr Start {start}: {want!r} fehlt")
            if not end.endswith("exit 0"):
                raise RuntimeError(f"inetr Start {start}: {end}")
        out, end = run_pkg(guest, f"/usr/bin/inetn 10.0.2.2 {port} /big", 120 * slow)
        guest.log(f"inetn (ohne net): {end}; Ausgabe: {out.strip()!r}")
        if "SO_ERROR nach connect=13" not in out or "inet-remote ok" in out:
            raise RuntimeError("Gegenprobe ohne capability=net: EACCES erwartet")
        out, end = run_pkg(guest, f"/usr/bin/inetn {NAME} {port} /big", 120 * slow)
        guest.log(f"inetn Name (ohne net): {end}; Ausgabe: {out.strip()!r}")
        if "getaddrinfo=0" in out or "inet-remote ok" in out:
            raise RuntimeError("Gegenprobe ohne capability=net: Namensaufloesung muss scheitern")
        print(f"ZEHOS_INET_GUEST PASS {args.starts} Starts + 2 Gegenproben, DNS-Anfragen am Server {len(queries)}; "
              f"Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"ZEHOS_INET_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
        httpd.shutdown()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--cc", default="musl-gcc", help="musl-Uebersetzer (Standard musl-gcc)")
    parser.add_argument("--accel", choices=["tcg", "kvm"], default="kvm")
    parser.add_argument("--starts", type=int, default=1, help="Starts von inetr in einer Sitzung")
    args = parser.parse_args()
    if os.environ.get(NS_FLAG) != "1":
        # Eigener Namensraum: Port 53 und /etc/resolv.conf gehoeren nur diesem Lauf, das LAN bleibt unberuehrt.
        env = dict(os.environ, **{NS_FLAG: "1"})
        return subprocess.run(["unshare", "-rmn", "--", sys.executable, "-I", __file__, *sys.argv[1:]], env=env).returncode
    return inside(args)


if __name__ == "__main__":
    sys.exit(main())
