#!/usr/bin/env python3
"""Gasttest fuer Boot, Anmeldung, Desktop und Textshell eines ZehOS-ISOs unter QEMU; bedient wird per QMP.

Normales ISO: Boot bis "Desktop ist bereit", Ersteinrichtung des Kontos auf einer leeren Wegwerfplatte, Terminal
oeffnen, tippen und ueber X schliessen, Dateien und Einstellungen oeffnen, Textshell mit Ab- und Anmeldung, zurueck
zum Desktop (F4), shutdown ueber die Textshell. Danach darf das serielle Protokoll keine Error-Zeile enthalten.
Mit --recovery: Boot bis "Textshell ist bereit.", kein Desktop, shutdown; uname wird nur fotografiert, nicht geprueft.
Mit --power (Recovery-ISO): Linux-Fassung von test-power-commands.ps1 ohne GDB. reboot muss den Gast in derselben VM
erneut bis "Textshell ist bereit." starten (QEMU laeuft weiter, query-status running), danach endet QEMU nach shutdown
mit Exitcode 0.
Mit --ps2 (normales ISO): Zeiger per USB-Tablet (absolut) setzen, dann relative QMP-Bewegung, die QEMU an die PS/2-Maus
gibt (das Tablet nimmt nur absolute Ereignisse); der Ausschnitt um den Zeiger muss sich aendern und nach dem Zuruecksetzen
per Tablet wieder gleichen. Danach 50 Paare Tablet/PS/2 abwechselnd; geprueft wird nur, dass der Gast danach weiter
reagiert, keine Reihenfolge der Pakete.

Mit --nodisk (normales ISO): Boot ohne Datenplatte (Fehlstart ohne Laufwerk, Roadmap 13.4). Der Desktop muss starten und
das gesperrte Anmeldefenster zeigen (Foto "gesperrt" zur Sichtpruefung: "/data nicht eingebunden" vollstaendig lesbar), Esc
fuehrt in die bedienbare Textshell, shutdown beendet QEMU mit Exitcode 0; erlaubt ist nur die Fehlzeile "Keine Datenplatte".

Geprueft wird ueber serielle Marken und Ausschnitte der Bildschirmfotos (ohne Leiste mit Uhr); der Fensterinhalt
selbst ist Sache der Hosttests. Jeder Schritt hat eine Zeitgrenze; bei einem Fehlschlag bleiben Bildschirmfoto,
serial.log und stderr.log unter .tools/desktop-guest/<zufaellig>/ liegen. Nur QEMU; VMware ist damit nicht geprueft.
"""
import argparse
import importlib.util
from pathlib import Path
import re
import socket
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("package_guest", ROOT / "scripts/test-wasm-doom-desktop.py")
tools = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tools)

# Aus ProjektZeh/Graphics/Desktop.cs (BarHeight, OpenTerminal) und Window.cs (Schliessen-Feld 38 px am rechten Rand).
BAR_HEIGHT = 56
# Zweite Anmeldung (Kennwortpruefung in der Textshell nach logout) unter TCG: auf dem SMP-Stand mit 1 CPU dauert sie
# 310-345 s gegen 140-155 s auf master (Block #602); 300 s reichen dort nicht. Unter KVM bleibt die alte Grenze.
RELOGIN_TIMEOUT_TCG = 600
RELOGIN_TIMEOUT = 300


def relogin_timeout(accel: str) -> float:
    """Zeitgrenze der zweiten Anmeldung fuer den Beschleuniger."""
    return RELOGIN_TIMEOUT_TCG if accel == "tcg" else RELOGIN_TIMEOUT


# Format von SystemLogEntry.ToString(): "[<n> ms] <Level> <Komponente>: <Text>". Nicht am Zeilenanfang verankert:
# Debugausgaben anderer Threads koennen den Zeilenanfang ueberschreiben, eine Fehlerzeile darf dadurch nicht verschwinden.
ERROR_LINE = re.compile(r"\[\d+ ms\] Error [^:\n]+: ")


