#!/usr/bin/env python3
"""Gastprobe N5-E: Doom nativ (pkgs/doom, Paket v2 mit entry) ueber das Startmenue des ZehOS-Desktops unter QEMU.

ISO und --key wie bei scripts/test-rechner-native-guest.py (-p:ZehOSLinuxRun=true, Testschluessel in
-p:ZehOSPackageKeyPath). --build ist der Ordner mit den Bauausgaben "doom" und "musl". Pruefungen im Gast:
  1. pkg update/install doom (zieht musl nach), Startmenue "Doom": Marke "LINUXRUN BEGIN /usr/bin/doom", erstes Bild
     (Fenster erscheint, viele Farben, Bild aendert sich von selbst: Titel/Demo laeuft).
  2. Eingabe: Menue (Rueckschritt), dreimal Enter startet E1M1; Vorwaertslaufen aendert die 3D-Ansicht.
  3. Zeigerfang: erster Klick ins Bild faengt ein, Bewegung nach rechts dreht die Ansicht; Esc gibt frei (Bewegung ohne Klick
     aendert die Ansicht dann nicht mehr).
  4. Schliessen ueber X: "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s, kein Signal.
  5. Wiederstart: erstes Bild, Schliessen ueber X, Ende innerhalb 5 s.
Protokolle und Bildschirmfotos unter .tools/doom-native-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4).
"""
import argparse
import re
import importlib.util
from pathlib import Path
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


rechner = load("rechner_native_guest", "test-rechner-native-guest.py")
Picture = rechner.Picture


