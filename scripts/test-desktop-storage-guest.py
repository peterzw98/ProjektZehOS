#!/usr/bin/env python3
"""Gasttest fuer #926: Dateioperationen duerfen die Desktop-Schleife nicht anhalten (Plan, Abschnitt 5, Gast).

Grenze fuer den Anteil "schleife" von frametimes (Abstand zweier Schleifenrunden, Desktop mit Terminal, Eingabe laeuft):
p95 <= 25 ms und Maximum <= 150 ms. Gelesen wird die serielle Zeile "FRAMETIMES Anteile ...", die `frametimes off` ausgibt.
Auf einem Stand ohne Auslagerung (master) steht die Schleife waehrend `cp` 12 s und der Lauf schlaegt an.

Schritte (jeder auf eigener Wegwerfplatte und eigener VM; --steps 1,3 waehlt aus, Standard alle):
  1 fuenfmal cp 64 MiB, waehrenddessen im anderen Terminal echo und ls; gemessen wird genau bis zum Ende des letzten cp; Grenze.
  2 Dateimanager auf dem Ordner mit 500 Dateien, waehrenddessen Terminal; gleiche Grenze.
  3 Strg+C waehrend cp: keine kopie, keine .tmp.
  4 volle Platte: Kopien bis zum Fehler, danach echo; Original und fertige Kopien unveraendert, keine .tmp.
  5 ohne Laufwerk (--nodisk-Ablauf): Terminal bedienbar, echo antwortet.
  6 disk unmount aus einem zweiten Terminal waehrend cp wird abgelehnt (die Kopie ist danach vollstaendig); dann shutdown waehrend
    eines weiteren cp (hoechstens zwei Versuche): kein zweites Ziel, keine .tmp.
  7 Abmelden in der Textshell waehrend cp in einem Fenster, neu anmelden, kein Ziel.
Nach jedem Schritt mit Laufwerk ausser 2: fsck.fat -n und SHA-256 auf dem Host.
Ein Stand ohne Auslagerung (master vor #926) schlaegt bei 1, 2, 3, 6 und 7 an.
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
MANY_FILES = 500
COPY_TIMEOUT = 180
COPIES = tuple(f"kopie{index}" for index in range(1, 6))  # eine dauert nur 3-5 s; fuenf passen auf die Platte
COPIES_UNTIL_FULL = 9  # Platte etwa 504 MiB
LIST_SECONDS = 20
VISIBLE_FILES = 5
HOME = f"/data/home/{tools.TEST_USER}"
LOOP = re.compile(r"schleife=(\d+(?:\.\d)?)/(\d+(?:\.\d)?)/(\d+(?:\.\d)?) n=(\d+)")
STEPS = (1, 2, 3, 4, 5, 6, 7)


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


def disk_sha256(disk: Path, name: str) -> str | None:
    with tempfile.TemporaryDirectory(prefix="storage-guest-") as tmp:
        target = Path(tmp) / "datei"
        code = subprocess.run([sys.executable, str(ROOT / "scripts/fetch-data-disk-file.py"), str(disk), name, str(target)],
                              capture_output=True).returncode
        return hashlib.sha256(target.read_bytes()).hexdigest() if code == 0 else None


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
        self.settle("arbeitsflaeche")
        self.terminal("terminal1")
        # Nicht zugeordnete Eintraege zeigt die Liste nicht an; zugeordnet sind sie wie normale Dateien (Plan 5).
        for path in ("/data/gross", "/data/viele"):
            self.guest.qmp.line(f"security adopt {path} {tools.TEST_USER}")
            time.sleep(1)

    def type(self, line: str, pause: float = 0.5) -> None:
        self.guest.qmp.line(line)
        time.sleep(pause)

    def wait_frametimes(self, mark: int, during=lambda: time.sleep(1)) -> str:
        """Wartet auf die serielle Zusammenfassung von `frametimes off`; during laeuft, solange sie fehlt."""
        deadline = time.monotonic() + COPY_TIMEOUT
        while time.monotonic() < deadline:
            line = last_frametimes(self.serial(), mark)
            if line and "schleife=" in line:
                self.guest.log(line)
                return line
            during()
        raise AssertionError("Keine FRAMETIMES-Zeile im seriellen Protokoll (frametimes off blieb unbeantwortet)")

    def start_copies(self, *names: str) -> tuple[int, float]:
        """Tippt cp und gleich dahinter `frametimes off`: Die vorausgetippte Zeile laeuft erst nach dem letzten cp und meldet dessen Ende."""
        self.type("frametimes on")
        mark, started = self.guest.mark(), 0.0
        for name in names:
            self.type(f"cp /data/gross {name}", 0.1)  # relativ zum Home: kurz tippen, damit cp danach noch laeuft
            started = started or time.monotonic()
        self.type("frametimes off", 0.1)
        return mark, started

    def copy_beside_terminal(self) -> tuple[int, float]:
        """Kopiert im zweiten Terminal und holt gleich das erste nach vorn (Alt+Tab), solange cp laeuft."""
        self.terminal("terminal2")
        copies = self.start_copies(*COPIES)
        self.guest.qmp.tap("alt", "tab")
        time.sleep(0.3)
        return copies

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

    def shutdown(self) -> None:
        """shutdown im Desktop ueber die Textshell; bei laufender Operation ein zweiter Versuch (Plan, Schritt 6)."""
        self.to_textshell()
        for attempt in range(2):
            try:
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
        mark, started = self.copy_beside_terminal()
        rounds = 0

        def load() -> None:
            nonlocal rounds
            self.type("echo anderes" if rounds % 2 == 0 else "ls /data/viele", 0.2)
            rounds += 1

        line = self.wait_frametimes(mark, load)
        self.guest.log(f"{len(COPIES)} x cp {BIG_MIB} MiB: {time.monotonic() - started:.1f} s, {rounds} Zeilen im anderen Terminal")
        self.screen("nach-cp")
        if rounds < 2:
            raise AssertionError("cp endete, bevor im anderen Terminal getippt wurde; die Messung belegt nichts")
        self.require_limit(line)
        self.shutdown()

    def step2(self) -> None:
        self.start()
        # Nur zugeordnete Eintraege erscheinen in der Liste; die uebrigen prueft der Dateimanager trotzdem einzeln.
        for index in range(VISIBLE_FILES):
            self.type(f"security adopt /data/viele/d{index:03d}.txt {tools.TEST_USER}", 1)
        self.type("frametimes on")
        mark = self.guest.mark()
        self.guest.launch("Dateien")
        time.sleep(1)
        # Pfadfeld des mittig geoeffneten Fensters (1100 x 700, Desktop.OpenFiles).
        width, height = self.guest.size
        self.guest.qmp.click((width - 1100) // 2 + 500, (height - 56 - 700) // 2 + 68, width, height)
        self.guest.qmp.tap("ctrl", "a")
        self.guest.qmp.line("/data/viele")
        self.screen("laden")
        self.guest.launch("Terminal")
        time.sleep(1)
        self.type("echo waehrend-des-ladens")
        self.screen("terminal-waehrend-laden")
        time.sleep(LIST_SECONDS)
        self.type("frametimes off")
        self.require_limit(self.wait_frametimes(mark))
        self.shutdown()

    def step3(self) -> None:
        self.start()
        self.type(f"cp /data/gross {HOME}/kopie", 3)
        self.guest.qmp.tap("ctrl", "c")
        self.type("echo nach-abbruch", 5)
        self.screen("nach-strg-c")
        self.shutdown()

    def step4(self) -> None:
        self.start()
        # Kopien bis zum Fehler; danach muss die Eingabe antworten.
        mark, _ = self.start_copies(*(f"k{index}" for index in range(1, COPIES_UNTIL_FULL + 1)))
        self.wait_frametimes(mark)
        before = self.screen("voll-vorher")
        self.type("echo nach-voll", 3)
        self.changed("voll-nachher", before, 30)
        self.shutdown()

    def step5(self) -> None:
        # Terminal bedienbar ohne Laufwerk: Ablauf wie nodisk_flow (Textshell nach Esc, echo antwortet).
        self.nodisk_flow()

    def step6(self) -> None:
        self.start()
        mark, _ = self.copy_beside_terminal()
        self.type("disk unmount")
        if last_frametimes(self.serial(), mark):
            raise AssertionError("cp endete vor disk unmount; der Schritt belegt nichts")
        self.screen("unmount-waehrend-cp")
        self.wait_frametimes(mark)
        self.type(f"cp /data/gross {HOME}/zweite", 1)
        self.shutdown()

    def step7(self) -> None:
        self.start()
        self.type(f"cp /data/gross {HOME}/kopie", 2)
        self.to_textshell()
        mark = self.guest.mark()
        self.type("logout")
        self.guest.wait("Benutzer abgemeldet.", 120, mark)
        self.guest.login(first=False, timeout=self.relogin_timeout)
        self.guest.desktop()
        self.screen("wieder-angemeldet")
        self.shutdown()


def check_disk(disk: Path, step: int, digest: bytes) -> None:
    """Schritt 8: Platte vom Host pruefen, nachdem der Gast ausgeschaltet ist."""
    fsck(disk)
    if disk_sha256(disk, "gross") != digest.hex():
        raise AssertionError("Die Datei 'gross' ist nach dem Lauf veraendert oder fehlt")
    folder = f"home/{tools.TEST_USER}"
    home = disk_files(disk, folder)
    if step in (1, 6):
        for name in COPIES:
            if disk_sha256(disk, f"{folder}/{name}") != digest.hex():
                raise AssertionError(f"{name} fehlt oder ist nicht bitgleich zur Quelle:\n" + home)
    if re.search(r"\.tmp|zehos-" + (r"|kopie" if step in (3, 7) else r"|zweite" if step == 6 else ""), home, re.IGNORECASE):
        raise AssertionError("Nach dem Lauf liegen ein abgebrochenes Ziel oder .tmp auf der Platte:\n" + home)
    if step == 4:
        copies = [f"k{index}" for index in range(1, COPIES_UNTIL_FULL + 1) if re.search(rf"\sk{index}\s*$", home, re.MULTILINE)]
        if not 0 < len(copies) < COPIES_UNTIL_FULL:
            raise AssertionError(f"{len(copies)} Kopien: Die Platte wurde nicht voll oder keine Kopie gelang\n" + home)
        for name in copies:
            if disk_sha256(disk, f"{folder}/{name}") != digest.hex():
                raise AssertionError(f"{name} ist nicht bitgleich zur Quelle")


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
        if step in (1, 3, 4, 6, 7):
            check_disk(disk, step, digest)
        print(f"Schritt {step}: bestanden", flush=True)
    finally:
        tools.MACHINE = machine
        disk.unlink(missing_ok=True)
        print(f"Bilder und Log: {work}", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm", "whpx"], default="kvm")
    parser.add_argument("--steps", default=",".join(map(str, STEPS)), help="Schritte, Standard alle (1-7)")
    parser.add_argument("--boot-timeout", type=float, default=300)
    args = parser.parse_args()
    if not args.iso.resolve().is_file():
        parser.error(f"ISO nicht gefunden: {args.iso}")
    steps = [int(value) for value in args.steps.split(",")]
    if any(step not in STEPS for step in steps):
        parser.error("Schritte 1 bis 7")
    failed = []
    for step in steps:
        try:
            run_step(step, args.iso.resolve(), args.accel, args.boot_timeout)
        except (AssertionError, TimeoutError, RuntimeError) as error:
            print(f"FEHLSCHLAG Schritt {step}: {error}", flush=True)
            failed.append(step)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
