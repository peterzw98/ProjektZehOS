#!/usr/bin/env python3
"""Gastprobe #831 Paket 6a: systemweite Zwischenablage und Vollbild ueber libzehos API 2, gestartet aus dem Startmenue unter QEMU.

Das ISO muss mit -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich Testschluessel) in
-p:ZehOSPackageKeyPath gebaut sein. Das Skript baut scripts/zehos-clip-probe.c mit musl-gcc statisch zusammen mit libzehos.c aus
--libzehos und legt ein signiertes v2-Paket zclip (usr/bin/zclip, mit entry) auf eine frische Datenplatte (qcow2 aus vvfat;
vorhandene Images werden nicht gelesen). Ablauf und erwartete Zeilen der App ("ZCLIP ...", hexkodiert in "LINUXRUN OUT"):
  1. Startmenue "zclip": A prueft -E2BIG (65537 Bytes), setzt 64 KiB Umlaute; B (fork) bekommt den Fokus, liest 65536 Bytes
     unveraendert, A meldet danach -EAGAIN (inaktiv). B legt "Gruesse" (UTF-8) in die Ablage und schaltet ins Vollbild:
     FULLSCREEN 1, RESIZE 1920x1080; Foto: Taskleiste und linke obere Ecke in der Farbe von B.
  2. Esc: Textshell, B meldet FULLSCREEN 0 und die Rahmengroesse; F4: Desktop mit Taskleiste.
  3. Taste f: B wieder im Vollbild. Taste n: A oeffnet C, das sich ins Vollbild schaltet; B verliert dabei das Vollbild.
     Foto: ganzer Bildschirm in der Farbe von C. Taste q schliesst C (Taskleiste wieder sichtbar), Taste q beendet B,
     A endet mit exit 0.
  4. Terminal: "run --pkg usr/bin/zclip " und Strg+Umschalt+V fuegt "Gruesse" aus der Ablage ein; ohne /dev/zehos endet das
     Programm mit exit 42, wenn das Argument stimmt (sonst 43).
Protokolle und Bildschirmfotos unter .tools/zehos-clip-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4).
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
COLOR_B = (0xC0, 0x40, 0x20)
COLOR_C = (0x20, 0x50, 0xD0)
# Taskleiste unten in der Mitte und linke obere Ecke: im Vollbild beide in der Fensterfarbe, sonst Leiste bzw. Hintergrund.
TASKBAR = (960, 1070)
CORNER = (5, 5)


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def compile_probe(cc: str, libzehos: Path, out: Path) -> bytes:
    """Baut zclip statisch (musl) mit libzehos.c; Header als <zehos/zehos.h> wie aus libzehos-dev."""
    include = out / "include" / "zehos"
    include.mkdir(parents=True)
    include.joinpath("zehos.h").write_bytes((libzehos / "zehos.h").read_bytes())
    target = out / "zclip"
    subprocess.run([cc, "-static", "-O2", "-Wall", "-Wextra", "-Werror", "-I", str(out / "include"), "-I", str(libzehos),
                    "-o", str(target), str(ROOT / "scripts/zehos-clip-probe.c"), str(libzehos / "libzehos.c"), "-lpthread"],
                   check=True)
    return target.read_bytes()


def close(seen: tuple, expected: tuple) -> bool:
    return all(abs(a - b) <= 8 for a, b in zip(seen, expected))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--libzehos", type=Path, default=ROOT / "pkgs/libzehos", help="Ordner mit zehos.h und libzehos.c")
    parser.add_argument("--cc", default="musl-gcc", help="musl-Uebersetzer (Standard musl-gcc)")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    window = load("zehos_window_guest", "test-zehos-window-guest.py")
    work = ROOT / ".tools/zehos-clip-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    elf = compile_probe(args.cc, args.libzehos.resolve(), work / "build")
    repo = work / "seed" / "repo1"
    window.package(key, repo, work / "scratch", "zclip", elf)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)

    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)

    def lines(mark: int) -> list:
        return [line for line in window.output_since(guest, mark).splitlines() if line.startswith("ZCLIP ")]

    def wait_line(mark: int, text: str, count: int = 1, timeout: float = 30) -> None:
        """Wartet, bis die Zeile "ZCLIP <text>" seit mark count-mal da ist."""
        begun = time.monotonic()
        while lines(mark).count("ZCLIP " + text) < count:
            if time.monotonic() - begun > timeout:
                raise TimeoutError(f"{'ZCLIP ' + text!r} ({count}x) fehlt nach {timeout:.0f} s; bisher {lines(mark)}")
            time.sleep(0.2)

    def expect_pixels(name: str, points: dict) -> None:
        time.sleep(1.5)  # das Bild kommt mit dem naechsten Durchlauf der Desktopschleife
        shot = guest.shot(name)
        seen = {point: window.pixel(shot, *point) for point in points}
        wrong = {point: seen[point] for point, (want, equal) in points.items() if close(seen[point], want) != equal}
        if wrong:
            raise RuntimeError(f"{name}: Bildpunkte {wrong} (Erwartung {points})")
        guest.log(f"{name}: {seen}")

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 1 Pakete).", 300)
        guest.pkg("install --from /data/repo1 zclip", "zclip 1.0.0-r1 installiert (nativ).", 300)
        guest.desktop()

        # 1. Ablage zwischen zwei Prozessen, Fokuspruefung, Vollbild.
        mark = guest.mark()
        guest.launch("zclip")
        guest.wait("LINUXRUN BEGIN /usr/bin/zclip", 60, mark)
        for text in ("a big -7", "a set64k 0", "b len 65536", "b match 1", "a inactive -11", "b set 0", "b fullscreen 0",
                     "b fs 1", "b resize 1920 1080"):
            wait_line(mark, text, timeout=60)
        expect_pixels("b-vollbild", {TASKBAR: (COLOR_B, True), CORNER: (COLOR_B, True)})

        # 2. Esc fuehrt aus dem Vollbild in die Textshell, F4 zurueck in den Desktop mit Rahmen und Taskleiste.
        guest.shell()
        wait_line(mark, "b fs 0")
        guest.desktop()
        expect_pixels("b-gerahmt", {TASKBAR: (COLOR_B, False), CORNER: (COLOR_B, False)})
        framed = [line for line in lines(mark) if line.startswith("ZCLIP b resize ")]
        if framed[-1] == "ZCLIP b resize 1920 1080":
            raise RuntimeError(f"B behaelt nach Esc die Vollbildgroesse: {framed}")

        # 3. f: Vollbild erneut; n: C oeffnet und nimmt B das Vollbild; q schliesst C, q beendet B und damit A.
        guest.qmp.tap("f")
        wait_line(mark, "b fs 1", 2)
        wait_line(mark, "b resize 1920 1080", 2)
        expect_pixels("b-vollbild-f", {TASKBAR: (COLOR_B, True)})
        guest.qmp.tap("n")
        for text in ("c fullscreen 0", "c fs 1", "c resize 1920 1080"):
            wait_line(mark, text)
        wait_line(mark, "b fs 0", 2)
        expect_pixels("c-vollbild", {TASKBAR: (COLOR_C, True), CORNER: (COLOR_C, True)})
        guest.qmp.tap("q")
        wait_line(mark, "c closed 0")
        expect_pixels("c-geschlossen", {TASKBAR: (COLOR_C, False)})
        end = guest.mark()
        guest.qmp.tap("q")
        wait_line(mark, "b exit 0")
        wait_line(mark, "a exit 0")
        guest.wait("LINUXRUN END exit 0", 30, end)
        guest.log("zclip: " + " | ".join(lines(mark)))

        # 4. Terminal: eingefuegter Text aus der Ablage wird Argument des Programms.
        guest.launch("Terminal")
        time.sleep(2)
        mark = guest.mark()
        guest.qmp.text("run --pkg usr/bin/zclip ")
        guest.qmp.tap("ctrl", "shift", "v")
        time.sleep(0.5)
        guest.qmp.tap("ret")
        guest.wait("LINUXRUN BEGIN /usr/bin/zclip", 60, mark)
        guest.wait("LINUXRUN END exit", 60, mark)
        guest.shot("terminal")
        if "LINUXRUN END exit 42" not in window.serial_since(guest, mark):
            raise RuntimeError("Terminal: eingefuegtes Argument stimmt nicht (erwartet exit 42)")
        guest.log("Terminal: Strg+Umschalt+V fuegt die Ablage ein, exit 42")
        print(f"ZEHOS_CLIP_GUEST PASS Ablage+Vollbild+Terminal; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, IndexError) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"ZEHOS_CLIP_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