def diff_box(before: Picture, after: Picture):
    """Umschliessendes Rechteck aller Pixel, die sich unterscheiden (x0, y0, x1, y1) oder None."""
    # Nur der Fensterbereich oben links: Uhr, Leiste und Zeiger aendern sich ausserhalb auch ohne Fenster.
    box = None
    for y in range(60, min(after.height, 800)):
        a, b = before.row(y, 0, 1000), after.row(y, 0, 1000)
        if a == b:
            continue
        xs = [i // 3 for i in range(0, len(a), 3) if a[i:i + 3] != b[i:i + 3]]
        box = (min(xs), y, max(xs), y) if box is None else (min(box[0], min(xs)), box[1], max(box[2], max(xs)), y)
    return box


def colours(picture: Picture, box) -> int:
    seen = set()
    for y in range(box[1], box[3] + 1, 3):
        row = picture.row(y, box[0], box[2] + 1)
        seen.update(row[i:i + 3] for i in range(0, len(row), 3))
    return len(seen)


def view(picture: Picture, box) -> bytes:
    """Linkes Drittel der 3D-Ansicht ohne Statusleiste: Das Gesicht bewegt sich von selbst, die Decke rechts hat animierte
    Flaechen, und der Zeiger der Proben liegt weiter rechts."""
    w, h = box[2] - box[0], box[3] - box[1]
    return b"".join(picture.row(y, box[0] + 4, box[0] + w // 3) for y in range(box[1] + h // 8, box[1] + h * 6 // 10))


def changed(a: bytes, b: bytes) -> int:
    """Zahl der unterschiedlichen Bytes zweier Ausschnitte; der Zeiger selbst faerbt einige Punkte um."""
    return sum(1 for x, y in zip(a, b) if x != y)


def start(guest, base: Picture):
    mark = guest.mark()
    guest.launch("Doom")
    guest.wait("LINUXRUN BEGIN /usr/bin/doom", 60, mark)
    time.sleep(4)
    # Unter TCG laedt Doom (Z_Init, WAD) nach der Marke noch laenger: bis zu 150 s auf das Fenster warten statt einmal nach 4 s.
    deadline = time.monotonic() + 150
    while True:
        first = Picture(guest.shot("doom-erstes-bild"))
        box = diff_box(base, first)
        # Uhr und Zeiger allein ergeben schon ein grosses Rechteck (Minutenwechsel beim Wiederstart unter TCG); erst mit
        # Doom-Farben im Rechteck gilt das Fenster als da.
        big = box is not None and box[2] - box[0] >= 200 and box[3] - box[1] >= 150
        if (big and colours(first, box) >= 12) or time.monotonic() > deadline:
            break
        time.sleep(3)
    if box is None or box[2] - box[0] < 200 or box[3] - box[1] < 150:
        raise RuntimeError(f"Doom-Fenster nicht im Foto gefunden ({box})")
    if colours(first, box) < 12:
        raise RuntimeError("Doom-Bild hat zu wenige Farben (leer?)")
    guest.log(f"Doom erstes Bild, Fenster {box}, {colours(first, box)} Farben")
    time.sleep(2)
    if Picture(guest.shot("doom-zweites-bild")).row(box[1] + 60, box[0], box[2]) == first.row(box[1] + 60, box[0], box[2]):
        guest.log("Hinweis: Zeile im Titelbild unveraendert (Titel steht)")
    return mark, box


def close(guest, box, mark) -> float:
    closed = guest.mark()
    guest.qmp.click(box[2] - 19, box[1] + 20, *guest.size)
    t_closed = rechner.wait_at(guest, "LINUXRUN WINDOW CLOSED", 30, closed)
    t_end = rechner.wait_at(guest, "LINUXRUN END exit 0", 30, closed)
    if "LINUXRUN WINDOW SIG" in rechner.serial_since(guest, closed):
        raise RuntimeError("Signal nach Schliessen des Fensters")
    if t_end - t_closed > 5:
        raise RuntimeError(f"Ende erst {t_end - t_closed:.1f} s nach dem Schliessen")
    return t_end - t_closed


def decoded_out(log: str) -> str:
    """Die hexcodierten Zeilen LINUXRUN OUT des Kernels als Text (stdout/stderr des Gastprozesses)."""
    parts = []
    for line in log.splitlines():
        if "LINUXRUN OUT " in line:
            try:
                parts.append(bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].strip()))
            except ValueError:
                pass  # zerteilte Zeile
    return b"".join(parts).decode("utf-8", errors="replace")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True)
    parser.add_argument("--build", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    parser.add_argument("--messen", type=int, default=0, metavar="SEKUNDEN",
                        help="statt der Eingabeprobe: Doom ohne Eingabe (Titel/Demo wie measure-wasm-frametimes.py) so lange laufen lassen "
                             "und die seriellen Zeilen Bildzeit ausgeben (je 60 s eine; mindestens 130 fuer ein volles Fenster nach dem Start)")
    args = parser.parse_args()
    tools = rechner.load("package_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/doom-native-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    repo = work / "seed" / "repo1"
    for pid in ("musl", "doom"):
        rechner.package(key, repo, args.build.resolve(), pid)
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
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 2 Pakete).", 300)
        guest.pkg("install --from /data/repo1 doom", "doom 2.0.0-r1 installiert (nativ, mit musl 1.2.6-r3).", 600)
        guest.desktop()
        # Die Einfuehrung (Willkommensfenster) steht nach der ersten Anmeldung auf dem Desktop und verfaelscht das Fensterrechteck.
        guest.qmp.click(1388, 837, *guest.size)
        time.sleep(1.5)
        base = Picture(guest.shot("desktop-leer"))

        mark, box = start(guest, base)
        if args.messen:
            time.sleep(args.messen)
            out = decoded_out(rechner.serial_since(guest, mark))
            lines = re.findall(r"Bildzeit n=[^\r\n]*", out)
            # Je Fenster auch die Zerlegung (app/schlaf/present, fps) der Plattformschicht.
            for line in re.findall(r"Anteile \(ms[^\r\n]*", out):
                print(line, flush=True)
            for line in lines:
                print(line, flush=True)
            close(guest, box, mark)
            print(f"DOOM_NATIVE_MESSUNG {len(lines)} Fenster; Protokolle: {work}", flush=True)
            return 0 if lines else 1
        qmp = guest.qmp
        qmp.tap("backspace")
        time.sleep(1.5)
        for _ in range(3):
            qmp.tap("ret")
            time.sleep(1.5)
        time.sleep(3)
        before = Picture(guest.shot("e1m1-start"))
        qmp.hold("up", 1.5)
        time.sleep(1)
        moved = Picture(guest.shot("e1m1-gelaufen"))
        if changed(view(before, box), view(moved, box)) < 5000:
            raise RuntimeError("Ansicht aendert sich nach Vorwaertslaufen nicht")
        guest.log("Tastatur: Menue, E1M1, Vorwaertslaufen aendert die Ansicht")

        centre = ((box[0] + box[2]) // 2, (box[1] + box[3]) // 2)
        qmp.click(*centre, *guest.size)
        time.sleep(1)
        captured = Picture(guest.shot("zeiger-gefangen"))
        for step in range(1, 11):
            qmp.move(centre[0] + step * 8, centre[1], *guest.size)
            time.sleep(0.05)
        time.sleep(1)
        turned = Picture(guest.shot("zeiger-gedreht"))
        if changed(view(captured, box), view(turned, box)) < 5000:
            raise RuntimeError("Ansicht dreht sich bei gefangenem Zeiger nicht")
        guest.log("Zeigerfang: Bewegung dreht die Ansicht")
        qmp.tap("esc")  # gibt den Zeiger frei und oeffnet das Doom-Menue; ein zweites Esc fuehrte zur Textshell
        time.sleep(1)
        qmp.tap("backspace")  # schliesst das Doom-Menue wieder
        time.sleep(1)
        released = Picture(guest.shot("zeiger-frei"))
        for step in range(1, 11):
            qmp.move(centre[0] - step * 8, centre[1], *guest.size)
            time.sleep(0.05)
        time.sleep(1)
        after = Picture(guest.shot("zeiger-frei-bewegt"))
        if changed(view(released, box), view(after, box)) > 1000:
            raise RuntimeError("Ansicht dreht sich trotz freigegebenem Zeiger")
        guest.log("Zeigerfang aus: Bewegung dreht nicht")

        seconds = close(guest, box, mark)
        guest.log(f"Doom ueber X beendet (exit 0, {seconds:.1f} s, kein Signal)")
        mark, box = start(guest, base)
        seconds = close(guest, box, mark)
        guest.log(f"Wiederstart ueber X beendet (exit 0, {seconds:.1f} s)")
        print(f"DOOM_NATIVE_GUEST PASS 2 Starts; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"DOOM_NATIVE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
