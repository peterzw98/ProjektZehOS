#!/usr/bin/env python3
"""Gastprobe N3-F: native App ueber libzehos und /dev/zehos, gestartet aus dem Startmenue des ZehOS-Desktops unter QEMU.

Das ISO muss mit -p:ZehOSLinuxRun=true (Menuestart nativer Apps; ueblich zusammen mit -p:ZehOSWasm=true wie
scripts/test-package2-all.py) und dem oeffentlichen Gegenstueck von --key (ausschliesslich Testschluessel) in
-p:ZehOSPackageKeyPath gebaut sein. Das Skript baut scripts/zehos-window-probe.c mit musl-gcc statisch zusammen mit
libzehos.c aus --libzehos (Standard pkgs/libzehos, Vertrag im N5-Plan) und legt zwei signierte v2-Pakete mit entry auf
eine frische Datenplatte (qcow2 aus vvfat; vorhandene Images werden nicht gelesen):
  zprobe  1.0.0-r1  usr/bin/zprobe   endet nach dem Schliessen des Fensters selbst (should_exit)
  zstur   1.0.0-r1  usr/bin/zstur    ignoriert should_exit und SIGTERM und startet dann einen Kindprozess
  znowait 1.0.0-r1  usr/bin/znowait  SDL-K: zwei Fenster ueber ZEHOS_IOC_PRESENT_NOWAIT und POLLOUT
Ablauf: pkg update/install, Desktop, Startmenue "zprobe": erstes Bild (Farbe in der Fenstermitte), Taste und Mausklick
kommen als Ereignis an; Bildbestaetigung (ZEHOS_EV_FRAME) 1000x700 vor dem ersten Klick, nach dem Klick zeigt die App Bilder 500x350,
die Bestaetigung dafuer kommt und ein zweiter Klick in die Mitte hat Koordinaten im halben Bild, Schliessen ueber X -> Programm endet mit exit 0 ohne Signal. Startmenue "zstur": Schliessen ueber X
-> nach 5 s SIGTERM an beide Prozesse des Laufs, nach weiteren 2 s SIGKILL, Lauf endet mit signal 9. Zuletzt startet
"zprobe" erneut (der Lauf ist wieder frei) und endet ueber X. Dann "znowait": A erstes Bild -EAGAIN, POLLOUT, 0; B ebenso und nimmt
A den Fokus, A dann -EAGAIN ohne POLLOUT; X schliesst B, A meldet wieder POLLOUT und nimmt Bilder, X beendet mit exit 0. Marken im seriellen Protokoll: "LINUXRUN BEGIN/OUT/END",
"LINUXRUN WINDOW CLOSED/SIGTERM/SIGKILL"; die Ausgaben der App ("ZPROBE ...") stehen hexkodiert in "LINUXRUN OUT".
Protokolle und Bildschirmfotos unter .tools/zehos-window-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4).
"""
import argparse
import importlib.util
from pathlib import Path
import struct
import subprocess
import sys
import time
import uuid
import zlib

ROOT = Path(__file__).resolve().parents[1]
# Lage des Fensters: Die App verlangt 1000x700 (> 800x560), der Desktop setzt es deshalb mittig (Desktop.OpenApplication)
# bei 1920x1080 mit Leiste 56: Fenster 1000x740 bei 460,142. Schliessen-Feld wie bei Doom 19 Pixel vor dem rechten Rand.
CLOSE_X = (460 + 1000 - 19, 142 + 20)
CONTENT_CENTRE = (460 + 500, 142 + 40 + 350)
COLOR = (0x30, 0xA0, 0x50)


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def compile_probe(cc: str, libzehos: Path, out: Path) -> dict:
    """Baut zprobe, zstur und znowait statisch (musl) mit libzehos.c; Header als <zehos/zehos.h> wie aus libzehos-dev."""
    include = out / "include" / "zehos"
    include.mkdir(parents=True)
    include.joinpath("zehos.h").write_bytes((libzehos / "zehos.h").read_bytes())
    built = {}
    for name, defines in (("zprobe", []), ("zstur", ["-DSTUR"]), ("znowait", ["-DNOWAIT"])):
        target = out / name
        subprocess.run([cc, "-static", "-O2", "-Wall", "-Wextra", "-Werror", *defines, "-I", str(out / "include"),
                        "-I", str(libzehos), "-o", str(target), str(ROOT / "scripts/zehos-window-probe.c"),
                        str(libzehos / "libzehos.c"), "-lpthread"], check=True)
        built[name] = target.read_bytes()
    return built


