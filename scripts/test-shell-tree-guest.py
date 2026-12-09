#!/usr/bin/env python3
"""F2: Gastprobe cp -r / rm -r in der Textshell (QEMU, leeres Wegwerf-Datenimage, nie das echte Image).

Die Baeume entstehen im Gast im Heimordner per Verdopplung mit cp -r (b0 = Ordner + Datei, b<k> = zwei Kopien von b<k-1>):
Vorab zugeordnete Testdateien braeuchten je Eintrag ein getipptes "security adopt" (rund 700 Zeilen, ueber 40 Minuten Tippen).
Gemessen an der 300er-Grenze: t299 (299 Eintraege unterhalb) kopieren und loeschen; t301 (301) lehnen cp -r und rm -r ab, nichts
wird kopiert oder geloescht; Strg+C nach der halben gemessenen Kopierdauer von t299 (passt sich KVM/TCG an), die Meldung muss
0 < N < 300 Eintraege nennen, rm -r raeumt genau diese N weg; danach echo als Beleg, dass die Shell bedienbar bleibt.
Jede Antwort liest das Skript vom Bildschirm (Glyphen des Cosmos-Defaultfonts, 16x32) und prueft den erwarteten Text; ohne
Erwartung darf keine Fehlermeldung (cause=) kommen. Nach dem Herunterfahren prueft der Host mit mtools das Datenimage (Eintraege
zaehlen, Kopien und Hilfsbaeume entfernt) und die Rechtedatei (.zehos-security.db: genau die Eintraege von t299/t301, keine
Reste der Kopien).
Weggelassen: das zweite Terminal waehrend des Kopierens (Plan F1/F2) braucht die Desktop-Bedienung per Maus; laut Plan ist die
Abnahme spaetestens in FE zu wiederholen, dort mit zweitem Terminal.
"""
import base64
import argparse
import re
import struct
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
    security = subprocess.run(["mtype", "-i", f"{raw}@@{offset}", "::/.zehos-security.db"], capture_output=True, text=True)
    raw.unlink()
    # Rechtedatei: Zeilen "P|<base64 Pfad>|<Besitzer>" je verwalteter Eintrag; unter dem Heimordner nur t299/t301 (je Ordner + Inhalt).
    owned = [base64.b64decode(line.split("|")[1]).decode() for line in security.stdout.splitlines() if line.startswith("P|")]
    under = {}
    for path in owned:
        name = path[len(f"/data{home}/"):].split("/")[0].lower() if path.startswith(f"/data{home}/") else ""
        if re.fullmatch(r"[tc]29\d|[tc]30\d|abbruch|b\d+", name):  # nur Testbaeume; andere Dateien im Heimordner zaehlen nicht
            under[name] = under.get(name, 0) + 1
    print(f"Rechtedatei: Eintraege unter {home} = {under}", flush=True)
    if security.returncode != 0 or under != {"t299": 300, "t301": 302}:
        raise RuntimeError(f"Rechtedatei stimmt nicht: {under}")
    print(f"Image: {home} = {top}, Eintraege unter t299/t301 = {counts}", flush=True)
    # mdir -/ listet rekursiv alle Eintraege unterhalb, ohne den Ordner selbst.
    if counts != {"t299": 299, "t301": 301} or any(name in top for name in ("c299", "c301", "abbruch")) or \
            any(name.startswith("b") and name[1:].isdigit() for name in top):
        raise RuntimeError(f"Datenimage stimmt nicht: {top} {counts}")


HOME = f"/data/home/{sysroot_guest.load('tree_home_tools', 'test-wasm-doom-desktop.py').TEST_USER}"
ROOT = Path(__file__).resolve().parents[1]


def load_glyphs() -> dict[bytes, str]:
    """Bitmuster je Zeichen aus dem Cosmos-Defaultfont (PSF2, 16x32), wie ihn die Textshell zeichnet."""
    font = (ROOT / "ProjektZeh.Tests/TestData/DefaultFont.psf").read_bytes()
    _, _, header, _, count, size, height, width = struct.unpack("<8I", font[:32])
    assert (width, height) == (16, 32), (width, height)
    glyphs: dict[bytes, str] = {}
    for code in range(count):
        glyphs.setdefault(font[header + code * size:header + (code + 1) * size], chr(code))
    return glyphs


