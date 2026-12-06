#!/usr/bin/env python3
"""SDL-1: SIGTERM unterbricht das Present eines inaktiven Fensters; SDL_QUIT und Exit 0."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest

ROOT = Path(__file__).resolve().parents[1]
MARKS = ("eintr present-begin", "eintr signal-senden", "eintr present-zurueck", "eintr quit")


def check_output(output):
    positions = [output.find(mark) for mark in MARKS]
    if any(pos < 0 for pos in positions) or positions != sorted(positions) or "eintr fehler" in output or "eintr signal-fehler" in output or "eintr fenster-aktiv" in output:
        raise RuntimeError(f"Unerwartete Ereignisfolge: {output!r}")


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
    tools = sysroot_guest.load("eintr_guest_tools", "test-wasm-doom-desktop.py")
    native = sysroot_guest.load("eintr_sdl_native", "test-sdl3-native-guest.py")
    video = sysroot_guest.load("eintr_sdl_video", "test-sdl3-video-guest.py")
    work = ROOT / ".tools/sdl3-eintr-guest" / uuid.uuid4().hex[:12]
    work.mkdir(parents=True)
    out, key = args.out.resolve(), args.key.resolve()
    sysroot = work / "sysroot"
    subprocess.run([sys.executable, str(ROOT / "scripts/assemble-sysroot.py"),
                    *(str(out / name) for name in native.SYSROOT), "-o", str(sysroot)], check=True)
    code = (ROOT / "pkgs/sdl3-beispiele/eintr-probe.c").read_text(encoding="utf-8")
    binary = native.build_probe(args.runtime, args.image, sysroot, work, "sdl3-eintr", code)
    repo = work / "seed/repo1"
    repo.mkdir(parents=True)
    for name in native.RUNTIME:
        sysroot_guest.add(key, repo, out / name / "manifest.toml", sysroot_guest.files_of(out / name / "files"))
    spec = work / "sdl3-eintr.toml"
    spec.write_text('id = "sdl3-eintr"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "Zlib"\n'
                    'name = "SDL3 EINTR"\nentry = "usr/bin/sdl3-eintr"\nmemory-mib = 16\n'
                    'depends = ["musl>=1.2.6-r3", "sdl3>=3.4.22-r1"]\nexec = ["usr/bin/sdl3-eintr"]\n', encoding="utf-8")
    sysroot_guest.add(key, repo, spec, {"usr/bin/sdl3-eintr": binary,
                                      "usr/share/licenses/sdl3-eintr/LICENSE.txt": ROOT / "pkgs/sdl3-beispiele/LICENSE.txt"})
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 4 Pakete).", 300)
        guest.pkg("install --from /data/repo1 sdl3-eintr", "sdl3-eintr ", 600)
        guest.desktop()
        for run in range(args.runs):
            mark = guest.mark()
            guest.launch("SDL3 EINTR")
            guest.wait("LINUXRUN BEGIN /usr/bin/sdl3-eintr", 60, mark)
            guest.wait("LINUXRUN END ", 40, mark)
            if "LINUXRUN END exit 0" not in video.serial_since(guest, mark):
                raise RuntimeError(f"Gastprozess nicht mit Exit 0 beendet: {video.output_since(guest, mark)!r}")
            output = video.output_since(guest, mark)
            check_output(output)
            guest.log(f"SDL3 EINTR {run + 1}: Signal unterbricht Present, SDL_QUIT, Exit 0")
        print(f"SDL3_EINTR PASS {args.accel} smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}, {args.runs}/{args.runs}; {work}")
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SDL3_EINTR FAIL {error}; {work}", file=sys.stderr)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
