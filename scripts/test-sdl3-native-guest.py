#!/usr/bin/env python3
"""Gastprobe SDL-0 (SDL3-Plan): libSDL3 aus pkgs/sdl3 laeuft im Gast mit dem Videotreiber dummy.

Ein kleines C-Programm (unten, PROBE) wird im Builder-Container netzlos gegen ein Sysroot aus den Bauausgaben musl,
musl-dev, libzehos, libzehos-dev, sdl3 und sdl3-dev gebaut; CMake findet SDL3 ueber die SDL3Config.cmake aus sdl3-dev (prueft damit auch das
Paket sdl3-dev). Das Programm kommt als signiertes v2-Paket zusammen mit musl, libzehos und sdl3 in ein Testrepository auf einer
frischen Datenplatte. Im Gast: pkg install, "ld-musl --list" (libSDL3.so.0 muss aus dem Paket kommen), dann das
Programm: SDL_Init(SDL_INIT_VIDEO) mit dem Hint SDL_VIDEO_DRIVER=dummy, SDL_GetCurrentVideoDriver() muss "dummy" melden,
ein Fenster mit Framebuffer wird angelegt und einmal gezeigt.

Das ISO muss mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (nur Testschluessel)
in -p:ZehOSPackageKeyPath gebaut sein. --out: Ordner mit den Bauausgaben von build-native-package.py (musl, musl-dev,
libzehos, libzehos-dev, sdl3, sdl3-dev). CPU-Zahl ueber ZEHOS_QEMU_SMP. Protokolle unter .tools/sdl3-guest/.
"""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
# libSDL3 linkt seit SDL-1 dynamisch gegen libzehos.so.1 (Treiber zehos): Sysroot und Gast brauchen das Paket libzehos.
SYSROOT = ("musl", "musl-dev", "libzehos", "libzehos-dev", "sdl3", "sdl3-dev")
RUNTIME = ("musl", "libzehos", "sdl3")
EXPECT = "sdl3-probe ok dummy 3.4.22"

PROBE = r"""#include <SDL3/SDL.h>
#include <stdio.h>
#include <string.h>

int main(void)
{
    SDL_SetHint(SDL_HINT_VIDEO_DRIVER, "dummy");
    printf("sdl3-probe treiber");
    for (int i = 0; i < SDL_GetNumVideoDrivers(); i++)
        printf(" %s", SDL_GetVideoDriver(i));
    printf("\n");
    if (!SDL_Init(SDL_INIT_VIDEO)) {
        printf("sdl3-probe SDL_Init: %s\n", SDL_GetError());
        return 1;
    }
    const char *driver = SDL_GetCurrentVideoDriver();
    SDL_Window *window = SDL_CreateWindow("sdl3-probe", 64, 48, 0);
    SDL_Surface *surface = window ? SDL_GetWindowSurface(window) : NULL;
    if (!surface || !SDL_FillSurfaceRect(surface, NULL, 0xFF336699u) || !SDL_UpdateWindowSurface(window)) {
        printf("sdl3-probe Fenster: %s\n", SDL_GetError());
        return 1;
    }
    int version = SDL_GetVersion();
    printf("sdl3-probe ok %s %d.%d.%d\n", driver ? driver : "(null)", SDL_VERSIONNUM_MAJOR(version),
           SDL_VERSIONNUM_MINOR(version), SDL_VERSIONNUM_MICRO(version));
    SDL_DestroyWindow(window);
    SDL_Quit();
    return driver && strcmp(driver, "dummy") == 0 ? 0 : 2;
}
"""

CMAKE = """cmake_minimum_required(VERSION 3.20)
project(sdl3probe C)
find_package(SDL3 3.4.22 EXACT REQUIRED CONFIG COMPONENTS SDL3-shared)
add_executable(sdl3-probe probe.c)
target_link_libraries(sdl3-probe PRIVATE SDL3::SDL3-shared)
"""


