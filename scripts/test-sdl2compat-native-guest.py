#!/usr/bin/env python3
"""Gastprobe SDL-3 (SDL3-Plan): ein unveraendertes SDL2-Programm laeuft ueber sdl2-compat auf libSDL3.

Ein kleines C-Programm (unten, PROBE, reine SDL2-API) wird im Builder-Container netzlos gegen ein Sysroot aus den
Bauausgaben musl, musl-dev, libzehos, libzehos-dev, sdl3, sdl3-dev, sdl2-compat und sdl2-compat-dev gebaut; CMake findet SDL2 ueber die
SDL2Config.cmake aus sdl2-compat-dev. Das Programm kommt als signiertes v2-Paket zusammen mit musl, libzehos, sdl3 und sdl2-compat in
ein Testrepository auf einer frischen Datenplatte. Im Gast: pkg install, "ld-musl --list" (libSDL2-2.0.so.0 muss aus dem
Paket kommen), dann das Programm: SDL_Init(SDL_INIT_VIDEO) mit dem Hint SDL_VIDEO_DRIVER=dummy, Fenster mit Framebuffer,
Tastatur- und Mausereignisse gibt es mit dem Treiber dummy nicht. Das Programm nennt nach SDL_Init alle geladenen
Bibliotheken (dl_iterate_phdr): libSDL3.so.0 steht dort nur, wenn sdl2-compat sie per dlopen gefunden hat.

Das ISO muss mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (nur Testschluessel)
in -p:ZehOSPackageKeyPath gebaut sein. --out: Ordner mit den Bauausgaben von build-native-package.py. CPU-Zahl ueber
ZEHOS_QEMU_SMP. Protokolle unter .tools/sdl2compat-guest/.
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
SYSROOT = ("musl", "musl-dev", "libzehos", "libzehos-dev", "sdl3", "sdl3-dev", "sdl2-compat", "sdl2-compat-dev")
RUNTIME = ("musl", "libzehos", "sdl3", "sdl2-compat")
EXPECT = "sdl2-probe ok dummy 2.32.74 sdl3 libSDL3.so.0"

PROBE = r"""#define _GNU_SOURCE
#include <SDL2/SDL.h>
#include <link.h>
#include <stdio.h>
#include <string.h>

static const char *sdl3_path;
static int collect(struct dl_phdr_info *info, size_t size, void *data)
{
    (void)size; (void)data;
    printf("sdl2-probe geladen %s\n", info->dlpi_name[0] ? info->dlpi_name : "(Programm)");
    if (strstr(info->dlpi_name, "libSDL3.so.0"))
        sdl3_path = "libSDL3.so.0";
    return 0;
}