def screen_text(ppm: bytes, glyphs: dict[bytes, str]) -> list[str]:
    """Liest das Textraster (16x32, links oben beginnend) eines Bildschirmabzugs; Vordergrund ist jedes nicht schwarze Pixel."""
    _, size, _, pixels = ppm.split(b"\n", 3)
    width, height = map(int, size.split())
    rows = []
    for top in range(0, height - 31, 32):
        line = []
        for left in range(0, width - 15, 16):
            bits = bytearray()
            for y in range(top, top + 32):
                start = (y * width + left) * 3
                cells = pixels[start:start + 48]
                bits += sum(0x8000 >> x for x in range(16) if cells[x * 3:x * 3 + 3] != b"\0\0\0").to_bytes(2, "big")
            line.append(glyphs.get(bytes(bits), "?"))
        rows.append("".join(line).rstrip())
    return rows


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
    glyphs = load_glyphs()

    def timed(line: str, expected: str = "", timeout: float = 300, interrupt: float = 0) -> tuple[float, str]:
        """Tippt line, drueckt nach interrupt s Strg+C (0 = nie), wartet auf die Eingabezeile und prueft die Antwort."""
        guest.qmp.line(line)
        begun = time.monotonic()
        time.sleep(0.5)
        if interrupt:
            time.sleep(max(0.0, interrupt - 0.5))
            guest.qmp.tap("ctrl", "c")
        while prompt_band() != reference[0]:
            if time.monotonic() - begun > timeout:
                raise TimeoutError(f"{line}: keine Eingabezeile nach {timeout} s")
            time.sleep(0.2)
        took = time.monotonic() - begun
        count[0] += 1
        shutil.copy(work / "s.ppm", shots / f"{count[0]:02d}.ppm")
        rows = screen_text((work / "s.ppm").read_bytes(), glyphs)
        while rows and not rows[-1]:
            rows.pop()
        typed = max((i for i, row in enumerate(rows) if row == f"zehos> {line}"), default=None)
        if typed is None:
            raise RuntimeError(f"{line}: Befehlszeile nicht auf dem Bildschirm (Bild {count[0]:02d}.ppm)")
        answer = "\n".join(row for row in rows[typed + 1:-1] if row)  # letzte Zeile = neue Eingabezeile
        print(f"{line}: {took:.1f} s bis zur Eingabezeile, Antwort {answer!r} (Bild {count[0]:02d}.ppm)", flush=True)
        if (expected not in answer) if expected else ("cause=" in answer):
            raise RuntimeError(f"{line}: erwartet {expected or 'keine Fehlermeldung'!r}, Antwort {answer!r}")
        return took, answer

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
        copy_time, _ = timed(f"cp -r {HOME}/t299 {HOME}/c299", "300 Eintraege kopiert.")
        timed(f"rm -r {HOME}/c299", "300 Eintraege geloescht.")
        # Ueber der Grenze: Zaehlen vorab lehnt ab, das Image belegt danach, dass weder c301 entstand noch t301 schrumpfte.
        timed(f"cp -r {HOME}/t301 {HOME}/c301", "Rekursiv hoechstens 300 Eintraege.")
        timed(f"rm -r {HOME}/t301", "Rekursiv hoechstens 300 Eintraege.")
        # Strg+C mitten im Kopieren: Shell antwortet danach, Teilziel bleibt (FE2), dann rm -r raeumt es weg.
        # Halbe Kopierdauer statt fester Wartezeit: frueh (Zaehlen vorab) bricht nach 0 Eintraegen ab, spaet waere es schon fertig.
        _, answer = timed(f"cp -r {HOME}/t299 {HOME}/abbruch", "Abgebrochen nach ", timeout=900, interrupt=copy_time / 2)
        done = int(re.search(r"Abgebrochen nach (\d+) Eintr", answer).group(1))
        if not 0 < done < 300:
            raise RuntimeError(f"Strg+C nicht mitten im Kopieren: {done} Eintraege")
        timed("echo nach-abbruch", "nach-abbruch")
        timed(f"rm -r {HOME}/abbruch", f"{done} Eintraege geloescht.", timeout=900)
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