def package(key: Path, repo: Path, scratch: Path, pid: str, elf: bytes) -> None:
    """Signiertes v2-Paket mit entry (Startmenue) und einer ausfuehrbaren Datei usr/bin/<pid>."""
    source = scratch / pid
    source.mkdir(parents=True)
    spec = [f'id = "{pid}"', 'version = "1.0.0"', "release = 1", 'runtime = "linux-x64-v1"', 'license = "GPL-3.0-or-later"',
            f'name = "{pid}"', f'entry = "usr/bin/{pid}"', "depends = []", f'exec = ["usr/bin/{pid}"]', "", "[link]"]
    (source / "spec.toml").write_text("\n".join(spec) + "\n", encoding="utf-8")
    (source / "elf").write_bytes(elf)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(source / "spec.toml"), f"{source / 'elf'}=usr/bin/{pid}"], check=True, stdout=subprocess.DEVNULL)


def serial_since(guest, mark: int) -> str:
    return (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]


def output_since(guest, mark: int) -> str:
    """Ausgabe der App seit mark; LINUXRUN OUT kann eine Zeile in mehreren Stuecken bringen."""
    text = b""
    for line in serial_since(guest, mark).splitlines():
        if "LINUXRUN OUT " in line:
            try:
                text += bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].strip())
            except ValueError:
                pass  # abgeschnittene letzte Zeile, kommt beim naechsten Lesen ganz
    return text.decode("ascii", errors="replace")


def wait_output(guest, text: str, timeout: float, mark: int) -> float:
    begun = time.monotonic()
    while time.monotonic() - begun < timeout:
        if text in output_since(guest, mark):
            return time.monotonic()
        time.sleep(0.2)
    raise TimeoutError(f"App-Ausgabe {text!r} fehlt nach {timeout:.0f} s; bisher {output_since(guest, mark)!r}")


def wait_serial_at(guest, text: str, timeout: float, mark: int) -> float:
    """Wie guest.wait, liefert aber den Zeitpunkt, zu dem die Marke gesehen wurde (fuer die Fristen)."""
    begun = time.monotonic()
    while time.monotonic() - begun < timeout:
        if text in serial_since(guest, mark):
            return time.monotonic()
        time.sleep(0.1)
    raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")


def pixel(png: Path, x: int, y: int) -> tuple:
    """Liest einen Bildpunkt aus den PNGs von Qmp.shot (ein IDAT, RGB, Filter 0 je Zeile)."""
    data = png.read_bytes()
    width = struct.unpack(">I", data[16:20])[0]
    start = data.index(b"IDAT") + 4
    length = struct.unpack(">I", data[start - 8:start - 4])[0]
    raw = zlib.decompress(data[start:start + length])
    offset = y * (1 + width * 3) + 1 + x * 3
    return tuple(raw[offset:offset + 3])


def check_frames(lines: list) -> None:
    """Erwartet: shown 1000x700, Klick im 1000x700-Bild, shown 500x350, Klick im 500x350-Bild (Mitte, +-2 Pixel)."""
    def parts(line):
        return [int(v) for v in line.split()[2:]]
    if len(lines) < 4 or not (lines[0].startswith("ZPROBE shown") and lines[1].startswith("ZPROBE button")
                              and lines[2].startswith("ZPROBE shown") and lines[3].startswith("ZPROBE button")):
        raise RuntimeError(f"Reihenfolge Bildbestaetigung/Klick falsch: {lines}")
    first, click1, second, click2 = (parts(line) for line in lines[:4])
    if first[1:] != [1000, 700] or second[1:] != [500, 350] or second[0] <= first[0]:
        raise RuntimeError(f"Bildbestaetigungen falsch: {lines}")
    if abs(click1[1] - 500) > 2 or abs(click1[2] - 350) > 2 or abs(click2[1] - 250) > 2 or abs(click2[2] - 175) > 2:
        raise RuntimeError(f"Klickkoordinaten passen nicht zum bestaetigten Bild: {lines}")


