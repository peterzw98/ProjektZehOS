#!/usr/bin/env python3
"""Gemeinsame QEMU-Hilfen fuer die Gastskripte: QMP-Tastatur und -Bildschirmfotos, Wegwerfplatten, QEMU-Start, Suche nach
seriellen Marken (tolerant gegen zerteilte Zeilen) und Guest (Anmeldung, Shell, Desktop, pkg, Start und Ende einer App).

Die Datei ist kein eigener Test mehr: Bis #867 prueften ihre Szenarien (full, remove, reboot, upgrade, corrupt, minkernel,
aot*) Wasm-Pakete mit Doom und der zehos_v1-Testapp. Seit ZehOS keine Wasm-Pakete mehr startet, sind Szenarien, Fixtures
und Snapshot-Vorbereitung entfernt; die Geschichte steht in Git und in docs/WASM_FEASIBILITY.md. Der Dateiname bleibt,
weil rund 60 Gastskripte und Skripttests sie unter diesem Pfad laden. Pakete prueft heute scripts/test-package2-all.py.
"""

import json
import os
import re
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
# Nur fuer diese Wegwerf-VMs; die Datenlaufwerke sind Kopien im Arbeitsordner.
TEST_USER, TEST_PASSWORD = "tester", "testkennwort1"
# Deutsche Tastaturbelegung des Gasts (DEStandardLayout) liegt zentral in scripts/guest_keys.py.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from guest_keys import key_for  # noqa: E402


class Qmp:
    def __init__(self, port: int):
        deadline = time.monotonic() + 60
        while True:
            try:
                self.stream = socket.create_connection(("127.0.0.1", port), timeout=60).makefile("rwb")
                break
            except OSError:
                if time.monotonic() > deadline:
                    raise
                time.sleep(0.5)
        self.stream.readline()
        self.command("qmp_capabilities")

    def command(self, name: str, arguments: dict | None = None) -> dict:
        message = {"execute": name, **({"arguments": arguments} if arguments else {})}
        self.stream.write((json.dumps(message) + "\n").encode())
        self.stream.flush()
        while True:
            line = self.stream.readline()
            if not line:
                raise ConnectionError(f"QMP {name}: Verbindung beendet")
            reply = json.loads(line)
            if "return" in reply or "error" in reply:
                if "error" in reply:
                    raise RuntimeError(f"QMP {name}: {reply['error']}")
                return reply

    def quit(self) -> None:
        # QEMU beendet sich oft, bevor die Antwort gelesen ist; unter Linux kommt dann ein Reset statt "return".
        try:
            self.command("quit")
        except ConnectionError:
            pass

    def key(self, qcode: str, down: bool) -> None:
        self.command("input-send-event", {"events": [{"type": "key", "data": {"down": down, "key": {"type": "qcode", "data": qcode}}}]})

    def tap(self, *qcodes: str, hold: float = 0.03) -> None:
        for qcode in qcodes:
            self.key(qcode, True)
        time.sleep(hold)
        for qcode in reversed(qcodes):
            self.key(qcode, False)
        time.sleep(0.04)

    def hold(self, qcode: str, seconds: float) -> None:
        self.key(qcode, True)
        time.sleep(seconds)
        self.key(qcode, False)

    def text(self, value: str) -> None:
        for character in value:
            shifted, name = key_for(character)
            self.tap("shift", name) if shifted else self.tap(name)

    def line(self, value: str) -> None:
        self.text(value)
        self.tap("ret")

    def move(self, x: int, y: int, width: int, height: int) -> None:
        position = [{"type": "abs", "data": {"axis": "x", "value": int(x * 32767 / (width - 1))}},
                    {"type": "abs", "data": {"axis": "y", "value": int(y * 32767 / (height - 1))}}]
        self.command("input-send-event", {"events": position})

    def click(self, x: int, y: int, width: int, height: int) -> None:
        self.move(x, y, width, height)
        time.sleep(0.2)
        for down in (True, False):
            self.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": "left"}}]})
            time.sleep(0.1)

    def drag(self, x: int, y: int, to_x: int, to_y: int, width: int, height: int) -> None:
        """Zieht mit gedrueckter linker Taste, etwa an einer Fensterecke."""
        for (px, py), down in (((x, y), True), ((to_x, to_y), False)):
            self.command("input-send-event", {"events": [
                {"type": "abs", "data": {"axis": "x", "value": int(px * 32767 / (width - 1))}},
                {"type": "abs", "data": {"axis": "y", "value": int(py * 32767 / (height - 1))}}]})
            time.sleep(0.2)
            self.command("input-send-event", {"events": [{"type": "btn", "data": {"down": down, "button": "left"}}]})
            time.sleep(0.2)

    def shot(self, path: Path) -> tuple[int, int]:
        ppm = path.with_suffix(".ppm")
        self.command("screendump", {"filename": str(ppm)})
        time.sleep(0.5)
        header, size, _, pixels = ppm.read_bytes().split(b"\n", 3)
        width, height = map(int, size.split())
        raw = b"".join(b"\0" + pixels[row * width * 3:(row + 1) * width * 3] for row in range(height))

        def chunk(kind: bytes, body: bytes) -> bytes:
            return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)

        path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                         + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))
        ppm.unlink()
        return width, height


