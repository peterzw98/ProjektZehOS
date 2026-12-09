#!/usr/bin/env python3
"""Gastpruefung der Einstellungsseite "Konto" (#1032) unter QEMU auf einer Wegwerfkopie der Datenplatte.

Ablauf (normales ISO): Ersteinrichtung des Administrators, Datei und eigenes Hintergrundbild im Home, zweiter Benutzer
(Kennwort per Shell), Konto umbenennen (falsches Altkennwort und vergebener Name werden abgewiesen), neue Anmeldung,
Dateien und Hintergrund sind da; Neustart der VM auf derselben Platte und erneute Anmeldung; Kennwort aendern
(Fenster dabei schliessen, altes ungueltig, neues gilt) fuer Administrator und normalen Benutzer. Bildschirmfotos
bleiben unter .tools/konto-guest/<zufaellig>/ liegen und werden von Hand angesehen. Nur QEMU; VMware ist nicht geprueft.
"""
import argparse
import importlib.util
from pathlib import Path
import struct
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("desktop_guest", ROOT / "scripts/test-desktop-guest.py")
base = importlib.util.module_from_spec(spec)
spec.loader.exec_module(base)
tools = base.tools

CONFIRM_X, CONFIRM_Y = 910, 470
# Bedienbarkeit S1: System ist der erste, Konto der zweite Eintrag der Seitenleiste (Zeilen 40 px bei 16x32-Schrift), fuer alle Kontoarten gleich.
KONTO_Y = 218
ADMIN, USER, NEW_NAME = tools.TEST_USER, "bob", "tester2"
PASSWORD, USER_PASSWORD, NEW_PASSWORD = tools.TEST_PASSWORD, "bobkennwort12", "neueskennwort1"


