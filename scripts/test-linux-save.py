#!/usr/bin/env python3
"""Gastprobe N5-B: App-Speicher /save eines nativen Programms (Paket v2 mit capability=storage) im ZehOS-Desktop unter QEMU.

Das ISO muss mit -p:ZehOSLinuxRun=true -p:ZehOSWasm=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich Testschluessel)
in -p:ZehOSPackageKeyPath (Rohschluessel, Base64 der 32 Byte, nicht PEM) gebaut sein. Das Programm kommt aus experiments/LinuxAbi (Satz n5save, build.sh mit musl-gcc).
Das Skript baut mit scripts/package2.py ein lokales Repository auf einer frischen Datenplatte (qcow2 aus vvfat, vorhandene Images
werden nicht gelesen): Paket "saver" mit capability=storage und Paket "nosaver" (dasselbe Programm unter anderem Namen ohne die Faehigkeit).
Ablauf nach der Anmeldung des Testkontos (guest.login, Konto angemeldet = /data eingehangen):
  1. saver: dreimal "run --pkg /usr/bin/save_roundtrip" -> "save ok lauf 1", "lauf 2", "lauf 3" (der Zaehler in /save ueberlebt Laeufe);
  2. Neustart, Anmeldung, nochmals -> "lauf 4" (Speicherstand ueberlebt den Neustart);
  3. nosaver: "run --pkg /usr/bin/nosave_roundtrip" endet mit "exit 2" (/save fehlt ohne die Faehigkeit, -ENOENT).
Protokolle unter .tools/linux-save-guest/. Ein Gast zur selben Zeit; die CPU-Zahl kommt aus ZEHOS_QEMU_SMP (scripts/test-wasm-doom-desktop.py).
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
PROGRAM = ROOT / "experiments/LinuxAbi/out/n5save/save_roundtrip"


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def toml_string(value: str) -> str:
    return '"' + value.replace("\\", "\\\\").replace('"', '\\"') + '"'


def package(key: Path, repo: Path, scratch: Path, pid: str, capabilities: list[str], exe: str) -> None:
    source = scratch / pid
    source.mkdir(parents=True)
    spec = [f"id = {toml_string(pid)}", 'version = "1.0.0"', "release = 1", 'runtime = "linux-x64-v1"', 'license = "MIT"',
            "depends = []", f'exec = ["usr/bin/{exe}"]']
    if capabilities:
        spec.append("capability = [" + ", ".join(toml_string(c) for c in capabilities) + "]")
    (source / "spec.toml").write_text("\n".join(spec) + "\n", encoding="utf-8")
    shutil.copyfile(PROGRAM, source / "datei0")
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(source / "spec.toml"), f"{source / 'datei0'}=usr/bin/{exe}"], check=True, stdout=subprocess.DEVNULL)


def start(guest, command: str, output: str | None, status: str) -> None:
    mark = guest.mark()
    begun = time.monotonic()
    guest.qmp.line(command)
    guest.wait("LINUXRUN BEGIN " + command.split()[2], 120, mark)
    if output is not None:
        guest.wait("LINUXRUN OUT " + output.encode("ascii").hex().upper(), 120, mark)
    guest.wait("LINUXRUN END " + status, 120, mark)
    print(f"{command}: {time.monotonic() - begun:.0f} s", flush=True)
    time.sleep(1)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    args = parser.parse_args()
    if not PROGRAM.exists():
        print(f"{PROGRAM} fehlt: sh experiments/LinuxAbi/build.sh n5save", file=sys.stderr)
        return 2
    tools = load("package_guest", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/linux-save-guest" / uuid.uuid4().hex[:12]
    repo = work / "seed" / "repo1"
    key = args.key.resolve()
    package(key, repo, work / "scratch", "saver", ["storage"], "save_roundtrip")
    package(key, repo, work / "scratch", "nosaver", [], "nosave_roundtrip")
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
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 2 Pakete).", 300)
        guest.pkg("install --from /data/repo1 saver", "saver 1.0.0-r1 installiert (nativ).", 300)
        guest.pkg("install --from /data/repo1 nosaver", "nosaver 1.0.0-r1 installiert (nativ).", 300)
        for lauf in (1, 2, 3):
            start(guest, "run --pkg /usr/bin/save_roundtrip", f"save ok lauf {lauf}\n", "exit 0")
        mark = guest.mark()
        guest.qmp.line("reboot")
        guest.wait("Desktop ist bereit", 240, mark)
        time.sleep(1)
        guest.login(first=False)
        guest.shell()
        start(guest, "run --pkg /usr/bin/save_roundtrip", "save ok lauf 4\n", "exit 0")
        # Ohne die Faehigkeit fehlt /save (-ENOENT): das Programm meldet NEED und endet mit 2.
        start(guest, "run --pkg /usr/bin/nosave_roundtrip", None, "exit 2")
        print(f"LINUX_SAVE_GUEST PASS 4 Laeufe mit /save, Neustart dazwischen, ohne Faehigkeit exit 2; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"LINUX_SAVE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