def qemu_tool(name: str) -> Path:
    found = shutil.which(name)
    if found:
        return Path(found)
    # Die Cosmos CLI legt QEMU unter Linux ohne bin/ ab, unter Windows mit bin/ und .exe.
    for candidate in (Path.home() / ".cosmos/tools/qemu" / name, Path.home() / "AppData/Local/Cosmos/Tools/qemu/bin" / (name + ".exe")):
        if candidate.is_file():
            return candidate
    sys.exit(f"{name} nicht gefunden: weder im PATH noch unter ~/.cosmos/tools/qemu/ (Linux) "
             "oder ~/AppData/Local/Cosmos/Tools/qemu/bin/ (Windows)")


def qemu_img() -> tuple[list[str], dict[str, str] | None]:
    """Aufruf von qemu-img; der Linux-Wrapper der Cosmos CLI haengt -L an, das qemu-img ablehnt."""
    tool = qemu_tool("qemu-img")
    real = tool.with_name(tool.name + ".real")
    if not real.is_file():
        return [str(tool)], None
    environment = dict(os.environ)
    environment["LD_LIBRARY_PATH"] = os.pathsep.join(filter(None, [str(tool.parent / "lib"), environment.get("LD_LIBRARY_PATH")]))
    return [str(real)], environment


# Reservierte QMP-Ports dieses Prozesses; die Sperrdateien bleiben bis zum Prozessende offen.
_PORT_LOCK = threading.Lock()
_PORT_CLAIMS: dict[int, object] = {}


def free_port() -> int:
    """Liefert einen freien Loopback-Port und reserviert ihn prozessuebergreifend.

    Zwischen dem Freigeben der Probe und dem Start von QEMU kann ein anderer Lauf denselben Port ziehen
    (parallele Gastlaeufe mit --parallel). Deshalb haelt jeder Aufrufer eine flock-Sperrdatei je Port bis zum
    Prozessende; ein zweiter Prozess nimmt dann den naechsten Port. Ohne fcntl (Windows) gilt nur die Sperre im Prozess.
    """
    try:
        import fcntl
    except ImportError:
        fcntl = None
    directory = Path(tempfile.gettempdir()) / f"zehos-qmp-ports-{os.getuid() if hasattr(os, 'getuid') else 0}"
    directory.mkdir(parents=True, exist_ok=True)
    with _PORT_LOCK:
        for _ in range(200):
            with socket.socket() as probe:
                probe.bind(("127.0.0.1", 0))
                port = probe.getsockname()[1]
            if port in _PORT_CLAIMS:
                continue
            handle = None
            if fcntl is not None:
                handle = open(directory / f"{port}.lock", "w")
                try:
                    fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except OSError:  # ein anderer Prozess hat diesen Port reserviert
                    handle.close()
                    continue
            _PORT_CLAIMS[port] = handle
            return port
    raise RuntimeError("kein freier QMP-Port gefunden")


def create_disk(directory: Path, image: Path) -> None:
    """Erzeugt aus einem Ordner ein beschreibbares FAT-Datenlaufwerk (qcow2) ueber den vvfat-Treiber von QEMU."""
    tool, environment = qemu_img()
    subprocess.run([*tool, "convert", "-f", "vvfat", "-O", "qcow2", f"fat:{directory}", str(image)],
                   check=True, stdout=subprocess.DEVNULL, env=environment)


# Maschine und Geraete muessen beim Laden eines Snapshots gleich sein; sie gehen deshalb in dessen Schluessel ein.
MACHINE = ["-machine", "q35", "-m", "512M", "-vga", "std", "-boot", "d", "-display", "none", "-monitor", "none",
           "-action", "shutdown=poweroff,reboot=reset",
           "-device", "ahci,id=ahci", "-device", "ide-hd,drive=appdisk,bus=ahci.0",
           "-netdev", "user,id=net0", "-device", "e1000e,netdev=net0",
           "-device", "qemu-xhci,id=tabletbus", "-device", "usb-tablet,bus=tabletbus.0"]


