#!/usr/bin/env python3
"""Gasttest fuer #926: Dateioperationen duerfen die Desktop-Schleife nicht anhalten (Plan, Abschnitt 5, Gast).

Grenze fuer den Anteil "schleife" von frametimes (Abstand zweier Schleifenrunden, Desktop mit Terminal, Eingabe laeuft):
p95 <= 25 ms und Maximum <= 150 ms. Gelesen wird die serielle Zeile "FRAMETIMES Anteile ...", die `frametimes off` ausgibt.
Auf einem Stand ohne Auslagerung (master) steht die Schleife waehrend `cp` 12 s und der Lauf schlaegt an.

Schritte (jeder auf eigener Wegwerfplatte und eigener VM; --steps 1,3 waehlt aus, Standard alle):
  1 cp 64 MiB, waehrenddessen zweites Terminal mit echo und ls; gemessen wird genau dieses cp; Grenze.
  2 Dateimanager auf dem Ordner mit 500 Dateien, waehrenddessen Terminal; gleiche Grenze.
  3 Strg+C waehrend cp: keine kopie, keine .tmp, Terminal bedienbar.
  4 volle Platte: Kopien bis zum Fehler; Konto bleibt angemeldet, Terminal schreibt wieder, fertige Kopien bitgleich, keine .tmp.
  5 ohne Laufwerk (--nodisk-Ablauf): Terminal bedienbar, echo antwortet.
  6 disk unmount aus einem zweiten Terminal waehrend cp: StorageBusy, die Kopie wird vollstaendig.
  7 Abmelden in der Textshell waehrend cp in einem Fenster: cp endet, kein Ziel; neu anmelden.
  8 shutdown waehrend cp (hoechstens zwei Versuche): kein Ziel, keine .tmp.
Dass cp im entscheidenden Moment laeuft, belegen die Schreibzaehler von QEMU (query-blockstats); ohne diesen Beleg scheitert der Schritt.
Nach jedem Schritt mit Laufwerk: fsck.fat -n und Dateivergleich auf dem Host.
Ein Stand ohne Auslagerung (master vor #926) schlaegt an, weil Eingaben dort erst nach cp gelesen werden.
Platte: Wegwerfkopie (qcow2 unter .tools/desktop-storage-guest/<zufaellig>/); vorhandene Images werden nie beschrieben.
Nur QEMU (ZEHOS_QEMU_SMP=1 und 4, --accel kvm); VMware und echte Hardware sind damit nicht geprueft.
"""
import argparse
import hashlib
import importlib.util
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("desktop_guest", ROOT / "scripts/test-desktop-guest.py")
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
tools = base.tools

LIMIT_P95_MS = 25.0
LIMIT_MAX_MS = 150.0
BIG_MIB = 64
MIB = 1024 * 1024
MANY_FILES = 500
COPY_TIMEOUT = 180
MEASURED_COPIES = 4
RELOAD_SECONDS = 6
COPIES_UNTIL_FULL = 9  # Platte etwa 504 MiB
VISIBLE_FILES = 5
HOME = f"/data/home/{tools.TEST_USER}"
LOOP = re.compile(r"schleife=(\d+(?:\.\d)?)/(\d+(?:\.\d)?)/(\d+(?:\.\d)?) n=(\d+)")
STEPS = (1, 2, 3, 4, 5, 6, 7, 8)


def parse_loop(line: str) -> tuple[float, float, float, int]:
    """Median, p95, Maximum (ms) und Anzahl des Anteils "schleife" aus einer FRAMETIMES-Zeile."""
    found = LOOP.search(line)
    if not found:
        raise ValueError("kein Messwert fuer schleife in: " + line.strip())
    median, p95, maximum, count = found.groups()
    return float(median), float(p95), float(maximum), int(count)


def loop_problems(line: str) -> list[str]:
    """Verstoesse gegen die Grenze; leer, wenn sie gilt. Fehlende Messwerte sind ein Verstoss, kein Erfolg."""
    try:
        _, p95, maximum, count = parse_loop(line)
    except ValueError as error:
        return [str(error)]
    problems = []
    if count < 20:
        problems.append(f"nur {count} Schleifenrunden gemessen (Schleife stand?)")
    if p95 > LIMIT_P95_MS:
        problems.append(f"schleife p95 {p95} ms > {LIMIT_P95_MS} ms")
    if maximum > LIMIT_MAX_MS:
        problems.append(f"schleife max {maximum} ms > {LIMIT_MAX_MS} ms")
    return problems