def start(guest, name: str) -> int:
    """Startmenue: Name suchen, Enter; wartet auf Start und erstes Bild. Liefert die Marke vor dem Start."""
    mark = guest.mark()
    guest.launch(name)
    guest.wait(f"LINUXRUN BEGIN /usr/bin/{name}", 60, mark)
    wait_output(guest, "ZPROBE frame\n", 60, mark)
    time.sleep(1.5)  # Das Fenster erscheint im naechsten Durchlauf der Desktopschleife.
    shot = guest.shot(f"{name}-erstes-bild")
    seen = pixel(shot, *CONTENT_CENTRE)
    if any(abs(a - b) > 8 for a, b in zip(seen, COLOR)):
        raise RuntimeError(f"{name}: Fenstermitte {seen}, erwartet {COLOR} (Fenster nicht sichtbar oder anders platziert)")
    guest.log(f"{name} erstes Bild")
    return mark


def close_normal(guest, name: str, mark: int) -> None:
    closed = guest.mark()
    guest.qmp.click(*CLOSE_X, *guest.size)
    guest.wait("LINUXRUN WINDOW CLOSED", 30, closed)
    wait_output(guest, "ZPROBE exit\n", 30, mark)
    guest.wait("LINUXRUN END exit 0", 30, closed)
    # Gegenprobe: Ein Programm, das selbst endet, bekommt nach der Frist kein Signal.
    time.sleep(8)
    if "LINUXRUN WINDOW SIG" in serial_since(guest, closed):
        raise RuntimeError(f"{name}: Signal nach eigenem Ende")
    guest.shot(f"{name}-geschlossen")
    guest.log(f"{name} ueber X beendet (exit 0, kein Signal)")