def disk_cache_option() -> str:
    """Zusatz fuer -drive aus ZEHOS_QEMU_DISK_CACHE (leer: QEMU-Standard); der Aufrufer setzt ihn nur fuer Wegwerfkopien."""
    cache = os.environ.get("ZEHOS_QEMU_DISK_CACHE")
    return f",cache={cache}" if cache else ""


def start_qemu(iso: Path, disk: Path, work: Path, port: int, accel: str, loadvm: str | None,
               memory: str | None = None, extra: list[str] | None = None) -> subprocess.Popen:
    qemu = qemu_tool("qemu-system-x86_64")
    # memory ersetzt nur den Wert hinter -m; Snapshots (loadvm) brauchen den Standard aus MACHINE.
    if memory is not None and loadvm:
        raise ValueError("memory und loadvm schliessen sich aus")
    machine = MACHINE if memory is None else [memory if previous == "-m" else value
                                              for previous, value in zip(["", *MACHINE], MACHINE)]
    # Windows: bin/../share/qemu; Cosmos unter Linux: share/qemu neben dem Wrapper.
    share = next((d for d in (qemu.parent.parent / "share" / "qemu", qemu.parent / "share" / "qemu") if d.is_dir()),
                 qemu.parent.parent / "share" / "qemu")
    # Kennwortanlage und TLS brauchen RDSEED/RDRAND, die das Standardmodell nicht bietet. Unter WHPX bricht der
    # Gast mit -cpu max oder host jedoch sofort ab (Unexpected VP exit code 4); dort bleibt das Standardmodell.
    cpu = {"tcg": ["-cpu", "max"], "kvm": ["-cpu", "qemu64,+rdrand,+rdseed"]}.get(accel, [])
    # ZEHOS_QEMU_CPU ersetzt das CPU-Modell, etwa "host" fuer SMEP in der Ring-3-Probe (qemu64 bietet es nicht an).
    if os.environ.get("ZEHOS_QEMU_CPU"):
        cpu = ["-cpu", os.environ["ZEHOS_QEMU_CPU"]]
    arguments = [str(qemu), "-L", str(share), "-accel", accel, *cpu, *machine, "-cdrom", str(iso),
                 "-serial", f"file:{work / 'serial.log'}", "-qmp", f"tcp:127.0.0.1:{port},server=on,wait=off",
                 "-drive", f"file={disk},format=qcow2,if=none,id=appdisk" + disk_cache_option(),
                 *(["-loadvm", loadvm] if loadvm else [])]
    if os.environ.get("ZEHOS_QEMU_SMP"):
        arguments.extend(["-smp", os.environ["ZEHOS_QEMU_SMP"]])
    arguments.extend(extra or [])
    with (work / "stderr.log").open("w") as stderr:
        return subprocess.Popen(arguments, stdout=subprocess.DEVNULL, stderr=stderr)


# So lange darf eine abweichende Ergebniszeile stehen, bevor sie als Fehlschlag gilt; sie kann zerteilt sein.
MISMATCH_GRACE = 10
# Hoechstens so viele Unterbrechungen werden innerhalb einer Marke uebersprungen.
MAX_INTRUSIONS = 3


def find_marker(content: str, text: str, start: int) -> int:
    """Sucht text ab start und liefert die Position danach oder -1.

    Cosmos schreibt die serielle Ausgabe nicht zeilenatomar: ein Threadwechsel kann eine Marke mit Debugzeilen
    anderer Threads zerteilen, etwa "PKG Kata" + "D\\n[LowLevelMonitor] ...\\n" + "log geladen". Nach den ersten
    drei zusammenhaengenden Zeichen darf deshalb an einer Abweichung der Rest der fremden Zeile samt folgender
    "[...]"-Zeilen uebersprungen werden.
    """
    candidate = content.find(text[:3], start)
    while candidate >= 0:
        position, matched, skipped = candidate, 0, 0
        while matched < len(text):
            if position < len(content) and content[position] == text[matched]:
                position += 1
                matched += 1
                continue
            newline = content.find("\n", position)
            if matched < 3 or skipped == MAX_INTRUSIONS or newline < 0:
                break
            position, skipped = newline + 1, skipped + 1
            while content.startswith("[", position) and (newline := content.find("\n", position)) >= 0:
                position = newline + 1
        if matched == len(text):
            return position
        candidate = content.find(text[:3], candidate + 1)
    return -1