def last_frametimes(serial: str, start: int = 0) -> str | None:
    """Letzte FRAMETIMES-Zeile ab start; sie kann von anderen Ausgaben zerteilt sein, daher ohne Zeilenanfang."""
    lines = [line[line.index("FRAMETIMES"):] for line in serial[start:].splitlines() if "FRAMETIMES" in line]
    return lines[-1] if lines else None


def seed(directory: Path, many: bool = True, filler_mib: int = 0) -> bytes:
    """Legt die grosse Datei (Zufall) und den Ordner mit 500 Dateien an; liefert den SHA-256 der grossen Datei."""
    digest = hashlib.sha256()
    with (directory / "gross").open("wb") as out:
        for _ in range(BIG_MIB):
            chunk = os.urandom(1024 * 1024)
            digest.update(chunk)
            out.write(chunk)
    if many:
        (directory / "viele").mkdir()
        for index in range(MANY_FILES):
            (directory / "viele" / f"d{index:03d}.txt").write_text(f"Datei {index}\n")
    if filler_mib:
        with (directory / "fuell").open("wb") as out:
            out.truncate(filler_mib * 1024 * 1024)
    return digest.digest()


def disk_files(disk: Path, folder: str = "") -> str:
    """Inhalt eines Ordners der Platte (mdir ueber fetch-data-disk-file.py); die Platte wird nur gelesen."""
    result = subprocess.run([sys.executable, str(ROOT / "scripts/fetch-data-disk-file.py"), str(disk), "", "/dev/null",
                             "--list", folder], capture_output=True, text=True)
    if result.returncode != 0:
        raise AssertionError("Platte nicht lesbar: " + result.stderr.strip())
    return result.stdout


def disk_bytes(disk: Path, name: str) -> bytes | None:
    with tempfile.TemporaryDirectory(prefix="storage-guest-") as tmp:
        target = Path(tmp) / "datei"
        code = subprocess.run([sys.executable, str(ROOT / "scripts/fetch-data-disk-file.py"), str(disk), name, str(target)],
                              capture_output=True).returncode
        return target.read_bytes() if code == 0 else None


def free_bytes(listing: str) -> int:
    """Freier Platz aus der letzten Zeile von mdir ("  58 720 256 bytes free")."""
    found = re.search(r"([\d ]+) bytes free", listing)
    if not found:
        raise AssertionError("mdir nennt keinen freien Platz:\n" + listing)
    return int(found.group(1).replace(" ", ""))


def listed(listing: str, name: str) -> bool:
    """Steht name in der Ausgabe von mdir? Der Gast legt kleine Buchstaben als langen Namen am Zeilenende ab ("K1~1  ...  k1")."""
    return re.search(rf"^{re.escape(name)}\s|\s{re.escape(name)}\s*$", listing, re.IGNORECASE | re.MULTILINE) is not None


def copy_problem(written: int, copies: int = 1) -> str | None:
    """Grund, warum copies aufeinanderfolgende cp der grossen Datei nach so vielen geschriebenen Bytes nicht nachweislich laeuft; sonst None."""
    if written < MIB:
        return "cp laeuft nicht (abgelehnt oder nicht getippt?)"
    if written >= copies * BIG_MIB * MIB:
        return "cp kann schon fertig sein"
    return None


def fsck(disk: Path) -> None:
    """fsck.fat -n auf der Partition einer Raw-Kopie der Platte (nur lesen)."""
    if shutil.which("fsck.fat") is None:
        raise AssertionError("fsck.fat fehlt")
    fetch = importlib.util.spec_from_file_location("fetch_disk", ROOT / "scripts/fetch-data-disk-file.py")
    module = importlib.util.module_from_spec(fetch)
    fetch.loader.exec_module(module)
    with tempfile.TemporaryDirectory(prefix="storage-fsck-") as tmp:
        raw, part = Path(tmp) / "disk.raw", Path(tmp) / "part.img"
        tool, environment = tools.qemu_img()
        subprocess.run([*tool, "convert", "-f", "qcow2", "-O", "raw", str(disk), str(raw)], check=True, env=environment)
        offset = module.partition_offset(raw)
        with raw.open("rb") as source, part.open("wb") as target:
            source.seek(offset)
            shutil.copyfileobj(source, target)
        result = subprocess.run(["fsck.fat", "-n", str(part)], capture_output=True, text=True)
    if result.returncode != 0:
        raise AssertionError("fsck.fat -n meldet Fehler:\n" + result.stdout + result.stderr)