int main(void)
{
    SDL_SetHint(SDL_HINT_VIDEODRIVER, "dummy");
    if (SDL_Init(SDL_INIT_VIDEO) != 0) {
        printf("sdl2-probe SDL_Init: %s\n", SDL_GetError());
        return 1;
    }
    const char *driver = SDL_GetCurrentVideoDriver();
    SDL_Window *window = SDL_CreateWindow("sdl2-probe", 0, 0, 64, 48, 0);
    SDL_Surface *surface = window ? SDL_GetWindowSurface(window) : NULL;
    if (!surface || SDL_FillRect(surface, NULL, SDL_MapRGB(surface->format, 0x33, 0x66, 0x99)) != 0 ||
        SDL_UpdateWindowSurface(window) != 0) {
        printf("sdl2-probe Fenster: %s\n", SDL_GetError());
        return 1;
    }
    SDL_version v;
    SDL_GetVersion(&v);
    dl_iterate_phdr(collect, NULL);
    printf("sdl2-probe ok %s %d.%d.%d sdl3 %s\n", driver ? driver : "(null)", v.major, v.minor, v.patch,
           sdl3_path ? sdl3_path : "FEHLT");
    SDL_DestroyWindow(window);
    SDL_Quit();
    return driver && strcmp(driver, "dummy") == 0 && sdl3_path ? 0 : 2;
}
"""

CMAKE = """cmake_minimum_required(VERSION 3.20)
project(sdl2probe C)
find_package(SDL2 2.32.74 EXACT REQUIRED CONFIG)
add_executable(sdl2-probe probe.c)
target_link_libraries(sdl2-probe PRIVATE SDL2::SDL2)
"""


def build_probe(runtime: str, image: str, sysroot: Path, work: Path) -> Path:
    source, out = work / "probe-src", work / "build"
    source.mkdir(parents=True)
    out.mkdir()
    (source / "probe.c").write_text(PROBE, encoding="utf-8")
    (source / "CMakeLists.txt").write_text(CMAKE, encoding="utf-8")
    command = [runtime, "run", "--rm", "--pull=never", "--network=none", "--read-only", "--tmpfs", "/tmp:rw,exec"]
    if runtime == "podman":
        command.append("--userns=keep-id")
    command += ["--user", f"{os.getuid()}:{os.getgid()}",
                "--volume", f"{sysroot}:/sysroot:ro", "--volume", f"{source}:/src:ro",
                "--volume", f"{ROOT / 'deploy/native-builder'}:/check:ro", "--volume", f"{out}:/out:rw",
                "--entrypoint", "/bin/sh", image, "-c",
                "cmake -G Ninja -S /src -B /tmp/b -DCMAKE_BUILD_TYPE=Release "
                "-DCMAKE_TOOLCHAIN_FILE=/check/zehos-x86_64-linux-musl.cmake -DZEHOS_SYSROOT=/sysroot "
                "&& cmake --build /tmp/b && cp /tmp/b/sdl2-probe /out/"]
    subprocess.run(command, check=True)
    return out / "sdl2-probe"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM)")
    parser.add_argument("--out", type=Path, required=True, help="Bauausgaben musl, musl-dev, libzehos, libzehos-dev, sdl3, sdl3-dev, sdl2-compat, sdl2-compat-dev")
    parser.add_argument("--image", required=True, help="Builder-Image (name@sha256:...)")
    parser.add_argument("--runtime", choices=("podman", "docker"), default="podman")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = sysroot_guest.load("sdl2compat_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/sdl2compat-guest" / uuid.uuid4().hex[:12]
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
    spec = work / "sdl2-probe.toml"
    spec.write_text('id = "sdl2-probe"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "Zlib"\n'
                    'depends = ["musl>=1.2.6-r3", "sdl2-compat>=2.32.74-r1"]\nexec = ["usr/bin/sdl2-probe"]\n', encoding="utf-8")
    sysroot_guest.add(key, repo, spec, {"usr/bin/sdl2-probe": binary})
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
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 5 Pakete).", 300)
        guest.pkg("install --from /data/repo1 sdl2-probe", "sdl2-probe ", 600)
        listing = sysroot_guest.ran(guest, f"run --pkg {sysroot_guest.LD} --list /usr/bin/sdl2-probe")
        if "libSDL2-2.0.so.0 => /usr/lib/libSDL2-2.0.so.0" not in listing:
            raise RuntimeError(f"libSDL2-2.0.so.0 nicht aus dem Paket geladen: {listing!r}")
        output = sysroot_guest.ran(guest, "run --pkg /usr/bin/sdl2-probe")
        if EXPECT not in output:
            raise RuntimeError(f"Ausgabe {output!r}, erwartet {EXPECT!r}")
        (work / "laufzeit.txt").write_text(f"== ld-musl --list\n{listing}\n== Ausgabe\n{output}\n", encoding="utf-8")
        print(f"SDL2COMPAT_GUEST PASS ({args.accel}, smp {os.environ.get('ZEHOS_QEMU_SMP', 'Standard')}); Protokolle: {work}",
              flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SDL2COMPAT_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
