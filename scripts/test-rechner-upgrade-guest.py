#!/usr/bin/env python3
"""Gastprobe N3-Z Punkt 2 (b): ein laufender Rechner (v2-Paket, Release r1) rechnet nach der Aktivierung von r2 weiter.

Aufbau wie test-rechner-native-guest.py (ISO mit -p:ZehOSWasm=true -p:ZehOSLinuxRun=true, Testschluessel, --build mit den
Bauausgaben rechner/ und musl/). Das Skript erzeugt aus der Bauausgabe zusaetzlich einen Release r2 (nur manifest.toml: release = 2,
gleiche Dateien) und legt zwei Testrepositories an: repo1 (Katalog Generation 1, rechner r1) und repo2 (Generation 2, rechner r2).
Im Gast:
  1. update/install rechner aus repo1, Rechner starten, 7*6= tippen (Ergebnis 42, Bild gemerkt).
  2. Fenster bleibt offen: Wechsel in die Textshell, update und upgrade aus repo2 (Marke "rechner 2.0.0-r2 aktualisiert (nativ)").
  3. Zurueck zum Desktop: dasselbe Fenster zeigt weiter 42 (Bildvergleich), "C" und 6*7= per Maus rechnen noch (wieder 42),
     7*7= ergibt eine andere Zeile. Das Upgrade beendet den Prozess nicht (keine Marke "LINUXRUN END" vor dem Schliessen).
  4. Schliessen ueber X: "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s, kein Signal.
  5. Neustart des Rechners laeuft mit r2 (Marke "LINUXRUN BEGIN", Bild, Schliessen).
Nachweis fuer "alte laufende Programme fertig" im Gast; Host-Gegenstueck: PackageService2Tests.OpenHandleOfOldChain....
Protokolle unter .tools/rechner-upgrade-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (1 und 4).
"""
import argparse
import importlib.util
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def release2(build: Path, target: Path) -> Path:
    """Kopie der Bauausgabe mit release = 2 (Dateien unveraendert)."""
    shutil.copytree(build, target)
    manifest = target / "manifest.toml"
    text = manifest.read_text(encoding="utf-8")
    changed = re.sub(r"(?m)^release = 1$", "release = 2", text)
    if changed == text:
        raise RuntimeError("release = 1 nicht im Manifest")
    manifest.write_text(changed, encoding="utf-8")
    return target


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True)
    parser.add_argument("--build", type=Path, required=True, help="Ordner mit rechner/ und musl/")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    args = parser.parse_args()
    native = load("rechner_native_guest", "test-rechner-native-guest.py")
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    work = ROOT / ".tools/rechner-upgrade-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    build = args.build.resolve()
    build2 = work / "build2"
    build2.mkdir(parents=True)
    shutil.copytree(build / "musl", build2 / "musl")
    release2(build / "rechner", build2 / "rechner")
    for number, source, generation in ((1, build, 1), (2, build2, 2)):
        repo = work / "seed" / f"repo{number}"
        for pid in ("musl", "rechner"):
            native.package(key, repo, source, pid)
        subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                        "--generation", str(generation)], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 2 Pakete).", 300)
        guest.pkg("install --from /data/repo1 rechner", "rechner 2.0.0-r1 installiert (nativ, mit musl 1.2.6-r3).", 300)
        guest.desktop()

        mark, layout = native.start(guest, "Rechner")
        native.click_keys(guest, layout, "7*6=")
        before = native.snapshot(guest, layout, "rechner-r1-42")
        # Gegenprobe der Auswertung: eine andere Rechnung zeigt eine andere Zeile.
        native.click_keys(guest, layout, "C")
        native.click_keys(guest, layout, "7*7=")
        if native.snapshot(guest, layout, "rechner-r1-49") == before:
            raise RuntimeError("Anzeige reagiert nicht (7*7= wie 7*6=)")
        native.click_keys(guest, layout, "C")
        native.click_keys(guest, layout, "7*6=")
        if native.snapshot(guest, layout, "rechner-r1-42b") != before:
            raise RuntimeError("7*6= vor dem Upgrade nicht reproduzierbar")
        guest.log("r1 laeuft, zeigt 42")

        # Upgrade bei offenem Fenster.
        guest.shell()
        guest.pkg("update --from /data/repo2", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 2, 2 Pakete).", 300)
        guest.pkg("upgrade --from /data/repo2", "rechner 2.0.0-r2 aktualisiert (nativ).", 300)
        guest.log("r2 aktiviert")
        guest.desktop()
        time.sleep(2)
        if "LINUXRUN END" in (vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]:
            raise RuntimeError("Der laufende Rechner wurde durch das Upgrade beendet")
        if native.snapshot(guest, layout, "rechner-nach-upgrade") != before:
            raise RuntimeError("Anzeige des laufenden Rechners nach dem Upgrade geaendert")
        native.click_keys(guest, layout, "C")
        native.click_keys(guest, layout, "6*7=")
        if native.snapshot(guest, layout, "rechner-nach-upgrade-6x7") != before:
            raise RuntimeError("Alter Rechner rechnet nach dem Upgrade nicht mehr (6*7= != 42)")
        native.click_keys(guest, layout, "C")
        native.click_keys(guest, layout, "7*7=")
        if native.snapshot(guest, layout, "rechner-nach-upgrade-7x7") == before:
            raise RuntimeError("Alter Rechner reagiert nach dem Upgrade nicht (7*7= wie 42)")
        guest.log("alter Rechner rechnet nach der Aktivierung weiter")
        seconds = native.close_window(guest, layout, mark)
        guest.log(f"alter Rechner ueber X beendet (exit 0, {seconds:.1f} s)")

        mark, layout = native.start(guest, "Rechner")
        seconds = native.close_window(guest, layout, mark)
        guest.log(f"Neustart mit r2 ueber X beendet (exit 0, {seconds:.1f} s)")
        print(f"RECHNER_UPGRADE_GUEST PASS; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration) as error:
        if guest.qmp:
            guest.shot("fehler")
        print(f"RECHNER_UPGRADE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
