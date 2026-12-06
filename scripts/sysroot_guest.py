#!/usr/bin/env python3
"""Gemeinsamer Teil der Gastproben N3-Z Punkt 3 (test-sysroot-cmake-guest.py, test-sysroot-cargo-guest.py).

Ein unveraendertes Projekt aus deploy/native-builder/sysroot-check (CMake bzw. Cargo) wird im Builder-Container netzlos
gegen das Sysroot gebaut (wie check.sh; uebersetzt wird nicht im Gast, dort gibt es keine Werkzeuge). Das Ergebnis kommt
als signiertes v2-Paket zusammen mit den echten Sysroot-Paketen musl und libcxx (Ausgaben von build-native-package.py)
in den Gast. Dort wird es per "install" aus dem Paketbestand installiert und gestartet; die tatsaechlich
aufgeloesten Laufzeitbibliotheken protokolliert "ld-musl --list <programm>" (Lader des Pakets musl, kein Image-Lader).
Das Protokoll steht in <work>/laufzeit.txt, Gastprotokolle unter .tools/sysroot-guest/.
"""
import argparse
import importlib.util
from pathlib import Path
import shutil
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
CHECK = ROOT / "deploy/native-builder"
LD = "/lib/ld-musl-x86_64.so.1"

PROJECTS = {
    "cmake": {
        "package": "sysroot-cmake", "binary": "sysroot-check-cpp", "expect": "sysroot-check-cpp ok 3 ausnahme",
        "libs": ("libstdc++.so.6", "libgcc_s.so.1"),
        "build": 'cp -r /check/sysroot-check/cpp /tmp/ && cmake -G Ninja -S /tmp/cpp -B /tmp/b -DCMAKE_BUILD_TYPE=Release '
                 '-DCMAKE_TOOLCHAIN_FILE=/check/zehos-x86_64-linux-musl.cmake -DZEHOS_SYSROOT=/sysroot && '
                 'cmake --build /tmp/b && cp /tmp/b/sysroot-check-cpp /out/',
    },
    "cargo": {
        "package": "sysroot-cargo", "binary": "sysroot-check-rust", "expect": "sysroot-check-rust ok 6 true",
        "libs": ("libgcc_s.so.1",),
        "build": 'cp -r /check/sysroot-check/rust /tmp/ && export CARGO_TARGET_X86_64_UNKNOWN_LINUX_MUSL_LINKER=gcc '
                 'RUSTFLAGS="-C target-feature=-crt-static -C link-self-contained=no -C link-arg=--sysroot=/sysroot '
                 '-C link-arg=-B/sysroot/usr/lib -C link-arg=-L/sysroot/usr/lib -C link-arg=-L/sysroot/lib" && '
                 'cd /tmp/rust && cargo build --release --offline --target x86_64-unknown-linux-musl && '
                 'cp target/x86_64-unknown-linux-musl/release/sysroot-check-rust /out/',
    },
}


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def build_binary(kind: str, image: str, sysroot: Path, out: Path) -> Path:
    out.mkdir(parents=True)
    subprocess.run(
        ["podman", "run", "--rm", "--pull=never", "--network=none", "--read-only", "--userns=keep-id",
         "--user", f"{__import__('os').getuid()}:{__import__('os').getgid()}", "--tmpfs", "/tmp:rw,exec",
         "--volume", f"{sysroot}:/sysroot:ro", "--volume", f"{CHECK}:/check:ro", "--volume", f"{out}:/out:rw",
         "--entrypoint", "/bin/sh", image, "-c", PROJECTS[kind]["build"]], check=True)
    return out / PROJECTS[kind]["binary"]


def add(key: Path, repo: Path, spec: Path, files: dict) -> None:
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(spec), *(f"{src}={dest}" for dest, src in sorted(files.items()))],
                   check=True, stdout=subprocess.DEVNULL)


def files_of(root: Path) -> dict:
    return {p.relative_to(root).as_posix(): p for p in sorted(root.rglob("*")) if p.is_file()}


def ran(guest, command: str, status: str = "exit 0") -> str:
    mark = guest.mark()
    begun = time.monotonic()
    guest.qmp.line(command)
    guest.wait("LINUXRUN BEGIN " + command.split()[2], 120, mark)
    guest.wait("LINUXRUN END " + status, 120, mark)
    log = (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
    text = b"".join(bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].strip()) for line in log.splitlines()
                    if "LINUXRUN OUT " in line).decode("ascii", errors="replace")
    print(f"{command}: {status}, {text!r} in {time.monotonic() - begun:.0f} s", flush=True)
    time.sleep(1)
    return text


def main(kind: str) -> int:
    project = PROJECTS[kind]
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True, help="ISO mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true und oeffentlichem Schluessel")
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM)")
    parser.add_argument("--out", type=Path, required=True, help="Bauausgaben: Ordner mit musl, libcxx und sysroot (assemble-sysroot)")
    parser.add_argument("--image", required=True, help="Builder-Image (name:tag oder name@sha256:...)")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    tools = load("sysroot_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/sysroot-guest" / f"{kind}-{uuid.uuid4().hex[:12]}"
    out, key = args.out.resolve(), args.key.resolve()
    binary = build_binary(kind, args.image, out / "sysroot", work / "build")
    (work / "laufzeit.txt").write_text(f"Projekt {kind}, Programm {binary.name}\n", encoding="utf-8")

    repo = work / "seed" / "repo1"
    repo.mkdir(parents=True)
    for pid in ("musl", "libcxx"):
        add(key, repo, out / pid / "manifest.toml", files_of(out / pid / "files"))
    spec = work / f"{project['package']}.toml"
    spec.write_text(
        f'id = "{project["package"]}"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "GPL-3.0-or-later"\n'
        f'depends = ["musl>=1.2.6-r3", "libcxx>=15.2.0-r5"]\nexec = ["usr/bin/{binary.name}"]\n', encoding="utf-8")
    add(key, repo, spec, {f"usr/bin/{binary.name}": binary})
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)

    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic())
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 3 Pakete).", 300)
        guest.pkg(f"install --from /data/repo1 {project['package']}", f"{project['package']} ", 600)
        listing = ran(guest, f"run --pkg {LD} --list /usr/bin/{binary.name}")
        for lib in project["libs"] + ("libc.musl-x86_64.so.1",):
            if lib not in listing:
                raise RuntimeError(f"Laufzeitbibliothek {lib} fehlt in der Lader-Liste: {listing!r}")
        output = ran(guest, f"run --pkg /usr/bin/{binary.name}")
        if project["expect"] not in output:
            raise RuntimeError(f"Ausgabe {output!r}, erwartet {project['expect']!r}")
        with (work / "laufzeit.txt").open("a", encoding="utf-8") as file:
            file.write(f"== ld-musl --list\n{listing}\n== Ausgabe\n{output}\n")
        print(f"SYSROOT_{kind.upper()}_GUEST PASS ({args.accel}); Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"SYSROOT_{kind.upper()}_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