class StorageRun(base.Run):
    written = 0

    def terminal(self, name: str) -> bytes:
        """Oeffnet ein Terminal (Alt+F1) und wartet, bis die Titelleiste des vorigen Bildes anders ist."""
        before = self.screen("vor-" + name, keep=False)
        self.guest.launch("Terminal")
        return self.changed(name, before)

    def start(self) -> None:
        """Boot, Ersteinrichtung, erstes Terminal, Rechte auf grosse Datei und Ordner (nur Administratoren duerfen)."""
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.guest.login(first=True)
        self.park_pointer()
        # Die Einfuehrung (D9) oeffnet sich nach der ersten Anmeldung; Tab, Tab, Enter ist "Schliessen". Das erste Terminal liegt danach bei 112/112.
        intro = self.settle("einfuehrung")
        self.guest.qmp.tap("tab")
        self.guest.qmp.tap("tab")
        self.guest.qmp.tap("ret")
        self.changed("arbeitsflaeche", intro)
        self.terminal("terminal1")
        # Nicht zugeordnete Eintraege zeigt die Liste nicht an; zugeordnet sind sie wie normale Dateien (Plan 5).
        for path in ("/data/gross", "/data/viele"):
            self.guest.qmp.line(f"security adopt {path} {tools.TEST_USER}")
            time.sleep(1)

    def type(self, line: str, pause: float = 0.5) -> None:
        self.guest.qmp.line(line)
        time.sleep(pause)

    def disk_counter(self, key: str) -> int:
        """Zaehler der Datenplatte aus QEMU: wr_bytes, rd_operations."""
        for entry in self.guest.qmp.command("query-blockstats")["return"]:
            if entry.get("device") == "appdisk":
                return entry["stats"][key]
        raise AssertionError("query-blockstats kennt die Datenplatte nicht")

    def wait_idle(self, key: str, seconds: float = 2) -> None:
        """Wartet, bis der Zaehler seconds lang steht."""
        deadline = time.monotonic() + COPY_TIMEOUT
        last, since = self.disk_counter(key), time.monotonic()
        while time.monotonic() - since < seconds:
            if time.monotonic() > deadline:
                raise AssertionError(f"Die Platte kommt nicht zur Ruhe ({key})")
            time.sleep(0.1)
            if (current := self.disk_counter(key)) != last:
                last, since = current, time.monotonic()

    def start_copy(self, name: str) -> int:
        """Tippt cp und wartet, bis es nachweislich schreibt; liefert den Zaehlerstand davor."""
        before = self.disk_counter("wr_bytes")
        self.type(f"cp /data/gross {name}", 0)
        deadline = time.monotonic() + 30
        while self.disk_counter("wr_bytes") - before < MIB and time.monotonic() < deadline:
            time.sleep(0.05)
        self.require_copying(before, "Start")
        return before

    def require_copying(self, before: int, moment: str, copies: int = 1) -> None:
        problem = copy_problem(self.disk_counter("wr_bytes") - before, copies)
        if problem:
            raise AssertionError(f"{moment}: {problem}; der Schritt belegt nichts")

    def require_stopped(self, before: int) -> None:
        """Nach einem Abbruch muss das Schreiben enden, bevor die ganze Datei geschrieben ist."""
        self.wait_idle("wr_bytes")
        written = self.disk_counter("wr_bytes") - before
        self.guest.log(f"cp endete nach {written // MIB} MiB")
        if written >= BIG_MIB * MIB:
            raise AssertionError("cp lief trotz Abbruch bis zum Ende")

    def line_while_copying(self, text: str, before: int, copies: int = 1) -> None:
        """Tippt eine Zeile; belegt unmittelbar vor der Eingabetaste, dass cp noch laeuft."""
        self.guest.qmp.text(text)
        self.require_copying(before, text, copies)
        self.guest.qmp.tap("ret")

    def click(self, x: int, y: int) -> None:
        self.guest.qmp.click(x, y, *self.guest.size)

    def wait_frametimes(self, mark: int, during=lambda: time.sleep(1), timeout: float = COPY_TIMEOUT) -> str:
        """Wartet auf die serielle Zusammenfassung von `frametimes off`; during laeuft, solange sie fehlt."""
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            line = last_frametimes(self.serial(), mark)
            if line and LOOP.search(line):
                self.guest.log(line)
                return line
            during()
        raise AssertionError("Keine FRAMETIMES-Zeile im seriellen Protokoll (frametimes off blieb unbeantwortet)")

    def require_limit(self, line: str) -> None:
        problems = loop_problems(line)
        if problems:
            raise AssertionError("Grenze fuer die Desktop-Schleife verletzt: " + "; ".join(problems))

    def to_textshell(self) -> None:
        """F4 statt Esc: Esc braeche im Terminal einen laufenden Dateibefehl ab."""
        mark = self.guest.mark()
        self.guest.qmp.tap("f4")
        self.guest.wait("Textshell aktiv.", 120, mark)
        self.guest.qmp.tap("ret")

    def shutdown(self, copying: int | None = None) -> None:
        """shutdown ueber die Textshell, hoechstens zwei Versuche; mit copying muss cp beim ersten noch laufen."""
        self.to_textshell()
        for attempt in range(2):
            try:
                if copying is not None and attempt == 0:
                    self.line_while_copying("shutdown", copying)
                else:
                    self.guest.qmp.line("shutdown")
            except ConnectionError:
                pass
            try:
                self.powered_off()
                return
            except AssertionError:
                if attempt == 1:
                    raise

    def step1(self) -> None:
        self.start()
        # Kurznamen und das zweite Terminal stehen vorher: Tippen kostet rund 75 ms je Taste, auf schnellen Hosts waeren die
        # Kopien sonst fertig, bevor im zweiten Terminal etwas ankommt.
        for name, command in (("an", "frametimes on"), ("aus", "frametimes off"),
                              *((f"k{index}", f"cp /data/gross kopie{index}") for index in range(1, MEASURED_COPIES + 1))):
            self.type(f"alias {name}={command}", 0.3)
        self.terminal("terminal2")
        self.click(240, 132)
        # Die Zeilen warten hinter einem ersten cp im Vorauspuffer: So misst frametimes nur die folgenden, ohne Leerlauf vom Tippen.
        before = self.start_copy("vorlauf")
        mark = self.guest.mark()
        self.line_while_copying("an", before)
        for index in range(1, MEASURED_COPIES + 1):
            self.type(f"k{index}", 0)
        total = 1 + MEASURED_COPIES
        self.line_while_copying("aus", before, total)
        self.click(1140, 732)  # wie Schritt 6: sichtbarer Rand des zweiten Terminals
        rounds = measured = 0

        def load() -> None:
            nonlocal rounds, measured
            self.type("echo zweites" if rounds % 2 == 0 else "ls /data/viele", 0.2)
            rounds += 1
            measured += copy_problem(self.disk_counter("wr_bytes") - before, total) is None

        line = self.wait_frametimes(mark, load)
        written = self.disk_counter("wr_bytes") - before
        self.guest.log(f"{total} x {BIG_MIB} MiB kopiert, {measured} Zeilen im zweiten Terminal waehrend der Messung")
        self.screen("nach-cp")
        if written < total * BIG_MIB * MIB:
            raise AssertionError(f"Nur {written // MIB} MiB geschrieben: Die Messung endete nicht nach cp")
        if measured < 2:
            raise AssertionError("Waehrend der Messung wurde im zweiten Terminal kaum getippt; sie belegt nichts")
        self.require_limit(line)
        self.shutdown()

    def step2(self) -> None:
        self.start()
        # Nur zugeordnete Eintraege erscheinen in der Liste; die uebrigen prueft der Dateimanager trotzdem einzeln.
        for index in range(VISIBLE_FILES):
            self.type(f"security adopt /data/viele/d{index:03d}.txt {tools.TEST_USER}", 1)
        before = self.screen("vor-dateien", keep=False)
        self.guest.launch("Dateien")
        self.changed("dateien", before)
        # Fenster mittig, 1100 x 700 (Desktop.OpenFiles); Titelleiste 40 px. Rechts ragt es ueber das Terminal hinaus, links umgekehrt.
        width, height = self.guest.size
        left, top = (width - 1100) // 2, (height - base.BAR_HEIGHT - 700) // 2
        self.click(left + 500, top + 68)  # Pfadfeld
        self.guest.qmp.tap("ctrl", "a")
        self.guest.qmp.text("/data/viele")
        self.click(240, 132)  # Titelleiste des Terminals
        mark = self.guest.mark()
        self.type("frametimes on")
        self.click(left + 900, top + 20)
        self.guest.qmp.tap("ret")
        # Ein Laden dauert unter einer Sekunde; F5 haengt weitere an (waehrend des Ladens wirkungslos), damit die Messung nicht Leerlauf ist.
        slices = active = 0
        reads, started = self.disk_counter("rd_operations"), time.monotonic()
        while time.monotonic() - started < RELOAD_SECONDS:
            for _ in range(5):
                self.guest.qmp.tap("f5")
            current = self.disk_counter("rd_operations")
            slices, active, reads = slices + 1, active + (current != reads), current
        self.click(240, 132)
        self.type("echo laden")
        self.screen("terminal-nach-laden")
        self.type("frametimes off")
        line = self.wait_frametimes(mark)
        self.guest.log(f"Ordner gelesen in {active} von {slices} Abschnitten")
        if active < slices * 0.8:
            raise AssertionError(f"Nur in {active} von {slices} Abschnitten wurde gelesen; die Messung belegt nichts")
        # Beleg, dass der Ordner wirklich offen ist: "Ordner neu" ist erst nach dem Laden bedienbar und legt im angezeigten Ort an.
        self.click(left + 900, top + 20)
        self.click(left + 550, top + 120)
        self.type("beleg", 3)
        self.screen("ordner-geladen")
        self.require_limit(line)
        self.shutdown()

    def step3(self) -> None:
        self.start()
        before = self.start_copy("kopie")
        self.guest.qmp.tap("ctrl", "c")
        self.require_stopped(before)
        self.type(f"echo beleg > {HOME}/beleg", 3)
        self.screen("nach-strg-c")
        self.shutdown()

    def step4(self) -> None:
        self.start()
        mark = self.guest.mark()
        before = self.start_copy("k1")
        self.type("frametimes on", 0)
        for index in range(2, COPIES_UNTIL_FULL + 1):
            self.type(f"cp /data/gross {HOME}/k{index}", 0)
        self.type("frametimes off", 0)
        self.wait_frametimes(mark, timeout=COPY_TIMEOUT * 2)
        self.written = self.disk_counter("wr_bytes") - before
        self.screen("voll")
        if tools.find_marker(self.serial(), "Benutzer abgemeldet.", mark) >= 0:
            raise AssertionError("Die volle Platte hat das Konto abgemeldet")
        self.type(f"echo beleg > {HOME}/beleg", 3)
        self.screen("nach-voll")
        self.shutdown()

    def step5(self) -> None:
        # Terminal bedienbar ohne Laufwerk: Ablauf wie nodisk_flow (Textshell nach Esc, echo antwortet).
        self.nodisk_flow()

    def step6(self) -> None:
        self.start()
        # Beide Terminals und der Text stehen vorher, damit waehrend cp nur Wechsel und Eingabetaste bleiben.
        self.terminal("terminal2")
        self.guest.qmp.text("disk unmount")
        self.click(240, 132)
        before = self.start_copy("kopie")
        self.click(1140, 732)  # Das erste Terminal verdeckt das zweite bis auf den unteren und rechten Rand.
        mark = self.guest.mark()
        self.line_while_copying("", before)
        self.guest.wait("Befehl: disk unmount", 30, mark)
        self.require_copying(before, "Antwort auf disk unmount")
        if tools.find_marker(self.serial(), "Laufwerksaenderung abgeschlossen.", mark) >= 0:
            raise AssertionError("disk unmount haengte das Laufwerk waehrend cp aus")
        self.guest.wait("cause='StorageBusy'", 5, mark)
        self.screen("unmount-abgelehnt")
        self.wait_idle("wr_bytes")
        self.shutdown()

    def step7(self) -> None:
        self.start()
        before = self.start_copy("kopie")
        self.to_textshell()
        mark = self.guest.mark()
        self.line_while_copying("logout", before)
        self.guest.wait("Benutzer abgemeldet.", 120, mark)
        self.require_stopped(before)
        self.guest.login(first=False, timeout=self.relogin_timeout, textshell=True)
        self.guest.desktop()
        self.screen("wieder-angemeldet")
        self.shutdown()

    def step8(self) -> None:
        self.start()
        self.shutdown(copying=self.start_copy("kopie"))


