#!/usr/bin/env python3
"""Gastprobe N7-home: dauerhaftes ~/.<paket> und ~/Downloads eines nativen Programms (Paket v2 mit capability=files) unter QEMU.

ISO wie scripts/test-linux-save.py (-p:ZehOSLinuxRun=true -p:ZehOSWasm=true, oeffentlicher Testschluessel in -p:ZehOSPackageKeyPath).
Das Programm kommt aus experiments/LinuxAbi (Satz n7home, build.sh mit musl-gcc). Frische Datenplatte (qcow2 aus vvfat, vorhandene Images
werden nicht gelesen) mit Paket "homer" (capability=files) und "nohomer" (dasselbe Programm ohne die Faehigkeit).
Ablauf nach der Anmeldung des Testkontos:
  1. homer zweimal "run --pkg /usr/bin/home_roundtrip .homer" -> "home ok lauf 1", "lauf 2" (Zaehler in ~/.homer ueberlebt Laeufe,
     ~/notiz nicht; mkdir-Sperre, rename, EXDEV und EBUSY prueft das Programm selbst);
  2. nohomer "run --pkg /usr/bin/nohome_roundtrip .nohomer" -> "home aus" (HOME=/, kein /home);
  3. Neustart, Anmeldung, homer -> "lauf 3";
  4. nach dem Ausschalten mit mtools auf einer Rohkopie der Platte: home/<konto>/.homer/zaehler = 3, Downloads/lauf1-3.txt da,
     kein .nohomer, keine notiz.
Review #862, Befund 21: Nach jedem Lauf wartet die Probe auf die Zeile der Rechtezuordnung und kopiert danach Downloads/lauf1.txt mit
cp (Dateidienst mit Rechtepruefung) nach ~/sichtbar.txt; Schritt 4 verlangt die Kopie auf der Platte.
Protokolle unter .tools/linux-home-guest/. Ein Gast zur selben Zeit; die CPU-Zahl kommt aus ZEHOS_QEMU_SMP (scripts/test-wasm-doom-desktop.py).
"""
import argparse
import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
PROGRAM = ROOT / "experiments/LinuxAbi/out/n7home/home_roundtrip"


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


def mtools_check(image: Path, raw: Path, user: str) -> None:
    """Liest die Platte nach dem Ausschalten (Rohkopie, Partition ab Sektor 63 wie bei vvfat)."""
    subprocess.run(["qemu-img", "convert", "-O", "raw", str(image), str(raw)], check=True)
    target = f"{raw}@@{63 * 512}"

    def run(*command: str) -> str:
        done = subprocess.run(list(command), capture_output=True, text=True, env={**os.environ, "MTOOLS_SKIP_CHECK": "1"})
        return done.stdout if done.returncode == 0 else ""

    home = f"::/home/{user}"
    counter = run("mtype", "-i", target, f"{home}/.homer/zaehler").strip()
    if counter != "3":
        raise RuntimeError(f"Platte: .homer/zaehler = {counter!r}, erwartet 3")
    listing = run("mdir", "-b", "-i", target, f"{home}/Downloads/")
    for lauf in (1, 2, 3):
        if f"lauf{lauf}.txt" not in listing.lower():
            raise RuntimeError(f"Platte: Downloads/lauf{lauf}.txt fehlt: {listing!r}")
    rest = run("mdir", "-b", "-a", "-i", target, f"{home}/").lower()
    if ".nohomer" in rest or "notiz" in rest or ".homer" not in rest:
        raise RuntimeError(f"Platte: Home unerwartet: {rest!r}")
    if "sichtbar.txt" not in rest:
        raise RuntimeError(f"Platte: Kopie des Downloads fehlt (cp über den Dateidienst gescheitert, Rechtezuordnung?): {rest!r}")
    print(f"Platte: .homer/zaehler=3, Downloads lauf1-3.txt, kein .nohomer, keine notiz", flush=True)


def shutdown(guest, vm) -> None:
    guest.qmp.text("shutdown")
    try:
        guest.qmp.tap("ret")
    except ConnectionError:
        pass  # QEMU kann zwischen Enter-Druck und -Loslassen enden; vm.wait prueft den Exitcode.
    try:
        if vm.wait(120) != 0:
            raise RuntimeError(f"QEMU endete mit Exitcode {vm.returncode}")
    except subprocess.TimeoutExpired as error:
        raise RuntimeError("Gast schaltet nicht aus") from error


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    args = parser.parse_args()
    if not PROGRAM.exists():
        print(f"{PROGRAM} fehlt: sh experiments/LinuxAbi/build.sh n7home", file=sys.stderr)
        return 2
    tools = load("package_guest", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/linux-home-guest" / uuid.uuid4().hex[:12]
    repo = work / "seed" / "repo1"
    key = args.key.resolve()
    package(key, repo, work / "scratch", "homer", ["files"], "home_roundtrip")
    package(key, repo, work / "scratch", "nohomer", [], "nohome_roundtrip")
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
        guest.pkg("install --from /data/repo1 homer", "homer 1.0.0-r1 installiert (nativ).", 300)
        guest.pkg("install --from /data/repo1 nohomer", "nohomer 1.0.0-r1 installiert (nativ).", 300)
        for lauf in (1, 2):
            mark = guest.mark()
            start(guest, "run --pkg /usr/bin/home_roundtrip .homer", f"home ok lauf {lauf}\n", "exit 0")
            guest.wait("LINUXRUN HOME /home/" + tools.TEST_USER, 5, mark)
            # Review #862, Befund 21: Nach dem Lauf ordnet der Kernel die neuen Dateien dem Konto zu, sonst zeigt der Dateidienst sie nicht.
            guest.wait(f"in Downloads dem Konto {tools.TEST_USER} zugeordnet.", 30, mark)
        # Der Dateidienst lässt den Benutzer den Download lesen: cp gelingt nur mit Rechtezuordnung. Die Kopie prüft mtools_check.
        home = f"/data/home/{tools.TEST_USER}"
        guest.qmp.line(f"cp {home}/Downloads/lauf1.txt {home}/sichtbar.txt")
        time.sleep(2)
        start(guest, "run --pkg /usr/bin/nohome_roundtrip .nohomer", "home aus\n", "exit 0")
        mark = guest.mark()
        guest.qmp.line("reboot")
        guest.wait("Desktop ist bereit", 240, mark)
        time.sleep(1)
        guest.login(first=False)
        guest.shell()
        start(guest, "run --pkg /usr/bin/home_roundtrip .homer", "home ok lauf 3\n", "exit 0")
        mark = guest.mark()
        shutdown(guest, vm)
        mtools_check(vm_dir / "data.qcow2", work / "data.raw", tools.TEST_USER)
        (work / "data.raw").unlink()
        print(f"LINUX_HOME_GUEST PASS 3 Laeufe mit Home, Neustart dazwischen, ohne Faehigkeit HOME=/, Platte geprueft; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        if vm.poll() is None:
            guest.shot("fehler")
        print(f"LINUX_HOME_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