def region(ppm: bytes, box: tuple[int, int, int, int]) -> bytes:
    """Ausschnitt (links, oben, rechts, unten; rechts/unten exklusiv) aus einem P6-Bild mit 8 Bit je Kanal."""
    magic, size, maximum, pixels = ppm.split(b"\n", 3)
    if magic != b"P6" or maximum != b"255":
        raise ValueError("Nur P6 mit Maximalwert 255")
    width, height = map(int, size.split())
    left, top, right, bottom = box
    if not (0 <= left < right <= width and 0 <= top < bottom <= height):
        raise ValueError(f"Ausschnitt {box} liegt nicht in {width}x{height}")
    return b"".join(pixels[(row * width + left) * 3:(row * width + right) * 3] for row in range(top, bottom))


# Erwartet im Recovery-Lauf, der absichtlich ohne Datenplatte startet (DataDiskSelector, Kernel protokolliert es als Error).
WITHOUT_DISK = "Error Storage: Failure: cause='DeviceNotFound' message='Keine Datenplatte gefunden.'"


def unexpected_errors(serial: str, recovery: bool) -> list[str]:
    """Error-Zeilen ohne die im jeweiligen Lauf erwartete."""
    return [line for line in error_lines(serial) if not (recovery and WITHOUT_DISK in line)]


def error_lines(serial: str) -> list[str]:
    """Zeilen des seriellen Protokolls mit einem Eintrag der Stufe Error."""
    return [line for line in serial.splitlines() if ERROR_LINE.search(line)]


def without_appdisk(machine: list[str]) -> list[str]:
    """QEMU-Argumente ohne das Paar "-device ide-hd,drive=appdisk,..."; scheitert, wenn es fehlt."""
    pairs = [index for index in range(len(machine) - 1)
             if machine[index] == "-device" and machine[index + 1].startswith("ide-hd,drive=appdisk")]
    if len(pairs) != 1:
        raise ValueError("Genau ein AppDisk-Geraet erwartet")
    return machine[:pairs[0]] + machine[pairs[0] + 2:]