def check_disk(disk: Path, step: int, digest: bytes, written: int = 0) -> None:
    """Prueft die Platte auf dem Host, nachdem der Gast ausgeschaltet ist; written: in Schritt 4 geschriebene Bytes."""
    fsck(disk)
    folder = f"home/{tools.TEST_USER}"
    home = disk_files(disk, folder)

    def require_copy(name: str) -> None:
        data = disk_bytes(disk, name)
        if data is None or hashlib.sha256(data).digest() != digest:
            raise AssertionError(f"{name} fehlt oder ist nicht bitgleich zur Quelle:\n" + home)

    require_copy("gross")
    for name in {1: ("vorlauf", *(f"kopie{index}" for index in range(1, MEASURED_COPIES + 1))), 6: ("kopie",)}.get(step, ()):
        require_copy(f"{folder}/{name}")
    # Temporaer- und Sicherungsdateien heissen .zehos-<guid>.tmp/.bak; zehos-desktop.conf (ohne Punkt) gehoert dem Konto.
    if re.search(r"\.tmp|\.zehos-" + (r"|kopie" if step in (3, 7, 8) else ""), home, re.IGNORECASE):
        raise AssertionError("Nach dem Lauf liegen ein abgebrochenes Ziel oder .tmp auf der Platte:\n" + home)
    if step == 2 and not listed(listing := disk_files(disk, "viele"), "beleg"):
        raise AssertionError("Der Dateimanager hatte /data/viele nicht geladen (Ordner beleg fehlt):\n" + listing[-300:])
    if step in (3, 4) and disk_bytes(disk, folder + "/beleg") != b"beleg\n":
        raise AssertionError("Das Terminal schrieb danach keine Datei mehr:\n" + home)
    if step == 4:
        copies = [f"k{index}" for index in range(1, COPIES_UNTIL_FULL + 1) if listed(home, f"k{index}")]
        for name in copies:
            require_copy(f"{folder}/{name}")
        free = free_bytes(home)
        # Voll war die Platte nur, wenn das erste gescheiterte cp auch den danach wieder freien Rest beschrieben hat.
        if not copies or free >= BIG_MIB * MIB or written < len(copies) * BIG_MIB * MIB + free - MIB:
            raise AssertionError(f"Die Platte war nie voll: {len(copies)} Kopien, {free // MIB} MiB frei, {written // MIB} MiB geschrieben")