def build_probe(runtime: str, image: str, sysroot: Path, work: Path, name: str = "sdl3-probe", code: str = PROBE) -> Path:
    """Baut ein SDL3-Programm (eine Datei probe.c) per find_package(SDL3) gegen das Sysroot; auch fuer SDL-1 (test-sdl3-video-guest.py)."""
    source, out = work / f"{name}-src", work / f"{name}-build"
    source.mkdir(parents=True)
    out.mkdir()
    (source / "probe.c").write_text(code, encoding="utf-8")
    (source / "CMakeLists.txt").write_text(CMAKE.replace("sdl3-probe", name), encoding="utf-8")
    command = [runtime, "run", "--rm", "--pull=never", "--network=none", "--read-only", "--tmpfs", "/tmp:rw,exec"]
    if runtime == "podman":
        command.append("--userns=keep-id")
    command += ["--user", f"{os.getuid()}:{os.getgid()}",
                "--volume", f"{sysroot}:/sysroot:ro", "--volume", f"{source}:/src:ro",
                "--volume", f"{ROOT / 'deploy/native-builder'}:/check:ro", "--volume", f"{out}:/out:rw",
                "--entrypoint", "/bin/sh", image, "-c",
                "cmake -G Ninja -S /src -B /tmp/b -DCMAKE_BUILD_TYPE=Release "
                "-DCMAKE_TOOLCHAIN_FILE=/check/zehos-x86_64-linux-musl.cmake -DZEHOS_SYSROOT=/sysroot "
                f"&& cmake --build /tmp/b && cp /tmp/b/{name} /out/"]
    subprocess.run(command, check=True)
    return out / name


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM)")
    parser.add_argument("--out", type=Path, required=True, help="Bauausgaben musl, musl-dev, libzehos, libzehos-dev, sdl3, sdl3-dev")
    parser.add_argument("--image", required=True, help="Builder-Image (name@sha256:...)")
    parser.add_argument("--runtime", choices=("podman", "docker"), default="podman")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = sysroot_guest.load("sdl3_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/sdl3-guest" / uuid.uuid4().hex[:12]
    out, key = args.out.resolve(), args.key.resolve()
    work.mkdir(parents=True)
    sysroot = work / "sysroot"
    subprocess.run([sys.executable, str(ROOT / "scripts/assemble-sysroot.py"),
                    *(str(out / pid) for pid in SYSROOT), "-o", str(sysroot)], check=True)
    binary = build_probe(args.runtime, args.image, sysroot, work)

    repo = work / "seed" / "repo1"
    repo.mkdir(parents=True)
    for pid in RUNTIME:
        sysroot_guest.add(key, repo, out / pid / "manifest.toml", sysroot_guest.files_of(out / pid / "files"))
    spec = work / "sdl3-probe.toml"
    spec.write_text('id = "sdl3-probe"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "Zlib"\n'
                    'depends = ["musl>=1.2.6-r3", "sdl3>=3.4.22-r1"]\nexec = ["usr/bin/sdl3-probe"]\n', encoding="utf-8")
    sysroot_guest.add(key, repo, spec, {"usr/bin/sdl3-probe": binary})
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
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 4 Pakete).", 300)
        guest.pkg("install --from /data/repo1 sdl3-probe", "sdl3-probe ", 600)
        listing = sysroot_guest.ran(guest, f"run --pkg {sysroot_guest.LD} --list /usr/bin/sdl3-probe")
        if "libSDL3.so.0 => /usr/lib/libSDL3.so.0" not in listing:
            raise RuntimeError(f"libSDL3.so.0 nicht aus dem Paket geladen: {listing!r}")
        output = sysroot_guest.ran(guest, "run --pkg /usr/bin/sdl3-probe")
        if EXPECT not in output:
            raise RuntimeError(f"Ausgabe {output!r}, erwartet {EXPECT!r}")
        (work / "laufzeit.txt").write_text(f"== ld-musl --list\n{listing}\n== Ausgabe\n{output}\n", encoding="utf-8")
        print(f"SDL3_GUEST PASS ({args.accel}, smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}); Protokolle: {work}",
              flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SDL3_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