def wait_serial(work: Path, text: str, timeout: float, start: int = 0) -> int:
    """Wartet auf text ab Position start im seriellen Protokoll und liefert die Position danach."""
    prefix = None
    if text.startswith(("PKG ", "NET ", "APP ")):
        prefix = text[:text.index(" ", 4) + 1] if text.startswith("APP ") else text[:4]
    mismatch_since = None
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        log = work / "serial.log"
        content = log.read_text(encoding="utf-8", errors="replace") if log.exists() else ""
        found = find_marker(content, text, start)
        if found >= 0:
            return found
        # Eine vollstaendige Ergebniszeile derselben Art (PKG, NET, APP <id>) ohne den Text ist ein Fehlschlag.
        failure = content.find(prefix, start) if prefix else -1
        end = content.find("\n", failure) if failure >= 0 else -1
        if end > 0:
            mismatch_since = mismatch_since or time.monotonic()
            if time.monotonic() - mismatch_since > MISMATCH_GRACE:
                raise RuntimeError(f"Unerwartetes Ergebnis: {content[failure:end]}")
        time.sleep(0.5)
    raise TimeoutError(f"Kein '{text}' im seriellen Protokoll.")


# Erstes "pkg update" im Gast: unter TCG mit 1 CPU 304-315 s (Issue #674: smp.13 304 s, smp.16 315 s; Login 124 s,
# gesamt 530 s), unter KVM etwa 28 s. 120 s reichen unter TCG nicht (Matrixzelle doomquick 0/24).
CATALOG_TIMEOUT_TCG = 600
CATALOG_TIMEOUT = 120


def catalog_timeout(accel: str) -> float:
    """Zeitgrenze fuer 'PKG Katalog geladen' je Beschleuniger."""
    return CATALOG_TIMEOUT_TCG if accel == "tcg" else CATALOG_TIMEOUT


