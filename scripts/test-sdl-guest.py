#!/usr/bin/env python3
"""SDL-4: SDL3- und SDL2-Beispiel aus dem Menue mit Bild, Eingaben und Neustart pruefen."""
import argparse
import os
from pathlib import Path
import struct
import subprocess
import sys
import time
import uuid
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest

ROOT = Path(__file__).resolve().parents[1]
DEMO = ROOT / "pkgs/sdl3-beispiele"
PACKAGES = ("musl", "libzehos", "sdl3", "sdl2-compat")
SYSROOT = (*PACKAGES, "musl-dev", "libzehos-dev", "sdl3-dev", "sdl2-compat-dev")
BACKGROUND = (20, 30, 40)
FRAME = (798, 519)


def png(path, width, height, rows):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    raw = b"".join(b"\0" + row for row in rows)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def reference(path):
    width, height = FRAME
    rows = []
    for y in range(height):
        row = bytearray()
        for x in range(width):
            color = (240, 60, 30) if 40 <= x < 90 and 40 <= y < 80 else BACKGROUND
            if 200 <= x < 230 and 120 <= y < 150:
                color = (20, 180, 240)
            row.extend(color)
        rows.append(row)
    png(path, width, height, rows)


def build(runtime, image, sysroot, work):
    output = work / "build"
    output.mkdir()
    cmd = [runtime, "run", "--rm", "--pull=never", "--network=none", "--read-only", "--tmpfs", "/tmp:rw,exec"]
    if runtime == "podman":
        cmd.append("--userns=keep-id")
    cmd += ["--user", f"{os.getuid()}:{os.getgid()}", "--volume", f"{sysroot}:/sysroot:ro",
            "--volume", f"{DEMO}:/src:ro", "--volume", f"{ROOT / 'deploy/native-builder'}:/check:ro",
            "--volume", f"{output}:/out:rw", "--entrypoint", "/bin/sh", image, "-c",
            "cmake -G Ninja -S /src -B /tmp/b -DCMAKE_BUILD_TYPE=Release "
            "-DCMAKE_TOOLCHAIN_FILE=/check/zehos-x86_64-linux-musl.cmake -DZEHOS_SYSROOT=/sysroot "
            "&& cmake --build /tmp/b && cp /tmp/b/sdl3-demo /tmp/b/sdl2-demo /out/"]
    subprocess.run(cmd, check=True)
    return output


def run_demo(guest, video, picture_type, compare, work, number, run):
    name = f"SDL{number} Beispiel"
    program = f"sdl{number}-demo"
    mark = guest.mark()
    guest.launch(name)
    guest.wait(f"LINUXRUN BEGIN /usr/bin/{program}", 60, mark)
    video.wait_output(guest, f"demo{number} bereit", 60, mark)
    guest.qmp.move(8, 8, *guest.size)
    deadline = time.monotonic() + 60
    while True:
        pic = picture_type(guest.shot(f"{program}-{run}-bild"))
        box = pic.bbox(BACKGROUND)
        if box and (box[2] - box[0] + 1, box[3] - box[1] + 1) == FRAME:
            x, y = box[:2]
            actual = work / f"{program}-{run}.png"
            png(actual, *FRAME, (pic.row(yy, x, x + FRAME[0]) for yy in range(y, y + FRAME[1])))
            comparison = compare.vergleiche(actual, work / "referenz.png", 0)
            if comparison and comparison[3] == 0:
                break
        if time.monotonic() > deadline:
            raise RuntimeError(f"{program}: Referenzbild nicht erreicht, Flaeche {box}")
        time.sleep(0.5)
    guest.qmp.click(x + 300, y + 200, *guest.size)
    video.wait_output(guest, f"demo{number} maus", 30, mark)
    guest.qmp.move(8, 8, *guest.size)
    deadline = time.monotonic() + 30
    while True:
        pic = picture_type(guest.shot(f"{program}-{run}-maus"))
        if pic.at(x + 305, y + 205) == (20, 180, 240):
            break
        if time.monotonic() > deadline:
            raise RuntimeError(f"{program}: Mausreaktion fehlt im Bild")
        time.sleep(0.3)
    guest.qmp.tap("right")
    video.wait_output(guest, f"demo{number} taste", 30, mark)
    deadline = time.monotonic() + 30
    while True:
        pic = picture_type(guest.shot(f"{program}-{run}-taste"))
        row = pic.row(y + 60, x, x + FRAME[0])
        red = [i for i in range(FRAME[0]) if row[3 * i:3 * i + 3] == bytes((240, 60, 30))]
        if red and red[0] != 40:
            break
        if time.monotonic() > deadline:
            raise RuntimeError(f"{program}: Tastenreaktion fehlt im Bild")
        time.sleep(0.3)
    closed = guest.mark()
    guest.qmp.click(x + FRAME[0] - 19, y - 20, *guest.size)
    video.wait_at(guest, "LINUXRUN END exit 0", 30, closed)
    if "LINUXRUN WINDOW SIG" in video.serial_since(guest, closed):
        raise RuntimeError(f"{program}: Signal beim Schliessen")
    guest.log(f"{program} {run}: Referenz, Maus, Taste und Exit 0")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", required=True, type=Path)
    parser.add_argument("--key", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--image", required=True)
    parser.add_argument("--runtime", choices=("podman", "docker"), default="podman")
    parser.add_argument("--accel", choices=("tcg", "kvm", "whpx"), default="tcg")
    parser.add_argument("--runs", type=int, default=1)
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs muss positiv sein")
    tools = sysroot_guest.load("sdl4_guest_tools", "test-wasm-doom-desktop.py")
    video = sysroot_guest.load("sdl4_video", "test-sdl3-video-guest.py")
    picture = sysroot_guest.load("sdl4_picture", "test-rechner-native-guest.py").Picture
    compare = sysroot_guest.load("sdl4_compare", "png-compare.py")
    work = ROOT / ".tools/sdl4-guest" / uuid.uuid4().hex[:12]
    work.mkdir(parents=True)
    out, key = args.out.resolve(), args.key.resolve()
    sysroot = work / "sysroot"
    subprocess.run([sys.executable, str(ROOT / "scripts/assemble-sysroot.py"),
                    *(str(out / name) for name in SYSROOT), "-o", str(sysroot)], check=True)
    binaries = build(args.runtime, args.image, sysroot, work)
    reference(work / "referenz.png")
    repo = work / "seed/repo1"
    repo.mkdir(parents=True)
    for name in PACKAGES:
        sysroot_guest.add(key, repo, out / name / "manifest.toml", sysroot_guest.files_of(out / name / "files"))
    for number in (3, 2):
        name = f"sdl{number}-demo"
        sysroot_guest.add(key, repo, DEMO / f"{name}.toml", {f"usr/bin/{name}": binaries / name, f"usr/share/licenses/{name}/LICENSE.txt": DEMO / "LICENSE.txt"})
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic())
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 6 Pakete).", 300)
        for number in (3, 2):
            guest.pkg(f"install --from /data/repo1 sdl{number}-demo", f"sdl{number}-demo ", 600)
        guest.desktop()
        for number in (3, 2):
            for run in range(args.runs):
                run_demo(guest, video, picture, compare, work, number, run)
                run_demo(guest, video, picture, compare, work, number, f"{run}-neustart")
        print(f"SDL4 PASS {args.accel} smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}, {args.runs} je Programm; {work}")
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SDL4 FAIL {error}; {work}", file=sys.stderr)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
