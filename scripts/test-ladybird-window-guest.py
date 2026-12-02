#!/usr/bin/env python3
"""Prüft Menüstart, Fensterinhalt und Schließen des Ladybird-E1-Pakets im ZehOS-Gast."""

import argparse
import re
import runpy
import struct
import time
import zlib
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
FRAME_SIZE = (798, 519)
FRAME_MARK = b"ZEHOS_FRAME 798x519 xrgb8888 stride_px="


def save_rgb_png(path: Path, rows) -> None:
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    header = struct.pack(">IIBBBBB", *FRAME_SIZE, 8, 2, 0, 0, 0)
    raw = b"".join(b"\0" + row for row in rows)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
                     + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def visible_reference(reference: Path, scratch: Path, decode) -> Path:
    width, height, rows, bpp, used = decode(reference)
    if width != FRAME_SIZE[0] or height < FRAME_SIZE[1] or used != 3:
        raise ValueError(f"Unerwartetes Linux-Referenzformat: {width}x{height}, {used} Farbkanäle")
    if height == FRAME_SIZE[1]:
        return reference
    content = scratch / "linux-inhalt.png"
    save_rgb_png(content, (b"".join(row[i:i + 3] for i in range(0, width * bpp, bpp))
                           for row in rows[:FRAME_SIZE[1]]))
    return content


def save_content(picture, box, path: Path) -> None:
    width, height = FRAME_SIZE
    # Der normale ZehOS-Fensterrahmen beginnt links neben und 40 Pixel über dem Inhalt.
    x, y = box[0] + 1, box[1] + 40
    if x + width > picture.width or y + height > picture.height:
        raise RuntimeError(f"Fensterinhalt ausserhalb des Bildschirmfotos: {box}")
    save_rgb_png(path, (picture.row(row, x, x + width) for row in range(y, y + height)))


def check_window(guest, helpers, compare, reference: Path, run: int) -> None:
    picture = helpers["Picture"]
    guest.qmp.move(8, 8, *guest.size)
    base = picture(guest.shot(f"desktop-{run}"))
    mark = guest.mark()
    guest.launch("Ladybird")
    guest.wait("LINUXRUN BEGIN /usr/lib/ladybird/bin/ladybird-zehos", 180, mark)
    guest.wait("LINUXRUN OUT " + FRAME_MARK.hex().upper(), 180, mark)
    output = helpers["rechner"].serial_since(guest, mark)
    payload = b"".join(bytes.fromhex(value) for value in re.findall(r"LINUXRUN OUT ([0-9A-Fa-f]+)", output))
    stride = re.search(FRAME_MARK + rb"(\d+)", payload)
    if not stride or not FRAME_SIZE[0] <= int(stride[1]) <= 4096:
        raise RuntimeError("Kein gueltiger Stride im ersten Frame")

    guest.qmp.move(8, 8, *guest.size)
    deadline = time.monotonic() + 45
    result = None
    while time.monotonic() < deadline:
        shot = guest.shot(f"ladybird-{run}")
        frame = picture(shot)
        box = helpers["diff_box"](base, frame)
        if box and box[2] - box[0] >= FRAME_SIZE[0] and box[3] - box[1] >= FRAME_SIZE[1]:
            content = guest.work / f"ladybird-inhalt-{run}.png"
            save_content(frame, box, content)
            result = compare(reference, content)
            if result is not None and result[3] == 0:
                seconds = helpers["close"](guest, box, mark)
                print(f"LADYBIRD_WINDOW PASS Lauf={run} Stride={int(stride[1])} "
                      f"Max-RGB={result[2]} Pixel={result[3]}/{result[4]} Ende={seconds:.2f}s", flush=True)
                return
        time.sleep(2)
    raise RuntimeError(f"Static-Bild weicht ab (Breite, Höhe, Max-RGB, Pixel, Gesamt): {result}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True, help="Linux-Referenz aus dem 798x519-Viewport")
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    parser.add_argument("--runs", type=int, default=3)
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs muss positiv sein")
    work = args.work.resolve()
    if work.is_relative_to(args.repo.resolve()):
        parser.error("--work darf nicht im Testrepo liegen")
    work.mkdir(parents=True)

    package_guest = runpy.run_path(str(ROOT / "scripts/test-ladybird-package-guest.py"))
    helpers = runpy.run_path(str(ROOT / "scripts/test-doom-native-guest.py"))
    png = runpy.run_path(str(ROOT / "scripts/png-compare.py"))
    reference = visible_reference(args.reference.resolve(), work, png["dekodiere"])
    tools = package_guest["load_tools"]()
    disk = work / "data.qcow2"
    package_guest["create_disk"](args.repo.resolve(), disk)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None, memory="2048M")
    guest = tools.Guest(work, port, "", time.monotonic())
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        packages = package_guest["PACKAGES"] + ("libzehos",)
        guest.pkg("native update --from /data/testrepo", f"Katalog v2 geladen (Generation 1, {len(packages)} Pakete).")
        package_guest["check_packages"](guest, "native install --from /data/testrepo ladybird", "v2 installiert:", packages)
        guest.desktop()
        for index in range(1, args.runs + 1):
            check_window(guest, helpers, png["vergleiche"], reference, index)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    raise SystemExit(main())
