#!/usr/bin/env python3
"""Gastpruefung der Einstellungsseite "Netzwerk" (Bedienbarkeit S3) unter QEMU auf einer Wegwerfkopie der Datenplatte.

Ablauf (normales ISO, QEMU-Usernetz 10.0.2.0/24): Ersteinrichtung des Administrators, Einstellungen > Netzwerk, DHCP abwaehlen,
feste Adresse 10.0.2.50 eintragen, Uebernehmen; herunterfahren, .zehos-network.conf auf der Platte pruefen. Zweiter Start auf derselben
Platte: die Netzwerkautomatik setzt die gespeicherte Adresse (serielle Zeile "NET Statische IPv4-Konfiguration gesetzt: 10.0.2.50"),
die Seite zeigt sie; zurueck auf DHCP, herunterfahren, die Datei sagt dhcp=true. Bildschirmfotos bleiben unter
.tools/network-guest/<zufaellig>/ liegen und werden von Hand angesehen. Nur QEMU; VMware ist nicht geprueft.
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

STATIC = ("10.0.2.50", "255.255.255.0", "10.0.2.2", "10.0.2.3")
# Seitenleiste eines Administrators (Zeilen 40 px bei 16x32-Schrift, erster Eintrag bei 178): System, Konto, Anzeige, Personalisierung,
# Bedienhilfen, Desktop & Leiste, Ton, Netzwerk, Datum & Zeit. Seiten anderer Pakete, die spaeter sichtbar werden, verschieben den Eintrag.
NETWORK_Y = 178 + 7 * 40


class NetworkRun(konto.KontoRun):
    def open_network(self, shot: str) -> None:
        self.guest.launch("Einstellungen")
        time.sleep(3)
        self.click(500, NETWORK_Y)
        time.sleep(1)
        self.screen(shot)

    def first_boot(self) -> None:
        self.boot("Desktop ist bereit")
        time.sleep(1)
        self.guest.login(first=True)
        self.park_pointer()
        self.settle("arbeitsflaeche")
        self.open_network("netzwerk-dhcp")
        self.guest.qmp.tap("tab")  # Fokus von der Seitenleiste auf das Kaestchen
        self.guest.qmp.tap("spc")  # DHCP abwaehlen
        time.sleep(0.5)
        for value in STATIC:
            self.guest.qmp.tap("tab")
            self.guest.qmp.tap("ctrl", "a")
            self.guest.qmp.text(value)
            time.sleep(0.3)
        self.screen("netzwerk-fest-eingetragen")
        self.guest.qmp.tap("ret")  # Submitted im DNS-Feld = Uebernehmen
        time.sleep(5)
        self.screen("netzwerk-fest-uebernommen")
        self.shutdown()

    def second_boot(self) -> None:
        mark = 0
        self.boot("Desktop ist bereit")
        self.guest.wait("NET Statische IPv4-Konfiguration gesetzt: " + STATIC[0], 60, mark)
        time.sleep(2)
        self.desktop_login(1034, konto.PASSWORD)  # Anmeldebildschirm: Konto links unten waehlen, dann Kennwort
        self.open_network("netzwerk-nach-neustart")
        self.guest.qmp.tap("tab")
        self.guest.qmp.tap("spc")  # DHCP wieder an
        time.sleep(0.5)
        self.screen("netzwerk-dhcp-gewaehlt")
        # Kaestchen -> (Felder gesperrt) -> Uebernehmen
        self.guest.qmp.tap("tab")
        self.guest.qmp.tap("spc")
        time.sleep(15)
        self.screen("netzwerk-dhcp-uebernommen")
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
    work = ROOT / ".tools/network-guest" / uuid.uuid4().hex[:12]
    (work / "seed").mkdir(parents=True)
    (work / "seed" / "leer.txt").write_text("x")
    disk = work / "data.qcow2"
    tools.create_disk(work / "seed", disk)
    run = NetworkRun(work, lambda port: tools.start_qemu(args.iso.resolve(), disk, work, port, args.accel, None),
                     args.boot_timeout, base.relogin_timeout(args.accel))
    try:
        run.first_boot()
        run.stop()
        errors = base.unexpected_errors(run.serial(), False)
        text = conf(disk)
        print("Datei nach Lauf 1:\n" + text, flush=True)
        expected = "dhcp=false\naddress={}\nmask={}\ngateway={}\ndns={}\n".format(*STATIC)
        if expected not in text:
            raise AssertionError("Feste Adresse nicht gespeichert")
        work2 = work / "neustart"
        work2.mkdir()
        run = NetworkRun(work2, lambda port: tools.start_qemu(args.iso.resolve(), disk, work2, port, args.accel, None),
                         args.boot_timeout, base.relogin_timeout(args.accel))
        run.second_boot()
        run.stop()
        errors += base.unexpected_errors(run.serial(), False)
        text = conf(disk)
        print("Datei nach Lauf 2:\n" + text, flush=True)
        if "dhcp=true\n" not in text or "address=" in text:
            raise AssertionError("Rueckkehr zu DHCP nicht gespeichert")
        if errors:
            raise AssertionError("Error-Zeilen im seriellen Protokoll:\n" + "\n".join(errors))
        print("Netzwerk-Gastlauf bestanden", flush=True)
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