def run_step(step: int, iso: Path, accel: str, boot_timeout: float) -> None:
    work = ROOT / ".tools/desktop-storage-guest" / f"s{step}-{uuid.uuid4().hex[:8]}"
    (work / "seed").mkdir(parents=True)
    disk = work / "data.qcow2"
    digest = seed(work / "seed", many=step in (1, 2))
    tools.create_disk(work / "seed", disk)
    shutil.rmtree(work / "seed")
    machine = tools.MACHINE
    if step == 5:
        tools.MACHINE = base.without_appdisk(machine)
    try:
        current = StorageRun(work, lambda port: tools.start_qemu(iso, disk, work, port, accel, None), boot_timeout,
                             base.relogin_timeout(accel))
        try:
            getattr(current, f"step{step}")()
            errors = base.unexpected_errors(current.serial(), step == 5)
            if errors:
                raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        except BaseException:
            current.failed()
            raise
        finally:
            current.stop()
        if step != 5:
            check_disk(disk, step, digest, current.written)
        print(f"Schritt {step}: bestanden", flush=True)
    finally:
        tools.MACHINE = machine
        disk.unlink(missing_ok=True)
        print(f"Bilder und Log: {work}", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm", "whpx"], default="kvm")
    parser.add_argument("--steps", default=",".join(map(str, STEPS)), help="Schritte, Standard alle (1-8)")
    parser.add_argument("--boot-timeout", type=float, default=300)
    args = parser.parse_args()
    if not args.iso.resolve().is_file():
        parser.error(f"ISO nicht gefunden: {args.iso}")
    steps = [int(value) for value in args.steps.split(",")]
    if any(step not in STEPS for step in steps):
        parser.error("Schritte 1 bis 8")
    failed = []
    for step in steps:
        try:
            run_step(step, args.iso.resolve(), args.accel, args.boot_timeout)
        except (AssertionError, OSError, RuntimeError) as error:  # OSError: auch Zeitablauf und beendete QMP-Verbindung
            print(f"FEHLSCHLAG Schritt {step}: {error}", flush=True)
            failed.append(step)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