class Guest:
    """Bedienschritte einer laufenden VM; jeder Schritt wartet auf die passende serielle Marke."""

    def __init__(self, work: Path, port: int, source: str, started: float, doom_version: str = "1.0.0",
                 accel: str = "kvm"):
        self.accel = accel
        self.work, self.port, self.source, self.started = work, port, source, started
        # Das Testrepository liefert Doom 1.0.0; ein fremdes --source (veroeffentlichte Pakete) hat eine andere Version.
        self.doom_version = doom_version
        self.qmp: Qmp | None = None
        self.step = iter(range(1, 1000))
        self.size = (1920, 1080)
        # Das Suchfeld des Startmenues behaelt seinen Text; so viele Zeichen muessen vor der naechsten Suche weg.
        self.search = 0

    def log(self, text: str) -> None:
        print(f"{text}: {time.monotonic() - self.started:.0f} s", flush=True)

    def mark(self) -> int:
        log = self.work / "serial.log"
        return len(log.read_text(encoding="utf-8", errors="replace")) if log.exists() else 0

    def wait(self, text: str, timeout: float, mark: int = 0) -> int:
        return wait_serial(self.work, text, timeout, mark)

    def shot(self, name: str) -> Path:
        path = self.work / f"{next(self.step):02d}-{name}.png"
        self.size = self.qmp.shot(path)
        return path

    def connect(self) -> None:
        self.qmp = Qmp(self.port)

    def login(self, first: bool, timeout: float = 300, textshell: bool = False) -> None:
        """first = Ersteinrichtung (Name, Kennwort, Wiederholung). Sonst fragt der Desktop-Anmeldebildschirm (nach Start oder Neustart,
        seit #1031) nur das Kennwort; das einzige Konto ist vorgewaehlt. textshell = Wiederanmeldung nach "logout" in der Textshell:
        Sie fragt weiter erst nach dem Namen."""
        mark = self.mark()
        for value in (TEST_USER, TEST_PASSWORD, TEST_PASSWORD) if first else (TEST_USER, TEST_PASSWORD) if textshell else (TEST_PASSWORD,):
            self.qmp.line(value)
            time.sleep(0.5)
        # Die Ersteinrichtung (PBKDF2) dauert unter TCG unterschiedlich lange.
        self.wait("Benutzer angemeldet.", timeout, mark)
        self.log("angemeldet")
        time.sleep(1)

    def shell(self, *lines: str) -> None:
        """Wechselt vom Desktop in die Textshell; ein offenes Startmenue schliesst das erste Esc."""
        mark = self.mark()
        self.qmp.tap("esc")
        try:
            self.wait("Textshell aktiv.", 5, mark)
        except TimeoutError:
            self.qmp.tap("esc")
            self.wait("Textshell aktiv.", 30, mark)
        # Leerzeile zuerst: unter Last kann die erste Taste nach dem Wechsel verloren gehen.
        self.qmp.tap("ret")
        for value in lines:
            self.qmp.line(value)
            time.sleep(0.5)

    def desktop(self) -> None:
        mark = self.mark()
        self.qmp.tap("f4")
        self.wait("Desktop ist bereit.", 30, mark)
        time.sleep(0.5)

    def pkg(self, command: str, expected: str, timeout: float = 900) -> None:
        mark = self.mark()
        started = time.monotonic()
        self.qmp.line("pkg " + command)
        self.wait("PKG " + expected, timeout, mark)
        print(f"pkg {command}: {time.monotonic() - started:.0f} s", flush=True)

    def dhcp(self) -> None:
        # Getippte Zeilen koennen unter Last verloren gehen; ohne NET-Ergebnis erneut anstossen.
        for attempt in range(3):
            mark = self.mark()
            self.qmp.line("net dhcp")
            try:
                self.wait("NET DHCP IPv4", 90, mark)
                return
            except (RuntimeError, TimeoutError):
                self.shot("dhcp-failed")
                if attempt == 2:
                    raise

    def update_catalog(self) -> None:
        for attempt in range(3):
            try:
                self.pkg("update", "Katalog geladen", catalog_timeout(self.accel))
                return
            except RuntimeError as error:
                self.shot("update-failed")
                if not ("IPv4" in str(error) or "Paketquelle" in str(error)) or attempt == 2:
                    raise
                # Eine verlorene Eingabe von pkg source oder net dhcp nachholen.
                self.qmp.line(f"pkg source {self.source}")
                time.sleep(0.5)
                self.dhcp()

    def use_source(self) -> None:
        """Setzt die Paketquelle dieses Laufs; ein Snapshot kennt nur den Server der Vorbereitung."""
        self.shell(f"pkg source {self.source}")
        self.update_catalog()

    def setup(self, with_doom: bool) -> None:
        """Erster Start bis zum Desktop mit Konto, Netz, Katalog und auf Wunsch installiertem Doom."""
        self.wait("Desktop ist bereit", 180)
        self.log("Desktop bereit")
        self.connect()
        time.sleep(1)
        self.shot("boot")
        self.login(first=True)
        self.shell(f"pkg source {self.source}")
        self.dhcp()
        self.update_catalog()
        if with_doom:
            self.pkg("install doom", f"doom {self.doom_version} installiert.")
        self.desktop()

    def launch(self, name: str) -> None:
        self.qmp.tap("alt", "f1")
        time.sleep(0.5)
        for _ in range(self.search):
            self.qmp.tap("backspace", hold=0.02)
        self.qmp.text(name)
        self.search = len(name)
        time.sleep(0.5)
        self.qmp.tap("ret")

    def start_app(self, name: str) -> None:
        mark = self.mark()
        self.launch(name)
        try:
            self.wait(f"APP {name} erstes Bild", 180, mark)
        except TimeoutError:
            self.shot(f"{name}-timeout")
            raise
        # Kurz weiterlaufen lassen, damit das Bildschirmfoto mehr als das erste Bild zeigt.
        time.sleep(2)

    def quit_app(self, name: str, *keys: tuple[str, float]) -> None:
        """Beendet die App ueber ihre eigene Bedienung (Tasten mit Pause) und wartet auf ihre Ende-Marke."""
        mark = self.mark()
        for key, pause in keys:
            self.qmp.tap(key)
            time.sleep(pause)
        self.wait_finished(name, mark)

    def wait_finished(self, name: str, mark: int) -> None:
        """Wartet auf das Ende der App und das anschliessende Aufraeumen des Wasm-Workers (Speicherzeile)."""
        end = self.wait(f"APP {name} beendet", 60, mark)
        self.wait("WASM Speicher", 60, end)

    def free_memory(self, mark: int) -> list[int]:
        """Freier Speicher in KiB nach jedem Wasm-Lauf seit mark; zerteilte Zeilen fehlen in der Liste."""
        log = (self.work / "serial.log").read_text(encoding="utf-8", errors="replace")
        return [int(value) for value in re.findall(r"WASM Speicher frei=(\d+) KiB", log[mark:])]
