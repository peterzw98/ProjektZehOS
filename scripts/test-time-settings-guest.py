#!/usr/bin/env python3
"""Gastpruefung der Einstellungsseite "Datum & Zeit" (Bedienbarkeit S4) unter QEMU auf einer Wegwerfkopie der Datenplatte.

Ablauf (normales ISO, QEMU-Usernetz mit Internetzugang des Hosts): Ersteinrichtung des Administrators, Einstellungen > Datum & Zeit,
Zeitserver auf de.pool.ntp.org setzen, "Jetzt abgleichen" (Enter im Feld); herunterfahren. Gespeichert wird der Server nur nach
erfolgreichem Abgleich, deshalb belegt timeServer=de.pool.ntp.org in .zehos-network.conf den Abgleich; die Adresswahl bleibt dhcp=true.
Bildschirmfotos bleiben unter .tools/time-guest/<zufaellig>/ liegen und werden von Hand angesehen. Nur QEMU; VMware ist nicht geprueft.
"""
import argparse
import importlib.util
from pathlib import Path
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("konto_guest", ROOT / "scripts/test-konto-guest.py")
konto = importlib.util.module_from_spec(spec)
spec.loader.exec_module(konto)
base, tools = konto.base, konto.tools

SERVER = "de.pool.ntp.org"
# Seitenleiste eines Administrators (Zeilen 40 px bei 16x32-Schrift, erster Eintrag bei 178): System, Konto, Anzeige, Personalisierung,
# Bedienhilfen, Desktop & Leiste, Ton, Netzwerk, Datum & Zeit. Seiten anderer Pakete, die spaeter sichtbar werden, verschieben den Eintrag.
TIME_Y = 178 + 8 * 40


class TimeRun(konto.KontoRun):
    def run(self) -> None:
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.guest.login(first=True)
        self.park_pointer()
        self.settle("arbeitsflaeche")
        self.guest.launch("Einstellungen")
        time.sleep(3)
        self.click(500, TIME_Y)
        time.sleep(1)
        self.screen("zeit-geoeffnet")
        self.guest.qmp.tap("tab")  # Fokus von der Seitenleiste auf das Feld Zeitserver
        self.guest.qmp.tap("ctrl", "a")
        self.guest.qmp.text(SERVER)
        time.sleep(0.5)
        self.screen("zeit-server-eingetragen")
        self.guest.qmp.tap("ret")  # Submitted = Jetzt abgleichen
        time.sleep(10)
        self.screen("zeit-abgeglichen")
        self.shutdown()


def conf(disk: Path) -> str:
    """Neben der Kontendatei: im alten Layout im Wurzelverzeichnis, im neuen unter etc/zehos."""
    failures = []
    for name in ("etc/zehos/.zehos-network.conf", ".zehos-network.conf"):
        result = konto.fetch(disk, name)
        if result.returncode == 0:
            return (disk.parent / "fetch.bin").read_text()
        failures.append(name + ": " + (result.stdout + result.stderr).strip())
    raise AssertionError(".zehos-network.conf fehlt: " + "; ".join(failures))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--accel", choices=["tcg", "kvm"], default="kvm")
    parser.add_argument("--boot-timeout", type=float, default=300)
    args = parser.parse_args()
    work = ROOT / ".tools/time-guest" / uuid.uuid4().hex[:12]
    (work / "seed").mkdir(parents=True)
    (work / "seed" / "leer.txt").write_text("x")
    disk = work / "data.qcow2"
    tools.create_disk(work / "seed", disk)
    run = TimeRun(work, lambda port: tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None),
                  args.boot_timeout, base.relogin_timeout(args.accel))
    try:
        run.run()
        run.stop()
        errors = base.unexpected_errors(run.serial(), False)
        text = conf(disk)
        print("Datei nach dem Lauf:\n" + text, flush=True)
        if "timeServer=" + SERVER + "\n" not in text:
            raise AssertionError("Zeitserver nicht gespeichert (Abgleich fehlgeschlagen?)")
        if "dhcp=true\n" not in text:
            raise AssertionError("Adresswahl veraendert")
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        print("Zeit-Gastlauf bestanden", flush=True)
    except BaseException:
        run.failed()
        raise
    finally:
        run.stop()
        print(f"Bilder und Log: {work}", flush=True)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (AssertionError, TimeoutError, RuntimeError) as error:
        sys.exit(f"FEHLSCHLAG: {error}")
