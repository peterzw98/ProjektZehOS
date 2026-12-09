#!/usr/bin/env python3
"""F2: Gastprobe cp -r / rm -r in der Textshell (QEMU, leeres Wegwerf-Datenimage, nie das echte Image).

Die Baeume entstehen im Gast im Heimordner per Verdopplung mit cp -r (b0 = Ordner + Datei, b<k> = zwei Kopien von b<k-1>):
Vorab zugeordnete Testdateien braeuchten je Eintrag ein getipptes "security adopt" (rund 700 Zeilen, ueber 40 Minuten Tippen).
Gemessen an der 300er-Grenze: t299 (299 Eintraege unterhalb) kopieren und loeschen; t301 (301) lehnen cp -r und rm -r ab, nichts
wird kopiert oder geloescht; Strg+C waehrend cp -r,
danach echo als Beleg, dass die Shell bedienbar bleibt. Nach dem Herunterfahren prueft der Host das Datenimage mit mtools
(Eintraege zaehlen, Kopien und Hilfsbaeume entfernt).
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import time
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest

def check_disk(tools, image: Path, home: str) -> None:
    """Zaehlt nach dem Herunterfahren die Eintraege im Heimordner des Datenimages (mtools, erste MBR-Partition)."""
    tool, environment = tools.qemu_img()
    raw = image.with_suffix(".raw")
    subprocess.run([*tool, "convert", "-O", "raw", str(image), str(raw)], check=True, env=environment)
    with raw.open("rb") as handle:
        offset = int.from_bytes(handle.read(512)[0x1C6:0x1CA], "little") * 512
    def entries(path: str, recursive: bool = True) -> list[str]:
        result = subprocess.run(["mdir", *(["-/"] if recursive else []), "-b", "-i", f"{raw}@@{offset}", f"::{path}"], capture_output=True, text=True)
        return [line for line in result.stdout.splitlines() if line.strip()] if result.returncode == 0 else []
    top = sorted(Path(line).name.lower() for line in entries(home, recursive=False))
    counts = {name: len(entries(f"{home}/{name}")) for name in ("t299", "t301")}
    raw.unlink()
    print(f"Image: {home} = {top}, Eintraege unter t299/t301 = {counts}", flush=True)
    # mdir -/ listet rekursiv alle Eintraege unterhalb, ohne den Ordner selbst.
    if counts != {"t299": 299, "t301": 301} or any(name in top for name in ("c299", "c301", "abbruch")) or \
            any(name.startswith("b") and name[1:].isdigit() for name in top):
        raise RuntimeError(f"Datenimage stimmt nicht: {top} {counts}")


HOME = f"/data/home/{sysroot_guest.load('tree_home_tools', 'test-wasm-doom-desktop.py').TEST_USER}"
ROOT = Path(__file__).resolve().parents[1]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", required=True, type=Path)
    parser.add_argument("--accel", choices=("tcg", "kvm", "whpx"), default="kvm")
    args = parser.parse_args()
    tools = sysroot_guest.load("tree_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/tree-guest" / uuid.uuid4().hex[:12]
    work.mkdir(parents=True)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    (work / "seed").mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    failed = None

    shots = work / "shots"
    shots.mkdir()
    count = [0]

    def prompt_band() -> bytes | None:
        """Unterste Textzeile (32 px), wenn sie nur "zehos> " und den Cursor enthaelt; sonst None.

        Die Shell-Ausgabe steht nur auf dem Bildschirm. Ein stabiles Bild heisst nicht fertig: Waehrend eines Auftrags steht
        statisch "<befehl>, Strg+C bricht ab", und getippte Zeilen warten. Fertig ist erst die leere Eingabezeile.
        """
        ppm = work / "s.ppm"
        guest.qmp.command("screendump", {"filename": str(ppm)})
        time.sleep(0.3)
        _, size, _, pixels = ppm.read_bytes().split(b"\n", 3)
        width, height = map(int, size.split())
        row = width * 3
        last = next((y for y in range(height - 1, -1, -1) if pixels[y * row:(y + 1) * row].strip(b"\0")), None)
        if last is None:
            return None
        band = [pixels[y * row:(y + 1) * row] for y in range(last - last % 32, last + 1)]
        if any(line[128 * 3:].strip(b"\0") for line in band):  # rechts vom Cursor (8. Zeichen) muss die Zeile leer sein
            return None
        return b"".join(line[:112 * 3] for line in band)

    reference = [None]

    def timed(line: str, expected: str = "", timeout: float = 300) -> None:
        guest.qmp.line(line)
        begun = time.monotonic()
        time.sleep(0.5)
        while prompt_band() != reference[0]:
            if time.monotonic() - begun > timeout:
                raise TimeoutError(f"{line}: keine Eingabezeile nach {timeout} s")
            time.sleep(0.2)
        took = time.monotonic() - begun
        count[0] += 1
        shutil.copy(work / "s.ppm", shots / f"{count[0]:02d}.ppm")
        print(f"{line}: {took:.1f} s bis zur Eingabezeile (Bild {count[0]:02d}.ppm)", flush=True)

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        time.sleep(1)
        reference[0] = prompt_band()
        if reference[0] is None:
            raise RuntimeError("Keine leere Eingabezeile nach dem Wechsel in die Textshell")
        # Rechte gelten je Eintrag: Was der Benutzer selbst anlegt, gehoert ihm; deshalb entstehen die Baeume im Gast.
        timed(f"mkdir {HOME}/b0")
        timed(f"touch {HOME}/b0/f")
        for level in range(1, 7):  # b<k> hat 3*2^k-1 Eintraege: b2 11, b5 95, b6 191
            timed(f"mkdir {HOME}/b{level}")
            for part in "ab":
                timed(f"cp -r {HOME}/b{level - 1} {HOME}/b{level}/{part}", timeout=900)
        for name, parts in (("t299", (6, 5, 2)), ("t301", (6, 5, 2, 0))):  # plus x und y: 191+95+11+2 = 299, +2 = 301
            timed(f"mkdir {HOME}/{name}")
            for part, level in zip("abcde", parts):
                timed(f"cp -r {HOME}/b{level} {HOME}/{name}/{part}", timeout=900)
            for extra in "xy":
                timed(f"touch {HOME}/{name}/{extra}")
        for level in range(7):
            timed(f"rm -r {HOME}/b{level}", timeout=900)
        timed(f"cp -r {HOME}/t299 {HOME}/c299", "300 Eintraege kopiert.")
        timed(f"rm -r {HOME}/c299", "300 Eintraege geloescht.")
        # Ueber der Grenze: Zaehlen vorab lehnt ab, das Image belegt danach, dass weder c301 entstand noch t301 schrumpfte.
        timed(f"cp -r {HOME}/t301 {HOME}/c301", "Rekursiv hoechstens 300 Eintraege.")
        timed(f"rm -r {HOME}/t301", "Rekursiv hoechstens 300 Eintraege.")
        # Strg+C mitten im Kopieren: Shell antwortet danach, Teilziel bleibt (FE2), dann rm -r raeumt es weg.
        guest.qmp.line(f"cp -r {HOME}/t299 {HOME}/abbruch")
        time.sleep(8)  # cp -r von t299 dauert unter KVM rund 25 s; nach 2 s zaehlt es noch und bricht nach 0 Eintraegen ab
        guest.qmp.tap("ctrl", "c")
        timed("echo nach-abbruch", "nach-abbruch")
        timed(f"rm -r {HOME}/abbruch", timeout=900)
        guest.qmp.line("shutdown")
        vm.wait(timeout=120)
        check_disk(tools, vm_dir / "data.qcow2", HOME.removeprefix("/data"))
        print(f"SHELL_TREE_GUEST PASS {args.accel}")
    except (RuntimeError, TimeoutError, subprocess.TimeoutExpired) as error:
        failed = error
        print(f"SHELL_TREE_GUEST FAIL {error}; {work}", file=sys.stderr)
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
    if failed is None:
        print(f"Bilder: {shots}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