def bmp(width: int = 64, height: int = 64, rgb=(200, 30, 30)) -> bytes:
    """Unkomprimiertes 24-Bit-BMP in einer Farbe (Zeilen auf 4 Byte aufgefuellt)."""
    row = (bytes((rgb[2], rgb[1], rgb[0])) * width).ljust((width * 3 + 3) // 4 * 4, b"\0")
    pixels = row * height
    return b"BM" + struct.pack("<IHHI", 54 + len(pixels), 0, 0, 54) + struct.pack(
        "<IiiHHIIiiII", 40, width, height, 1, 24, 0, len(pixels), 2835, 2835, 0, 0) + pixels


class KontoRun(base.Run):
    def type(self, line: str, pause: float = 1.0) -> None:
        self.guest.qmp.line(line)
        time.sleep(pause)

    def terminal(self, name: str) -> bytes:
        before = self.screen("vor-" + name, keep=False)
        self.guest.launch("Terminal")
        return self.changed(name, before)

    def prepare(self) -> None:
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.guest.login(first=True)
        self.park_pointer()
        self.settle("arbeitsflaeche")
        self.terminal("terminal")
        self.type(f"security adopt /data/hintergrund.bmp {ADMIN}")
        self.type(f"mv /data/hintergrund.bmp /data/home/{ADMIN}/hintergrund.bmp")
        self.type(f"echo hallo > /data/home/{ADMIN}/notiz.txt")
        self.type("ls /data/home/" + ADMIN, 2)
        self.type(f"user add {USER} user", 2)
        self.screen("user-add")
        for value in (USER_PASSWORD, USER_PASSWORD):
            self.type(value, 1)
        time.sleep(8)
        self.type("user list", 2)
        self.screen("user-list")
        self.close_terminal()
        self.park_pointer()
        self.guest.launch("Einstellungen")
        time.sleep(3)
        self.screen("einstellungen")
        self.guest.qmp.tap("down"); time.sleep(0.5)
        # Personalisierung: eigenes Bild aus dem Home laden (Pfadfeld bei 900/708).
        self.click(900, 708)
        self.guest.qmp.tap("ctrl", "a")
        self.guest.qmp.text(f"/data/home/{ADMIN}/hintergrund.bmp")
        self.guest.qmp.tap("ret")
        time.sleep(2)
        self.screen("pers-bild")
        self.click(500, KONTO_Y)  # Seite "Konto"
        self.screen("konto")
        self.rename_attempt(NEW_NAME, "falsches-kennwort1", "rename-falsch")
        self.rename_attempt(USER, PASSWORD, "rename-vergeben")
        mark = self.guest.mark()
        self.rename_attempt(NEW_NAME, PASSWORD, "rename-ok")
        self.guest.wait("Benutzer abgemeldet.", 30, mark)
        time.sleep(3)
        self.screen("login-nach-rename")
        self.desktop_login(1034, PASSWORD)  # Liste: bob, tester2
        self.verify_home("nach-rename")
        self.shutdown()

    def desktop_login(self, list_y: int, password: str) -> None:
        mark = self.guest.mark()
        self.click(90, list_y)
        self.guest.qmp.line(password)
        self.guest.wait("Benutzer angemeldet.", self.relogin_timeout, mark)
        time.sleep(2)
        self.park_pointer()

    def verify_home(self, name: str) -> None:
        """Eigenes Hintergrundbild muss sichtbar sein (rote Flaeche links unten) und die Dateien im neuen Home liegen."""
        ppm = self.screen(name + "-desktop", keep=False)
        if self.patch(ppm, (300, 700, 301, 701))[:3] != bytes((200, 30, 30)):
            raise AssertionError("Eigenes Hintergrundbild nach der Anmeldung nicht sichtbar")
        self.terminal(name + "-terminal")
        self.type(f"ls /data/home/{NEW_NAME}", 2)
        self.type(f"cat /data/home/{NEW_NAME}/notiz.txt", 2)
        self.screen(name + "-dateien")

    def open_konto(self, page_y: int) -> None:
        self.guest.launch("Einstellungen")
        time.sleep(3)
        self.click(500, page_y)
        time.sleep(0.5)

    def change_password(self, old: str, new: str, shot: str, close: bool = False) -> None:
        self.click(945, 406)
        self.field(258, old)
        self.field(334, new)
        self.field(410, new)
        self.guest.qmp.tap("ret")
        if close:
            time.sleep(0.2)
            self.click(1540, 122)  # Fenster waehrend der Berechnung schliessen
            time.sleep(15)
        else:
            time.sleep(10)
        self.screen(shot)

    def text_login(self, name: str, password: str, shot: str) -> bool:
        """Anmeldung in der Textshell; True, wenn "Benutzer angemeldet." folgt."""
        mark = self.guest.mark()
        for value in (name, password):
            self.guest.qmp.line(value)
            time.sleep(0.5)
        try:
            self.guest.wait("Benutzer angemeldet.", 40, mark)
            ok = True
        except TimeoutError:
            ok = False
        time.sleep(1)
        self.screen(shot)
        return ok

    def second_boot(self) -> None:
        self.boot("Desktop ist bereit")
        time.sleep(2)
        self.screen("login-neustart")
        self.desktop_login(1034, PASSWORD)  # Liste: bob, tester2
        self.verify_home("neustart")
        self.close_terminal()  # sonst deckt es die Einstellungen ab
        self.park_pointer()
        self.open_konto(KONTO_Y)
        self.screen("konto-neustart")
        # Admin: falsches Altkennwort, dann Wechsel mit sofort geschlossenem Fenster.
        self.change_password("falsches-kennwort1", NEW_PASSWORD, "pw-admin-falsch")
        self.change_password(PASSWORD, NEW_PASSWORD, "pw-admin-ok", close=True)
        self.guest.shell("logout")
        self.guest.wait("Benutzer abgemeldet.", 30)
        if self.text_login(NEW_NAME, PASSWORD, "login-altes-kennwort"):
            raise AssertionError("Das alte Kennwort gilt noch")
        if not self.text_login(NEW_NAME, NEW_PASSWORD, "login-neues-kennwort"):
            raise AssertionError("Das neue Kennwort gilt nicht")
        # Normaler Benutzer (die Textshell ist schon aktiv).
        self.guest.qmp.line("logout")
        self.guest.wait("Benutzer abgemeldet.", 30)
        if not self.text_login(USER, USER_PASSWORD, "login-bob"):
            raise AssertionError("bob kann sich nicht anmelden")
        self.guest.desktop()
        self.open_konto(KONTO_Y)
        self.screen("konto-bob")
        self.change_password("falsches-kennwort1", NEW_PASSWORD, "pw-bob-falsch")
        self.change_password(USER_PASSWORD, NEW_PASSWORD, "pw-bob-ok")
        self.guest.shell("logout")
        self.guest.wait("Benutzer abgemeldet.", 30)
        if self.text_login(USER, USER_PASSWORD, "login-bob-altes"):
            raise AssertionError("bob: das alte Kennwort gilt noch")
        if not self.text_login(USER, NEW_PASSWORD, "login-bob-neues"):
            raise AssertionError("bob: das neue Kennwort gilt nicht")
        # Kein shutdown: normale Benutzer duerfen es nicht (Befehlsrechte); stop() beendet QEMU.

    def shutdown(self) -> None:
        self.shutdown_from_textshell(lambda: self.guest.shell("shutdown"))

    def field(self, y: int, text: str) -> None:
        self.click(945, y)
        self.guest.qmp.tap("ctrl", "a")
        self.guest.qmp.text(text)

    def rename_attempt(self, name: str, password: str, shot: str) -> None:
        self.click(945, 458)
        self.field(258, name)
        self.field(334, password)
        self.guest.qmp.tap("ret")
        time.sleep(1)
        self.screen(shot + "-bestaetigen")
        self.click(CONFIRM_X, CONFIRM_Y)
        time.sleep(10)
        self.screen(shot)

    def click(self, x: int, y: int) -> None:
        width, height = self.guest.size
        self.guest.qmp.click(x, y, width, height)
        time.sleep(0.5)


def fetch(disk: Path, name: str, *extra: str) -> subprocess.CompletedProcess:
    target = disk.parent / "fetch.bin"
    return subprocess.run([sys.executable, str(ROOT / "scripts/fetch-data-disk-file.py"), str(disk), name, str(target), *extra],
                          capture_output=True, text=True)


def check_disk(disk: Path) -> None:
    """Nach dem Herunterfahren: Dateien liegen unter dem neuen Namen, der alte Ordner ist weg (nur lesen)."""
    home = fetch(disk, "", "--list", "home").stdout
    if NEW_NAME not in home or f" {ADMIN} " in home.replace("\n", " ") + " ":
        raise AssertionError("home/ nach dem Umbenennen unerwartet:\n" + home)
    if fetch(disk, f"home/{NEW_NAME}/hintergrund.bmp").returncode != 0 or (disk.parent / "fetch.bin").read_bytes() != bmp():
        raise AssertionError("hintergrund.bmp fehlt oder ist veraendert")
    if fetch(disk, f"home/{NEW_NAME}/notiz.txt").returncode != 0 or (disk.parent / "fetch.bin").read_bytes() != b"hallo\n":
        raise AssertionError("notiz.txt fehlt oder ist veraendert")
    print("Platte: Dateien unter", NEW_NAME, "ok", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm"], default="kvm")
    parser.add_argument("--boot-timeout", type=float, default=300)
    args = parser.parse_args()
    work = ROOT / ".tools/konto-guest" / uuid.uuid4().hex[:12]
    (work / "seed").mkdir(parents=True)
    (work / "seed" / "hintergrund.bmp").write_bytes(bmp())
    disk = work / "data.qcow2"
    tools.create_disk(work / "seed", disk)
    run = KontoRun(work, lambda port: tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None),
                   args.boot_timeout, base.relogin_timeout(args.accel))
    try:
        run.prepare()
        run.stop()
        errors = base.unexpected_errors(run.serial(), False)
        check_disk(disk)
        work2 = work / "neustart"
        work2.mkdir()
        run = KontoRun(work2, lambda port: tools.start_qemu(args.iso.resolve(), disk, work2, port, args.accel, None),
                       args.boot_timeout, base.relogin_timeout(args.accel))
        run.second_boot()
        errors += base.unexpected_errors(run.serial(), False)
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        print("Konto-Gastlauf bestanden", flush=True)
    except BaseException:
        run.failed()
        raise
    finally:
        run.stop()
        print(f"Bilder und Log: {work}", flush=True)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (AssertionError, TimeoutError, RuntimeError) as error:
        sys.exit(f"FEHLSCHLAG: {error}")
