#!/usr/bin/env python3
"""Gastprobe N5-F: ClassiCube nativ (pkgs/classicube, Paket v2 mit entry) ueber das Startmenue des ZehOS-Desktops unter QEMU.

Das ISO muss mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich
Testschluessel) in -p:ZehOSPackageKeyPath gebaut sein. --build ist der Ordner mit den Bauausgaben von
scripts/build-native-package.py: Unterordner "classicube" und "musl" (pkgs/classicube/README.md). Die Schritte sind fuer
die feste Welt der Testfassung abgestimmt (Rezeptkopie mit TEST=1: Seed 1 und Messanzeige im Chat).
Das Skript legt beide Pakete signiert in ein Testrepository auf eine frische Datenplatte (qcow2; vorhandene Images werden
nicht gelesen) und prueft im Gast:
  1. pkg native update/install classicube (zieht musl nach), Startmenue "ClassiCube": Launcher, Enter startet Singleplayer,
     Welt sichtbar (viele Farben im Ausschnitt um das Fadenkreuz).
  2. Zeigerfang per Klick, Bewegung (W), Mausblick, Block setzen (rechts) und entfernen (links); jede Eingabe muss deutlich
     mehr Pixel aendern als ein Kontrollfenster ohne Eingabe.
  3. Esc oeffnet das Pausenmenue. Speichern, Laden und alte Wasm-Speicherstaende in /save folgen nach dem Merge von N5-B.
  4. Schliessen ueber X: "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s, kein Signal; Wiederstart wie 1.
Protokolle und Bildschirmfotos unter .tools/classicube-native-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4).
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
# Paketfenster wie bei der Wasm-Fassung: Inhalt 798x519 ab 33,120 beim ersten Fenster, jedes weitere 28 Pixel versetzt.
LEFT, TOP, WIDTH, HEIGHT, CASCADE = 33, 120, 798, 519, 28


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


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--build", type=Path, required=True, help="Ordner mit den Bauausgaben classicube/ und musl/")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    parser.add_argument("--starts", type=int, default=2, help="Starts aus dem Menue (der erste mit Spielschritten)")
    args = parser.parse_args()
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/classicube-native-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    repo = work / "seed" / "repo1"
    for pid in ("musl", "classicube"):
        package(key, repo, args.build.resolve(), pid)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    step = 0

    def serial_since(mark: int) -> str:
        return (vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]

    def wait_at(text: str, timeout: float, mark: int) -> float:
        begun = time.monotonic()
        while time.monotonic() - begun < timeout:
            if text in serial_since(mark):
                return time.monotonic()
            time.sleep(0.1)
        raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")

    def capture(name: str) -> bytes:
        nonlocal step
        step += 1
        ppm = vm_dir / "screen.ppm"
        guest.qmp.command("screendump", {"filename": str(ppm)})
        header, size, maximum, pixels = ppm.read_bytes().split(b"\n", 3)
        if header != b"P6" or maximum != b"255":
            raise RuntimeError("Unerwartetes QEMU-Bildformat")
        guest.size = tuple(map(int, size.split()))
        guest.qmp.shot(vm_dir / f"{step:02d}-{name}.png")
        return pixels

    def view(pixels: bytes, run: int) -> bytes:
        # Ausschnitt um das Fadenkreuz, damit ziehende Wolken am Rand nicht zaehlen (wie test-classicube-desktop.py).
        width = guest.size[0]
        left, top = LEFT + CASCADE * run + 199, TOP + CASCADE * run + 130
        return b"".join(pixels[(row * width + left) * 3:(row * width + left + 400) * 3] for row in range(top, top + 260))

    def difference(first: bytes, second: bytes) -> int:
        return sum(first[i:i + 3] != second[i:i + 3] for i in range(0, len(first), 3 * 4))

    def world(name: str, run: int) -> bytes:
        deadline = time.monotonic() + 120
        while True:
            region = view(capture(name), run)
            colours = {region[i:i + 3] for i in range(0, len(region), 3 * 7)}
            if len(colours) >= 32:
                return region
            if time.monotonic() > deadline:
                raise RuntimeError(f"{name}: keine Welt sichtbar ({len(colours)} Farben im Ausschnitt)")
            time.sleep(1)

    threshold = 0

    def idle_threshold(before: bytes, run: int) -> bytes:
        nonlocal threshold
        change = 0
        for _ in range(10):
            time.sleep(3)
            idle = view(capture("kontrolle-ohne-eingabe"), run)
            change = difference(before, idle)
            if change < 2000:
                break
            before = idle
        threshold = max(2 * change, 500)
        return idle

    def changed(before: bytes, name: str, message: str, run: int) -> bytes:
        deadline = time.monotonic() + 30
        while True:
            time.sleep(1)
            after = view(capture(name), run)
            if difference(before, after) > threshold:
                return after
            if time.monotonic() > deadline:
                raise RuntimeError(f"{message} (Schwelle {threshold} Pixel)")

    def button(name: str) -> None:
        for down in (True, False):
            guest.qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"button": name, "down": down}}]})
            time.sleep(.15)

    def start(run: int) -> int:
        mark = guest.mark()
        guest.launch("ClassiCube")
        guest.wait("LINUXRUN BEGIN /usr/bin/classicube", 60, mark)
        time.sleep(4)
        launcher = view(capture(f"launcher-{run}"), run)
        # Enter ohne gewaehltes Widget startet Singleplayer (onEnterWidget, Patch 0004).
        guest.qmp.tap("ret")
        deadline = time.monotonic() + 60
        while difference(launcher, view(capture(f"launcher-verlassen-{run}"), run)) < len(launcher) // 24:
            if time.monotonic() > deadline:
                raise RuntimeError("Enter im Launcher startet kein Spiel")
            time.sleep(1)
        world(f"welt-{run}", run)
        return mark

    def close_window(run: int, mark: int) -> float:
        # X der Titelleiste wie bei der Wasm-Fassung (812,100 beim ersten Fenster).
        closed = guest.mark()
        guest.qmp.click(812 + CASCADE * run, 100 + CASCADE * run, *guest.size)
        t_closed = wait_at("LINUXRUN WINDOW CLOSED", 30, closed)
        t_end = wait_at("LINUXRUN END exit 0", 30, closed)
        if "LINUXRUN WINDOW SIG" in serial_since(closed):
            raise RuntimeError("Signal nach Schliessen des Fensters")
        if t_end - t_closed > 5:
            raise RuntimeError(f"Ende erst {t_end - t_closed:.1f} s nach dem Schliessen")
        return t_end - t_closed

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("native update --from /data/repo1", "Katalog v2 geladen (Generation 1, 2 Pakete).", 300)
        guest.pkg("native install --from /data/repo1 classicube", "v2 installiert: musl 1.2.6-r3, classicube 2.0.0-r1.", 300)
        guest.desktop()

        for run in range(args.starts):
            mark = start(run)
            if run == 0:
                # Messanzeige (Testfassung) alle 5 s im Chat; zwei Fenster abwarten und fotografieren.
                time.sleep(12)
                capture("messung")
                guest.qmp.click(LEFT + 399, TOP + 259, *guest.size)
                time.sleep(2)
                state = idle_threshold(view(capture("nach-fang"), run), run)
                guest.qmp.hold("w", 1.5)
                state = changed(state, "bewegung-w", "W veraendert die Ansicht nicht", run)
                width, height = guest.size
                for dx in range(1, 9):
                    guest.qmp.move(LEFT + 399 + 20 * dx, TOP + 259, width, height)
                    time.sleep(.1)
                state = changed(state, "blick-maus", "Mausbewegung dreht den Blick nicht", run)
                for dy in range(1, 9):
                    guest.qmp.move(LEFT + 399 + 160, TOP + 259 + 55 * dy, width, height)
                    time.sleep(.1)
                state = changed(state, "blick-boden", "Blick nach unten veraendert die Ansicht nicht", run)
                button("right")
                state = changed(state, "block-gesetzt", "Rechtsklick setzt keinen Block", run)
                button("left")
                changed(state, "block-entfernt", "Linksklick entfernt keinen Block", run)
                guest.log("Bewegung, Mausblick, Block setzen und entfernen")
            # Esc gibt den Zeiger frei und oeffnet das Pausenmenue; danach ist das X erreichbar.
            guest.qmp.tap("esc")
            time.sleep(3)
            capture(f"pausenmenue-{run}")
            seconds = close_window(run, mark)
            guest.log(f"Start {run + 1}: ueber X beendet (exit 0, {seconds:.1f} s, kein Signal)")
        print(f"CLASSICUBE_NATIVE_GUEST PASS {args.starts} Starts; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration, AssertionError) as error:
        if guest.qmp:
            capture("fehler")
        print(f"CLASSICUBE_NATIVE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
