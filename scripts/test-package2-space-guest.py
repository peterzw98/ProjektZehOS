#!/usr/bin/env python3
"""Gastprobe P2d: Platzpruefung mit fast voller Datenplatte und Verwerfen des frueheren Paketstands (pkg rollback-Stand).

ISO wie fuer scripts/test-package2-guest.py (oeffentlicher Teil von --key in -p:ZehOSPackageKeyPath). Die Datenplatte (qcow2 aus vvfat,
FAT16, rund 504 MiB) wird mit einer Ballastdatei bis auf --frei-mib gefuellt. Das Paket big (je Version X = --paket-mib) liegt
je Version in einem eigenen Repository (repo1..repo3, repo4 = 4X, passt nicht). Ablauf: install big r1; upgrade auf r2 (frueherer Stand r1 bleibt, belegt
Platz); upgrade auf r3 braucht X, frei ist weniger -> der fruehere Stand wird verworfen, r3 wird aktiv; upgrade auf r4 (groesser als
die ganze Platte) bricht vor dem Laden ab und r3 bleibt aktiv. Protokolle unter .tools/package2-space-guest/.
"""
import argparse
import importlib.util
from pathlib import Path
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    parser.add_argument("--paket-mib", type=int, default=8, help="Inhaltsgroesse X je Version von big")
    parser.add_argument("--frei-mib", type=float, default=21.0, help="freier Platz nach dem Seed; muss zwischen 2X und 3X liegen")
    args = parser.parse_args()
    tools, base = load("t", "test-wasm-doom-desktop.py"), load("b", "test-package2-guest.py")
    x = args.paket_mib * 1024 * 1024
    work = ROOT / ".tools/package2-space-guest" / uuid.uuid4().hex[:12]
    seed, scratch = work / "seed", work / "scratch"
    key = args.key.resolve()
    sizes = {1: x, 2: x, 3: x, 4: 4 * x}
    for generation, size in sizes.items():
        # Zufallsfreie, aber je Version verschiedene Fuellung (Hash soll sich unterscheiden); r4 ist 4X gross
        content = (f"big r{generation}\n".encode("ascii") * (size // 8 + 1))[:size]
        entry = ("big", "1.0.0", generation, [], [("usr/share/big/daten", content, False)], {})
        base.package(key, seed / f"repo{generation}", scratch / str(generation), entry)
        base.catalog(key, seed / f"repo{generation}", generation)
    (seed / "ballast").write_bytes(b"")  # Platzhalter, unten durch die echte Groesse ersetzt
    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    # Ballast so, dass nach dem Seed args.frei_mib bleiben: Plattengroesse aus vvfat (504 MiB) minus Seed minus Ballast
    used = sum(f.stat().st_size for f in seed.rglob("*") if f.is_file())
    ballast = int((504 - args.frei_mib) * 1024 * 1024) - used
    if ballast < 0:
        raise SystemExit("Seed groesser als Platte minus frei-mib")
    with open(seed / "ballast", "wb") as handle:
        handle.truncate(ballast)
    tools.create_disk(seed, vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 1 Pakete).", 300)
        guest.pkg("install --from /data/repo1 big", "big 1.0.0-r1 installiert (nativ).", 600)
        guest.pkg("update --from /data/repo2", "Katalog geladen (Generation 2, 1 Pakete).", 300)
        guest.pkg("upgrade --from /data/repo2", "big 1.0.0-r2 aktualisiert (nativ).", 600)
        guest.pkg("update --from /data/repo3", "Katalog geladen (Generation 3, 1 Pakete).", 300)
        guest.pkg("upgrade --from /data/repo3", "big 1.0.0-r3 aktualisiert (nativ).", 600)
        guest.pkg("resolve /usr/share/big/daten", "resolve usr/share/big/daten: big 1.0.0-r3", 120)
        mark = guest.mark()
        guest.pkg("update --from /data/repo4", "Katalog geladen (Generation 4, 1 Pakete).", 300)
        guest.qmp.line("pkg upgrade --from /data/repo4")
        guest.wait("Zu wenig Platz", 300, mark)
        guest.pkg("resolve /usr/share/big/daten", "resolve usr/share/big/daten: big 1.0.0-r3", 120)
        print("PACKAGE2_SPACE_GUEST PASS (r1 -> r2 -> r3 mit Verwerfen, r4 abgelehnt, r3 bleibt)", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        guest.shot("fehler")
        print(f"PACKAGE2_SPACE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
