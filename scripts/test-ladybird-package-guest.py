#!/usr/bin/env python3
"""Installiert und entfernt den lokalen Ladybird-Paketsatz in einer frischen QEMU-Datenplatte."""

import argparse
import importlib.util
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import time


ROOT = Path(__file__).resolve().parents[1]
PACKAGES = ("ladybird", "ladybird-libs", "icu-data", "fonts-dejavu",
            "musl", "libcxx", "libcurl", "openssl", "ca-certificates")
JS = "/usr/lib/ladybird/bin/js"
PACKAGE_PATHS = {
    JS: "ladybird",
    "/usr/lib/ladybird/bin/Hub": "ladybird",
    "/usr/lib/ladybird/share/Lagom/themes/Default.ini": "ladybird-libs",
    "/usr/lib/ladybird/share/Lagom/icu/icudt78l.dat": "icu-data",
    "/etc/fonts/fonts.conf": "fonts-dejavu",
}


def load_tools():
    spec = importlib.util.spec_from_file_location("ladybird_guest_tools", ROOT / "scripts/test-wasm-doom-desktop.py")
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    return tools


def check_packages(guest, command: str, main: tuple[str, ...], expected: tuple[str, ...], verb: str = "installiert") -> None:
    """Fuehrt "pkg <command>" aus und prueft die vollstaendige Ergebniszeile streng.

    Form: "<angefordert> <verb> (nativ[, mit <Abhaengigkeiten>])." (entfernt: ohne Abhaengigkeiten und Versionen). main sind die
    angeforderten ids (bei "entfernt" ordinal sortiert, wie die Shell sie ausgibt), expected alle Pakete der Zeile (main + mit).
    """
    mark = guest.mark()
    ids = sorted(main, key=lambda name: name.encode("utf-8")) if verb == "entfernt" else list(main)
    # Installiert: "id version, ..." (Leerzeichen nach der id); entfernt: nur ids, bei mehreren "id, ..." ohne Version.
    prefix = ids[0] + (", " if verb == "entfernt" and len(ids) > 1 else " ")
    guest.pkg(command, prefix)
    serial = guest.work / "serial.log"
    pattern = re.compile(rf"^(?P<main>.+) {verb} \(nativ(, mit (?P<with>.+))?\)\.$")
    deadline = time.monotonic() + 15
    while True:
        log = serial.read_text(encoding="utf-8", errors="replace")[mark:]
        # guest.pkg wartet auf den Zeilenanfang, waehrend die serielle Zeile noch geschrieben werden kann.
        complete = log.rpartition("\n")[0]
        line = next((line[line.index("PKG ") + 4:] for line in complete.splitlines()
                     if ("PKG " + prefix) in line), None)
        if line is not None:
            break
        if time.monotonic() >= deadline:
            raise RuntimeError(f"Keine vollständige Paketzeile nach {command}: PKG {prefix}")
        time.sleep(0.1)
    found = pattern.match(line.strip())
    if found is None:
        raise RuntimeError(f"Unerwartete Paketzeile nach {command}: {line}")
    main_names = [entry.split(" ", 1)[0] for entry in found.group("main").split(", ")]
    with_names = [entry.split(" ", 1)[0] for entry in found.group("with").split(", ")] if found.group("with") else []
    if main_names != ids or set(main_names + with_names) != set(expected) or len(main_names + with_names) != len(expected):
        raise RuntimeError(f"Unerwartete Pakete nach {command}: {line}")


def create_disk(repo: Path, disk: Path) -> None:
    # Katalog und installierte Kopie müssen gemeinsam auf die FAT32-Platte passen.
    byte_count = sum(path.stat().st_size for path in repo.rglob("*") if path.is_file())
    free_mib = (byte_count + (1 << 20) - 1) // (1 << 20) + 128
    bundle = disk.with_suffix(".tar")
    try:
        with tarfile.open(bundle, "x") as archive:
            for path in sorted(repo.iterdir()):
                archive.add(path, arcname=path.name)
        subprocess.run(
            [sys.executable, str(ROOT / "scripts/linux-root-disk.py"), str(bundle), str(disk),
             "--dest", "testrepo", "--free-mib", str(free_mib), "--work", str(disk.parent)],
            check=True,
        )
    finally:
        bundle.unlink(missing_ok=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True, help="Test-ISO mit dem öffentlichen Testschlüssel")
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True, help="Neues Arbeitsverzeichnis")
    parser.add_argument("--accel", choices=("kvm", "tcg", "whpx"), default="kvm")
    args = parser.parse_args()
    work = args.work.resolve()
    if not (args.repo / "catalog2").is_file() or not (args.repo / "catalog2.sig").is_file():
        parser.error("--repo muss einen signierten Format-2-Katalog enthalten")
    if work.is_relative_to(args.repo.resolve()):
        parser.error("--work darf nicht im Testrepo liegen")
    work.mkdir(parents=True)
    vm_dir = work / "vm"
    vm_dir.mkdir()
    disk = vm_dir / "data.qcow2"
    tools = load_tools()
    create_disk(args.repo, disk)
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), disk, vm_dir, port, args.accel, None, memory="2048M")
    guest = tools.Guest(vm_dir, port, "", time.monotonic())
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/testrepo", f"keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, {len(PACKAGES)} Pakete).")
        check_packages(guest, "install --from /data/testrepo ladybird", ("ladybird",), PACKAGES)
        for path, package in PACKAGE_PATHS.items():
            guest.pkg(f"resolve {path}", f"resolve {path[1:]}: {package} ")
        check_packages(guest, "remove ladybird", ("ladybird",), ("ladybird",), "entfernt")
        check_packages(guest, "remove --unused", PACKAGES[1:], PACKAGES[1:], "entfernt")
        guest.pkg(f"resolve {JS}", "resolve: Nicht im Paketbestand")
        guest.pkg("remove --unused", "Nichts zu tun (nativ).")
        print(f"LADYBIRD_PACKAGE_GUEST PASS. Protokolle: {work}", flush=True)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    raise SystemExit(main())