def expect_values(guest, mark: int, expected: dict) -> None:
    """Prueft Zeilen "ZPROBE <was> <zahl>" der App gegen expected (genau dieser Name, letzte Zeile gilt)."""
    seen = {}
    for line in output_since(guest, mark).splitlines():
        if line.startswith("ZPROBE "):
            name, _, value = line[len("ZPROBE "):].rpartition(" ")
            seen[name] = value
    wrong = {k: seen.get(k) for k, v in expected.items() if seen.get(k) != str(v)}
    if wrong:
        raise RuntimeError(f"znowait: erwartet {expected}, abweichend {wrong}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--libzehos", type=Path, default=ROOT / "pkgs/libzehos", help="Ordner mit zehos.h und libzehos.c")
    parser.add_argument("--cc", default="musl-gcc", help="musl-Uebersetzer (Standard musl-gcc)")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/zehos-window-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    built = compile_probe(args.cc, args.libzehos.resolve(), work / "build")
    repo = work / "seed" / "repo1"
    for name in ("zprobe", "zstur", "znowait"):
        package(key, repo, work / "scratch", name, built[name])
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)

    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 3 Pakete).", 300)
        guest.pkg("install --from /data/repo1 zprobe", "zprobe 1.0.0-r1 installiert (nativ).", 300)
        guest.pkg("install --from /data/repo1 zstur", "zstur 1.0.0-r1 installiert (nativ).", 300)
        guest.pkg("install --from /data/repo1 znowait", "znowait 1.0.0-r1 installiert (nativ).", 300)
        guest.desktop()

        # 1. Bild, Taste, Maus, Schliessen ueber X mit eigenem Ende.
        mark = start(guest, "zprobe")
        guest.qmp.tap("a")
        wait_output(guest, "ZPROBE key ", 20, mark)
        guest.qmp.click(*CONTENT_CENTRE, *guest.size)
        wait_output(guest, "ZPROBE button ", 20, mark)
        # Bildbestaetigung: die App wechselt nach dem Klick auf 500x350; erst nach "shown ... 500 350" gelten Klicks im halben Bild.
        # Anker auf die shown-Zeile: " 500 350" allein traefe schon die Klickzeile "ZPROBE button 1 500 350".
        wait_frame = time.monotonic()
        while not any(line.startswith("ZPROBE shown ") and line.endswith(" 500 350")
                      for line in output_since(guest, mark).splitlines()):
            if time.monotonic() - wait_frame > 20:
                raise TimeoutError(f"Bildbestaetigung 500x350 fehlt nach 20 s; bisher {output_since(guest, mark)!r}")
            time.sleep(0.2)
        guest.qmp.click(*CONTENT_CENTRE, *guest.size)
        wait_frames = time.monotonic()
        while time.monotonic() - wait_frames < 20:
            lines = [line for line in output_since(guest, mark).splitlines() if line.startswith(("ZPROBE button", "ZPROBE shown"))]
            if len(lines) >= 4:
                break
            time.sleep(0.2)
        check_frames(lines)
        guest.log("Bildbestaetigung: " + " | ".join(lines))
        guest.log("Taste und Mausklick angekommen: " + " | ".join(
            line for line in output_since(guest, mark).splitlines() if line.startswith(("ZPROBE key", "ZPROBE button"))))
        close_normal(guest, "zprobe", mark)

        # 2. Fristfall: App ignoriert should_exit und SIGTERM, Kindprozess im selben Lauf.
        mark = start(guest, "zstur")
        closed = guest.mark()
        guest.qmp.click(*CLOSE_X, *guest.size)
        t_closed = wait_serial_at(guest, "LINUXRUN WINDOW CLOSED", 30, closed)
        wait_output(guest, "ZPROBE ignore child=", 30, mark)
        t_term = wait_serial_at(guest, "LINUXRUN WINDOW SIGTERM", 30, closed)
        t_kill = wait_serial_at(guest, "LINUXRUN WINDOW SIGKILL", 30, closed)
        guest.wait("LINUXRUN END signal 9", 30, closed)
        tail = serial_since(guest, closed)
        term_line = next(line for line in tail.splitlines() if "LINUXRUN WINDOW SIGTERM" in line)
        kill_line = next(line for line in tail.splitlines() if "LINUXRUN WINDOW SIGKILL" in line)
        if not term_line.rstrip().endswith(" 2"):
            raise RuntimeError(f"SIGTERM nicht an beide Prozesse: {term_line.strip()!r}")
        guest.log(f"zstur Frist: SIGTERM nach {t_term - t_closed:.1f} s, SIGKILL {t_kill - t_term:.1f} s danach "
                  f"({term_line.strip()[-24:]!r}, {kill_line.strip()[-24:]!r}), Lauf endet mit signal 9")
        guest.shot("zstur-beendet")

        # 3. Der Lauf ist wieder frei: zprobe startet erneut und endet ueber X.
        mark = start(guest, "zprobe")
        close_normal(guest, "zprobe", mark)

        # 4. SDL-K: PRESENT_NOWAIT und POLLOUT mit zwei Fenstern; das inaktive Fenster haelt das Programm nicht an.
        mark = start(guest, "znowait")
        wait_output(guest, "ZPROBE a inactive pollout ", 30, mark)
        expect_values(guest, mark, {"a first": -11, "a pollout": 4, "a ok": 0, "b first": -11, "b pollout": 4, "b ok": 0,
                                    "a inactive": -11, "a inactive pollout": 0})
        closed = guest.mark()
        guest.qmp.click(*CLOSE_X, *guest.size)
        guest.wait("LINUXRUN WINDOW CLOSED", 30, closed)
        wait_output(guest, "ZPROBE a ok again ", 30, mark)
        expect_values(guest, mark, {"a pollout again": 4, "a ok again": 0})
        guest.log("znowait: " + " | ".join(line for line in output_since(guest, mark).splitlines() if line.startswith("ZPROBE")))
        close_normal(guest, "znowait", mark)
        print(f"ZEHOS_WINDOW_GUEST PASS 4 Starts; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"ZEHOS_WINDOW_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
