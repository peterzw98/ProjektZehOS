#!/usr/bin/env python3
"""Gastprobe N5-D: Rechner nativ (pkgs/rechner, Paket v2 mit entry) ueber das Startmenue des ZehOS-Desktops unter QEMU.

Das ISO muss mit -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich
Testschluessel) in -p:ZehOSPackageKeyPath gebaut sein (wie bei scripts/test-zehos-window-guest.py). --build ist der Ordner mit
den Bauausgaben von scripts/build-native-package.py: Unterordner "rechner" und "musl" (Beschreibung: pkgs/rechner/README.md).
Das Skript legt beide Pakete signiert in ein Testrepository auf eine frische Datenplatte (qcow2; vorhandene Images werden nicht
gelesen) und prueft im Gast:
  1. pkg update/install rechner (zieht musl nach), Startmenue "Rechner": erstes Bild (Panel- und Tastenfarben).
  2. Eingabe: 4 und 2 per Maus ergibt dieselbe Ergebniszeile wie 7 * 6 = per Maus (42), danach 6 * 7 per Tastatur ebenso;
     Gegenprobe: ein anderes Ergebnis (7 * 7 =) liefert eine andere Zeile (Bildvergleich der Anzeigefelder).
  3. Schliessen ueber X: Marke "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s nach dem Klick, kein SIGTERM.
  4. Wiederstart (der Lauf ist wieder frei): erstes Bild, Schliessen ueber X, Ende innerhalb 5 s.
Mit --wasm-package (bin/package aus experiments/Rechner.Wasi/build.py) zusaetzlich die N5-H-Abnahme "Upgrade v1 -> v2 im laufenden
Desktop": vor Schritt 1 das Wasm-Paket rechner 1.0.0 (v1, gleiche id) ueber install-local installieren, im Desktop ueber das Menue
starten (Marke "APP rechner erstes Bild", kein LINUXRUN) und ueber X schliessen; danach Schritt 1 ohne Neustart des Gastes, dort
startet das Menue die native Version (LINUXRUN BEGIN, keine APP-Zeile). Am Ende oeffnet "run --pkg rechner --wasm" weiter v1.
Protokolle und Bildschirmfotos unter .tools/rechner-native-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4).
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
FRAME = (798, 519)          # Inhalt des Rechners, wie in app_native.c
PANEL = (0x18, 0x18, 0x25)  # Farbe des Anzeigefeldes
EQUALS = (0x89, 0xB4, 0xFA)
BACKGROUND = (0x1E, 0x1E, 0x2E)
# Tastenfeld wie in app_native.c: MARGIN 16, GAP 8, PANEL_HEIGHT 184, GRID_TOP 212; 5 Spalten, 5 Zeilen.
MARGIN, GAP, GRID_TOP = 16, 8, 212
CELL_W = (FRAME[0] - 2 * MARGIN - 4 * GAP) // 5
CELL_H = (FRAME[1] - GRID_TOP - MARGIN - 4 * GAP) // 5
KEYS = {"7": (1, 0), "8": (1, 1), "9": (1, 2), "4": (2, 0), "5": (2, 1), "6": (2, 2), "1": (3, 0), "2": (3, 1), "3": (3, 2),
        "0": (4, 0), "*": (2, 3), "=": (3, 4), "C": (0, 0)}


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def package(key: Path, repo: Path, build: Path, pid: str) -> None:
    """Signiertes v2-Paket aus der Bauausgabe (manifest.toml ohne Dateizeilen, files/...)."""
    files = [f"{path}={path.relative_to(build / pid / 'files').as_posix()}"
             for path in sorted((build / pid / "files").rglob("*")) if path.is_file() and not path.is_symlink()]
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(build / pid / "manifest.toml"), *files], check=True, stdout=subprocess.DEVNULL)


class Picture:
    """PNG der Bildschirmfotos (Qmp.shot: ein IDAT, RGB, Filter 0 je Zeile)."""

    def __init__(self, png: Path):
        data = png.read_bytes()
        self.width = struct.unpack(">I", data[16:20])[0]
        start = data.index(b"IDAT") + 4
        length = struct.unpack(">I", data[start - 8:start - 4])[0]
        self.raw = zlib.decompress(data[start:start + length])
        self.height = len(self.raw) // (1 + self.width * 3)

    def at(self, x: int, y: int) -> tuple:
        offset = y * (1 + self.width * 3) + 1 + x * 3
        return tuple(self.raw[offset:offset + 3])

    def row(self, y: int, x0: int, x1: int) -> bytes:
        offset = y * (1 + self.width * 3) + 1
        return self.raw[offset + x0 * 3:offset + x1 * 3]

    def bbox(self, colour: tuple) -> tuple:
        """Umschliessendes Rechteck aller Punkte dieser Farbe (x0, y0, x1, y1) oder None."""
        needle = bytes(colour)
        found = None
        for y in range(self.height):
            row = self.row(y, 0, self.width)
            first = row.find(needle)
            while first != -1 and first % 3:
                first = row.find(needle, first + 1)
            if first == -1:
                continue
            last = row.rfind(needle)
            while last % 3:
                last = row.rfind(needle, 0, last)
            x0, x1 = first // 3, last // 3
            found = (x0, y, x1, y) if found is None else (min(found[0], x0), found[1], max(found[2], x1), y)
        return found


class Layout:
    """Abbildung Rahmenpunkt -> Bildschirm, aus dem Anzeigefeld des Rechners im Foto ermittelt (Fenstergroesse unabhaengig)."""

    def __init__(self, picture: Picture):
        box = picture.bbox(PANEL)
        if box is None:
            raise RuntimeError("Anzeigefeld des Rechners im Foto nicht gefunden (kein Fenster?)")
        self.scale_x = (box[2] - box[0] + 1) / (FRAME[0] - 2 * MARGIN)
        self.scale_y = (box[3] - box[1] + 1) / 184
        self.x0, self.y0 = box[0] - MARGIN * self.scale_x, box[1] - MARGIN * self.scale_y
        self.box = box

    def point(self, fx: float, fy: float) -> tuple:
        return round(self.x0 + fx * self.scale_x), round(self.y0 + fy * self.scale_y)

    def key(self, label: str) -> tuple:
        row, col = KEYS[label]
        return self.point(MARGIN + col * (CELL_W + GAP) + CELL_W / 2, GRID_TOP + row * (CELL_H + GAP) + CELL_H / 2)

    def result_rows(self) -> tuple:
        """Bildschirmzeilen der grossen Zeile (Rahmen y 148..190) im Anzeigefeld, x-Bereich innerhalb des Feldes."""
        return range(round(self.y0 + 148 * self.scale_y), round(self.y0 + 190 * self.scale_y)), self.box[0] + 2, self.box[2] - 2


def result_line(picture: Picture, layout: Layout) -> bytes:
    rows, x0, x1 = layout.result_rows()
    return b"".join(picture.row(y, x0, x1) for y in rows)


def serial_since(guest, mark: int) -> str:
    return (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]


def wait_at(guest, text: str, timeout: float, mark: int) -> float:
    begun = time.monotonic()
    while time.monotonic() - begun < timeout:
        if text in serial_since(guest, mark):
            return time.monotonic()
        time.sleep(0.1)
    raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")


def start(guest, name: str) -> tuple:
    mark = guest.mark()
    guest.launch(name)
    guest.wait("LINUXRUN BEGIN /usr/bin/rechner", 60, mark)
    time.sleep(3)  # erstes Bild, das Fenster erscheint im naechsten Durchlauf der Desktopschleife
    picture = Picture(guest.shot("rechner-erstes-bild"))
    layout = Layout(picture)
    if picture.bbox(EQUALS) is None:
        raise RuntimeError("Rechner: Taste '=' (blau) nicht im Foto")
    guest.log(f"Rechner erstes Bild, Anzeigefeld {layout.box}, Massstab {layout.scale_x:.2f}x{layout.scale_y:.2f}")
    return mark, layout


def wasm_window(guest, mark: int, name: str) -> Layout:
    """Wasm-Rechner (v1) nach dem Start: erstes Bild, kein nativer Lauf, Anzeigefeld wie nativ."""
    guest.wait("APP rechner erstes Bild", 180, mark)
    if "LINUXRUN BEGIN" in serial_since(guest, mark):
        raise RuntimeError(f"{name}: native Version gestartet statt Wasm v1")
    time.sleep(2)
    layout = Layout(Picture(guest.shot(name)))
    guest.log(f"Wasm-Rechner {name}, Anzeigefeld {layout.box}")
    return layout


def close_wasm(guest, layout: Layout) -> None:
    """Schliessen ueber das X wie beim nativen Fenster (gleiche Inhaltsgroesse 798 x 519)."""
    closed = guest.mark()
    guest.qmp.click(round(layout.x0 + FRAME[0] * layout.scale_x - 19), round(layout.y0 - 20), *guest.size)
    guest.wait("APP rechner beendet", 60, closed)


def click_keys(guest, layout: Layout, labels: str) -> None:
    for label in labels:
        guest.qmp.click(*layout.key(label), *guest.size)
        time.sleep(0.4)


def snapshot(guest, layout: Layout, name: str) -> bytes:
    time.sleep(0.8)
    return result_line(Picture(guest.shot(name)), layout)


def close_window(guest, layout: Layout, mark: int) -> float:
    """Schliessen ueber das X der Titelleiste."""
    # Das Fenster ist so gross wie der Inhalt (798 x 519 ohne Skalierung): X 19 Punkte vor dem rechten Rand, 20 ueber dem Inhalt.
    x, y = round(layout.x0 + FRAME[0] * layout.scale_x - 19), round(layout.y0 - 20)
    closed = guest.mark()
    guest.qmp.click(x, y, *guest.size)
    t_closed = wait_at(guest, "LINUXRUN WINDOW CLOSED", 30, closed)
    t_end = wait_at(guest, "LINUXRUN END exit 0", 30, closed)
    if "LINUXRUN WINDOW SIG" in serial_since(guest, closed):
        raise RuntimeError("Signal nach Schliessen des Fensters")
    if t_end - t_closed > 5:
        raise RuntimeError(f"Ende erst {t_end - t_closed:.1f} s nach dem Schliessen")
    return t_end - t_closed


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--build", type=Path, required=True, help="Ordner mit den Bauausgaben rechner/ und musl/")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    parser.add_argument("--wasm-package", type=Path, help="bin/package aus experiments/Rechner.Wasi/build.py (v1-Paket, N5-H)")
    args = parser.parse_args()
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/rechner-native-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    repo = work / "seed" / "repo1"
    for pid in ("musl", "rechner"):
        package(key, repo, args.build.resolve(), pid)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    if args.wasm_package:
        # N5-K Stufe 2 (#867): pkg installiert keine Wasm-Pakete mehr (install-local entfaellt); der v1-Teil ist nicht mehr pruefbar.
        parser.error("--wasm-package entfaellt mit N5-K Stufe 2 (#867): Wasm-Pakete lassen sich nicht mehr installieren")
    v1_start = False
    if args.wasm_package:
        # Seit N5-K Stufe 1 startet ein v1-Paket nur mit .aot; ohne (kein wamrc zur Hand) prueft die Probe nur Installation
        # und Formatwahl, nicht die beiden v1-Fenster.
        v1_start = any(args.wasm_package.resolve().rglob("*.aot"))
        # Wasm-Paket v1 derselben id, signiert mit demselben Testschluessel (wie test-netsurf-native-guest.py).
        source = args.wasm_package.resolve()
        files = [f"{path}={path.relative_to(source).as_posix()}" for path in sorted(source.rglob("*")) if path.is_file()]
        subprocess.run([sys.executable, str(ROOT / "scripts/build-package.py"), "package", "--key", str(key),
                        "--repo", str(work / "seed/pkgs"), "--id", "rechner", "--version", "1.0.0", "--name", "Rechner",
                        "--entry", "rechner.wasm", *files], check=True, stdout=subprocess.DEVNULL)
        # PKG-C: dieselbe Wasm-Version auch in repo1 mit Katalog v1 (<id>/1.0.0 neben <id>/2.0.0-r1), damit die id dort in
        # beiden Katalogen steht. pkg install muss dann im LinuxRun-Kernel nativ waehlen (Entwurf pkg-vereinheitlichen, 8).
        subprocess.run([sys.executable, str(ROOT / "scripts/build-package.py"), "package", "--key", str(key),
                        "--repo", str(repo), "--id", "rechner", "--version", "1.0.0", "--name", "Rechner",
                        "--entry", "rechner.wasm", *files], check=True, stdout=subprocess.DEVNULL)
        subprocess.run([sys.executable, str(ROOT / "scripts/build-package.py"), "catalog", "--key", str(key), "--repo", str(repo),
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
        if args.wasm_package:
            guest.pkg("install-local /data/pkgs/rechner/1.0.0", "rechner 1.0.0 installiert.", 300)
            if v1_start:
                guest.desktop()
                mark = guest.mark()
                guest.launch("Rechner")
                close_wasm(guest, wasm_window(guest, mark, "v1-menue"))
                guest.log("v1: Menue startet Wasm-Rechner, ueber X beendet")
                guest.shell()
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 2 Pakete).", 300)
        guest.pkg("install --from /data/repo1 rechner", "rechner 2.0.0-r1 installiert (nativ, mit musl 1.2.6-r3).", 300)
        guest.desktop()

        mark, layout = start(guest, "Rechner")
        if args.wasm_package:
            if "APP rechner " in serial_since(guest, mark):
                raise RuntimeError("Menue startet nach dem Upgrade weiter Wasm v1")
            guest.log("Upgrade v1 -> v2 im laufenden Desktop: Menue startet die native Version")
        click_keys(guest, layout, "42")
        mouse_42 = snapshot(guest, layout, "rechner-42-tippen")
        click_keys(guest, layout, "C")
        click_keys(guest, layout, "7*6=")
        calc_42 = snapshot(guest, layout, "rechner-7mal6")
        if mouse_42 != calc_42:
            raise RuntimeError("7*6= zeigt nicht dieselbe Ergebniszeile wie 42")
        click_keys(guest, layout, "C")
        click_keys(guest, layout, "7*7=")
        other = snapshot(guest, layout, "rechner-7mal7")
        if other == calc_42:
            raise RuntimeError("7*7= zeigt dieselbe Zeile wie 7*6= (Anzeige reagiert nicht)")
        guest.log("Maus: 42 == 7*6=, 7*7= anders")
        guest.qmp.tap("c")
        guest.qmp.text("6*7=")
        keyboard = snapshot(guest, layout, "rechner-tastatur")
        if keyboard != calc_42:
            raise RuntimeError("Tastatur 6*7= zeigt nicht 42")
        guest.log("Tastatur 6*7= == 42")
        seconds = close_window(guest, layout, mark)
        guest.log(f"Rechner ueber X beendet (exit 0, {seconds:.1f} s, kein Signal)")

        mark, layout = start(guest, "Rechner")
        seconds = close_window(guest, layout, mark)
        guest.log(f"Wiederstart ueber X beendet (exit 0, {seconds:.1f} s)")
        upgrade = ""
        if args.wasm_package and v1_start:
            mark = guest.mark()
            guest.shell("run --pkg rechner --wasm")
            guest.desktop()
            close_wasm(guest, wasm_window(guest, mark, "v1-run-wasm"))
            guest.log("run --pkg rechner --wasm startet weiter v1")
            upgrade = ", Upgrade v1 -> v2 (Menue nativ, --wasm v1)"
        elif args.wasm_package:
            upgrade = ", gleiche id in beiden Katalogen: install waehlt nativ, Menue nativ (v1-Starts nicht geprueft, Paket ohne .aot)"
        print(f"RECHNER_NATIVE_GUEST PASS 2 Starts{upgrade}; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"RECHNER_NATIVE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