class Run:
    """Ein Gastlauf: Wegwerfplatte, QEMU, Guest aus test-wasm-doom-desktop.py und Bildvergleiche."""

    def __init__(self, work: Path, start_vm, boot_timeout: float, relogin_timeout: float = RELOGIN_TIMEOUT):
        self.work, self.boot_timeout, self.relogin_timeout = work, boot_timeout, relogin_timeout
        self.port = tools.free_port()
        self.guest = tools.Guest(work, self.port, "", time.monotonic())
        self.vm: subprocess.Popen = start_vm(self.port)

    def connect(self, deadline: float) -> None:
        """Verbindet QMP frueh, damit auch ein vor der Bootmarke haengender Gast ein Bildschirmfoto liefert.

        Ohne QMP bis deadline laeuft der Ablauf ohne Foto weiter; die Bootmarke entscheidet dann ueber den Fehlschlag.
        """
        while time.monotonic() < deadline and self.vm.poll() is None:
            try:
                socket.create_connection(("127.0.0.1", self.port), timeout=2).close()
                self.guest.connect()
                return
            except OSError:
                time.sleep(0.5)
        print("QMP nicht erreichbar; weiter ohne Bildschirmfoto bis zur Bootmarke.", flush=True)

    def boot(self, marker: str) -> None:
        deadline = time.monotonic() + self.boot_timeout
        self.connect(deadline)
        self.guest.wait(marker, max(1.0, deadline - time.monotonic()))
        self.guest.log(marker)
        if self.guest.qmp is None:
            self.guest.connect()

    def screen(self, name: str, keep: bool = True) -> bytes:
        """Ausschnitt der Arbeitsflaeche ohne Leiste; mit keep zusaetzlich als nummeriertes PNG."""
        ppm = self.work / "screen.ppm"
        self.guest.qmp.command("screendump", {"filename": str(ppm)})
        data = ppm.read_bytes()
        _, size, _ = data.split(b"\n", 3)[:3]
        width, height = map(int, size.split())
        self.guest.size = (width, height)
        if keep:
            self.guest.shot(name)
        return region(data, (0, 0, width, height - BAR_HEIGHT))

    def patch(self, workspace: bytes, box: tuple[int, int, int, int]) -> bytes:
        """Teil eines Ausschnitts aus screen(); dessen Koordinaten entsprechen denen des Bildschirms."""
        width, height = self.guest.size
        return region(b"P6\n%d %d\n255\n" % (width, height - BAR_HEIGHT) + workspace, box)

    def park_pointer(self) -> None:
        # Zeiger in die linke untere Ecke der Leiste: dort liegt kein Bedienelement, und der Ausschnitt enthaelt ihn nicht.
        width, height = self.guest.size
        self.guest.qmp.move(0, height - 1, width, height)
        time.sleep(0.3)

    def settle(self, name: str, test=lambda current: True, timeout: float = 60) -> bytes:
        """Fotografiert, bis test(Ausschnitt) gilt und zwei Fotos nacheinander gleich sind.

        Das zweite Kriterium haelt Uebergaenge (Zeichnen, Startmenue) aus Vergleichen heraus. Gespeichert wird nur das
        Ergebnis; bei einem Fehlschlag sichert failed() das letzte Bild.
        """
        deadline = time.monotonic() + timeout
        last = None
        while True:
            current = self.screen(name, keep=False)
            if current == last and test(current):
                self.guest.shot(name)
                return current
            if time.monotonic() > deadline:
                raise AssertionError(f"{name}: erwartetes Bild blieb aus")
            last = current
            time.sleep(1)

    def changed(self, name: str, previous: bytes, timeout: float = 60) -> bytes:
        return self.settle(name, lambda current: current != previous, timeout)

    def terminal_size(self) -> tuple[int, int]:
        # Erstes Terminal nach der geschlossenen Einfuehrung (sequence 1, Versatz 40): Position 112/112, Groesse wie Desktop.OpenTerminal.
        width, height = self.guest.size
        return min(max(width * 3 // 4, 640), 1100), min(max((height - BAR_HEIGHT) * 3 // 5, 400), 600)

    def terminal_output(self, workspace: bytes) -> bytes:
        """Ausgabebereich des Terminals ohne die unterste Zeile: dort blinkt der Cursor (TerminalApp, 500 ms)."""
        window_width, window_height = self.terminal_size()
        return self.patch(workspace, (112, 112 + 40, 112 + window_width, 112 + window_height - 64))

    def close_terminal(self) -> None:
        # Das X liegt 20 px vor dem rechten Rand in der Titelleiste (Window.ContainsClose).
        width, height = self.guest.size
        self.guest.qmp.click(112 + self.terminal_size()[0] - 20, 112 + 20, width, height)

    def powered_off(self) -> None:
        """Nach shutdown muss QEMU binnen 60 s mit Exitcode 0 enden (-action shutdown=poweroff)."""
        try:
            code = self.vm.wait(60)
        except subprocess.TimeoutExpired:
            raise AssertionError("QEMU endete nicht binnen 60 s nach shutdown") from None
        if code != 0:
            raise AssertionError(f"QEMU endete nach shutdown mit Exitcode {code}")
        self.guest.log("ausgeschaltet")

    def desktop_flow(self) -> None:
        guest = self.guest
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.screen("boot")
        guest.login(first=True)
        self.park_pointer()
        # Die Einfuehrung (D9) oeffnet sich nach der ersten Anmeldung; Tab, Tab, Enter ist "Schliessen" (IntroTests).
        intro = self.settle("einfuehrung")
        guest.qmp.tap("tab")
        guest.qmp.tap("tab")
        guest.qmp.tap("ret")
        self.changed("einfuehrung-geschlossen", intro)
        self.park_pointer()
        # Nach der Anmeldung ist die leere Arbeitsflaeche das Ausgangsbild fuer Terminal und Schliessen.
        empty = self.settle("arbeitsflaeche")

        guest.launch("Terminal")
        # Linker Teil der Titelleiste des Terminals (112/112): das mittige Startmenue (hoechstens 600 breit) liegt ab
        # 800 px Breite rechts davon, eine Aenderung dort stammt also vom Fenster.
        title = (116, 116, 136, 148)
        terminal = self.settle("terminal", lambda current: self.patch(current, title) != self.patch(empty, title))
        # Getippte Zeichen koennen unter Last verloren gehen; dann nur die Eingabe wiederholen.
        for attempt in range(3):
            guest.qmp.line("echo e2e")
            try:
                self.settle("echo", lambda current: self.terminal_output(current) != self.terminal_output(terminal), 20)
                break
            except AssertionError:
                if attempt == 2:
                    raise
        self.close_terminal()
        self.park_pointer()
        self.settle("terminal-geschlossen", lambda current: current == empty)

        before = self.screen("vor-dateien")
        guest.launch("Dateien")
        after = self.changed("dateien", before)
        guest.launch("Einstellungen")
        self.changed("einstellungen", after)

        mark = guest.mark()
        guest.shell("logout")
        guest.wait("Benutzer abgemeldet.", 30, mark)
        guest.login(first=False, timeout=self.relogin_timeout, textshell=True)
        guest.desktop()
        self.screen("wieder-desktop")
        self.shutdown_from_textshell(lambda: guest.shell("shutdown"))

    def recovery_flow(self) -> None:
        guest = self.guest
        self.boot("Textshell ist bereit.")
        guest.qmp.tap("ret")
        guest.qmp.line("uname")
        time.sleep(1)
        self.screen("uname")
        if tools.find_marker(self.serial(), "Desktop ist bereit", 0) >= 0:
            raise AssertionError("Recovery-Build startete den Desktop")
        # Die Textshell ist schon aktiv; shell() wartet sonst vergeblich auf "Textshell aktiv.".
        self.shutdown_from_textshell()

    def lock_reason_columns(self, ppm: bytes) -> int:
        """Breite der Grundzeile des gesperrten Anmeldefensters in Zeichen (16 px Glyphbreite, 32 px Zeilenhoehe, 1920x1080).

        Das Fenster liegt zentriert (LoginScreen.Resize: 720 px breit, 7 Zeilen + 56 px hoch); die Grundzeile ist die zweite
        Textzeile (Beginn 16 px unter dem Rand plus eine Zeile, Text ab 20 px vom linken Rand). Gemessen wird die Spanne bis zum
        letzten vom Fensterhintergrund abweichenden Pixel; ein bei 42 Spalten abgeschnittener Text (680 px) laeuft dagegen bis
        an die Grenze und liefert 41 bis 42 Zeichen.
        """
        width, height = self.guest.size
        glyph, line = 16, 32
        left, top = (width - 720) // 2, (height - 7 * line - 56) // 2
        x0, x1 = left + 20, left + 20 + 680
        y0, y1 = top + 16 + line, top + 16 + 2 * line
        box = region(b"P6\n%d %d\n255\n" % (width, height - BAR_HEIGHT) + ppm, (x0, y0, x1, y1))
        rows, cols = y1 - y0, x1 - x0
        background = box[:3]
        last = 0
        for row in range(rows):
            for col in range(cols):
                if box[(row * cols + col) * 3:(row * cols + col) * 3 + 3] != background:
                    last = max(last, col)
        return (last + glyph - 1) // glyph

    def nodisk_flow(self) -> None:
        guest = self.guest
        self.boot("Desktop ist bereit")
        time.sleep(2)
        locked = self.screen("gesperrt")
        # "Datenlaufwerk /data nicht eingebunden." hat 38 Zeichen; der Punkt am Ende ist schmal. Weniger deutet auf Abschneiden
        # oder anderen Text, 41 und mehr auf den alten, bei 42 Spalten abgeschnittenen Satz.
        columns = self.lock_reason_columns(locked)
        print(f"Grundzeile: {columns} Spalten", flush=True)
        if not 36 <= columns <= 39:
            raise AssertionError(f"Grundzeile des gesperrten Fensters hat {columns} Spalten statt 36 bis 39 (abgeschnitten?)")
        # Keine Anmeldemaske ohne Konten: nach Esc muss die Textshell bedienbar sein.
        guest.qmp.tap("esc")
        guest.wait("Textshell aktiv.", 30)
        guest.qmp.tap("ret")
        before = self.screen("textshell")
        guest.qmp.line("uname")
        # Die Statuszeile oben tickt (Laufzeit); verglichen wird nur der Textbereich darunter.
        body = (0, 40, self.guest.size[0], 400)
        deadline = time.monotonic() + 20
        while self.patch(self.screen("uname", keep=False), body) == self.patch(before, body):
            if time.monotonic() > deadline:
                raise AssertionError("Die Antwort von uname erschien nicht in der Textshell")
            time.sleep(0.5)
        self.screen("uname")
        if WITHOUT_DISK not in self.serial():
            raise AssertionError("Die erwartete Zeile 'Keine Datenplatte gefunden' fehlt: lief der Gast doch mit Platte?")
        self.shutdown_from_textshell()

    def shutdown_from_textshell(self, send=None) -> None:
        try:
            (send or (lambda: self.guest.qmp.line("shutdown")))()
        except ConnectionError:
            # Unter KVM schaltet der Gast aus, bevor QEMU das Loslassen der Eingabetaste bestaetigt (wie im .ps1);
            # ob das ein sauberes Ausschalten war, entscheidet powered_off am Exitcode.
            pass
        self.powered_off()

    def power_flow(self) -> None:
        guest = self.guest
        self.boot("Textshell ist bereit.")
        guest.qmp.tap("ret")
        mark = guest.mark()
        guest.qmp.line("reboot")
        # -action reboot=reset: Warmstart im selben QEMU-Prozess; die Shell muss erneut bereit werden.
        guest.wait("Textshell ist bereit.", 60, mark)
        if self.vm.poll() is not None:
            raise AssertionError(f"QEMU endete beim reboot (Exitcode {self.vm.returncode})")
        if not guest.qmp.command("query-status")["return"].get("running"):
            raise AssertionError("Der neu gestartete Gast laeuft nicht")
        guest.log("reboot in derselben VM")
        guest.qmp.tap("ret")
        self.shutdown_from_textshell()

    def ps2_flow(self) -> None:
        guest = self.guest
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.screen("boot")
        guest.login(first=True)
        self.park_pointer()
        self.settle("arbeitsflaeche")
        width, height = guest.size
        # Nur der Bereich um Start- und Zielposition des Zeigers: andere Bildteile (Uhr, Fenster) duerfen nicht
        # entscheiden. 10 x (15, 10) relativ endete im Vorlauf bei etwa (550, 405); gilt nur bei Mausempfindlichkeit 1
        # und einem Desktop von mindestens 640 x 480.
        box = (380, 280, 640, 480)
        pointer = lambda image: self.patch(image, box)
        guest.qmp.move(400, 300, width, height)
        start = pointer(self.settle("tablet-start"))
        for _ in range(10):
            relative(guest.qmp, 15, 10)
            time.sleep(0.05)
        self.settle("ps2-bewegt", lambda current: pointer(current) != start, 30)
        guest.qmp.move(400, 300, width, height)
        self.settle("tablet-zurueck", lambda current: pointer(current) == start, 30)
        for index in range(50):
            guest.qmp.move(200 + index * 4, 200, width, height)
            relative(guest.qmp, -3, 2)
        # PS/2 (IRQ 12) und Tablet (XHCI-Abfrageintervall) erreichen den Gast auf getrennten Wegen; ohne Pause kann der
        # letzte relative Schritt den abschliessenden Tabletbericht ueberholen und den Zeiger um (-3, 2) versetzen.
        time.sleep(0.5)
        guest.qmp.move(400, 300, width, height)
        self.settle("nach-mischfolge", lambda current: pointer(current) == start, 30)
        self.shutdown_from_textshell(lambda: guest.shell("shutdown"))

    def serial(self) -> str:
        log = self.work / "serial.log"
        return log.read_text(encoding="utf-8", errors="replace") if log.exists() else ""

    def failed(self) -> None:
        """Sichert ein letztes Bildschirmfoto, solange QEMU laeuft; Protokolle bleiben im Arbeitsordner."""
        if self.guest.qmp is not None and self.vm.poll() is None:
            try:
                self.screen("fehlschlag")
            except (OSError, RuntimeError, ValueError):
                pass

    def stop(self) -> None:
        if self.vm.poll() is None:
            self.vm.kill()
            self.vm.wait()


def relative(qmp, dx: int, dy: int) -> None:
    """Relative Zeigerbewegung; QEMU leitet sie an die PS/2-Maus, weil das USB-Tablet nur absolute Ereignisse nimmt."""
    qmp.command("input-send-event", {"events": [{"type": "rel", "data": {"axis": "x", "value": dx}},
                                                {"type": "rel", "data": {"axis": "y", "value": dy}}]})


def run(work: Path, start_vm, recovery: bool, boot_timeout: float, power: bool = False, ps2: bool = False,
        nodisk: bool = False, relogin_timeout: float = RELOGIN_TIMEOUT) -> int:
    """Fuehrt den Ablauf aus; start_vm(port) startet den Gast und liefert seinen Prozess."""
    current = Run(work, start_vm, boot_timeout, relogin_timeout)
    try:
        if power:
            current.power_flow()
        elif ps2:
            current.ps2_flow()
        elif nodisk:
            current.nodisk_flow()
        elif recovery:
            current.recovery_flow()
        else:
            current.desktop_flow()
        errors = unexpected_errors(current.serial(), recovery or nodisk)
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        current.guest.log("fertig")
        return 0
    except BaseException:
        current.failed()
        # Error-Zeilen erklaeren einen Fehlschlag oft; so muss niemand erst in serial.log suchen.
        for line in error_lines(current.serial()):
            print(line, flush=True)
        raise
    finally:
        current.stop()
        (work / "data.qcow2").unlink(missing_ok=True)
        print(f"Bilder und Log: {work}", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm", "whpx"], default="tcg")
    parser.add_argument("--recovery", action="store_true", help="ISO mit -p:ZehOSRecovery=true")
    parser.add_argument("--power", action="store_true", help="reboot und shutdown pruefen (Recovery-ISO)")
    parser.add_argument("--ps2", action="store_true", help="PS/2-Maus neben dem USB-Tablet pruefen (normales ISO)")
    parser.add_argument("--nodisk", action="store_true", help="normales ISO ohne Datenplatte: gesperrtes Anmeldefenster (13.4)")
    parser.add_argument("--boot-timeout", type=float, default=300, help="Sekunden bis zur Bootmarke")
    args = parser.parse_args()
    if args.nodisk and (args.recovery or args.power or args.ps2):
        parser.error("--nodisk ist nicht mit --recovery, --power oder --ps2 kombinierbar")
    if args.ps2 and (args.recovery or args.power):
        # --recovery und --power laufen ohne AppDisk, --ps2 braucht die Ersteinrichtung auf der Platte.
        parser.error("--ps2 ist nicht mit --recovery oder --power kombinierbar")
    iso = args.iso.resolve()
    if not iso.is_file():
        parser.error(f"ISO nicht gefunden: {iso}")
    work = ROOT / ".tools/desktop-guest" / uuid.uuid4().hex[:12]
    (work / "empty").mkdir(parents=True)
    disk = work / "data.qcow2"
    tools.create_disk(work / "empty", disk)
    if args.power:
        args.recovery = True
    if args.recovery or args.nodisk:
        # Ohne Datenplatte: auf einer leeren Platte bietet Recovery die Ersteinrichtung an, und uname/shutdown wuerden
        # zu Benutzername und Kennwort. Das ungenutzte -drive if=none von start_qemu stoert QEMU nicht.
        tools.MACHINE = without_appdisk(tools.MACHINE)
    return run(work, lambda port: tools.start_qemu(iso, disk, work, port, args.accel, None), args.recovery,
               args.boot_timeout, args.power, args.ps2, args.nodisk, relogin_timeout(args.accel))


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (AssertionError, TimeoutError, RuntimeError) as error:
        sys.exit(f"FEHLSCHLAG: {error}")
