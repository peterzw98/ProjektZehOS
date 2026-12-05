#!/usr/bin/env python3
"""Gastprobe Review #862 (Nachreview a7f0cffdc), Befund 3: Rücknahme von Freigaben in ~/Downloads ueberlebt Neustart und Aushaengen.

Prueft die Kernel-Verdrahtung end to end (DirectoryFileStore.NameChanged -> FileAccessControl.Revoke -> Kernel.ProcessLinuxRevocations,
PreparePowerAction, CosmosStorageService.BeforeUnmount): Hosttests sehen sie nicht, denn alles steht unter ZEHOS_LINUX_RUN.
Baut auf scripts/test-linux-home.py auf (ISO mit Testschluessel, Paket "homer" mit capability=files, frische Datenplatte); das Programm ist
experiments/LinuxAbi/src/n7home/home_revoke.c (build.sh n7home). Konto "tester" ist der Eigentuemer (Administrator der Ersteinrichtung),
"bob" ein Nicht-Administrator.
Die Shell zeigt ihre Ausgabe nur am Bildschirm, seriell steht von cat/ls/cp nichts. Gelesen wird deshalb ueber cp und ls mit Umleitung in
das Home des lesenden Kontos; das Ergebnis liegt als Datei auf der Platte und wird am Ende mit mtools geprueft (Datei fehlt = abgelehnt).
Ablauf:
  1. tester: Programm legt Downloads/shared.txt ("alt") an (die Probe legt die Datei nicht selbst an: Downloads entsteht erst beim Lauf);
     tester gibt Home, Downloads und die Datei fuer bob lesend frei. VORBEDINGUNG: bob kopiert die Datei und listet Downloads (kopie-vorher
     muss "alt" enthalten, liste-vorher "shared.txt"), sonst FAIL.
  2. Das Programm ersetzt die Datei ("privat"), sofort danach "reboot" ohne die 500 ms der Hauptschleife abzuwarten.
  3. Nach dem Neustart: bob darf die Datei nicht lesen (kopie-nachher fehlt) und sieht sie nicht in der Liste; tester liest "privat".
  4. Zweites Szenario (BeforeUnmount): tester gibt die neue Datei erneut frei, bob liest sie (Vorbedingung), das Programm ersetzt sie
     ("privat2"), dann "disk unmount" und "reboot" (nach dem Aushaengen sind die Konten bis zum Neustart gesperrt, ein erneutes
     "disk mount" mit Anmeldung ist deshalb nicht erreichbar); danach darf bob wieder nicht lesen.
  5. "shutdown", mtools auf einer Rohkopie der Platte; im seriellen Protokoll weder Panic, CPU EXCEPTION, Error Storage noch
     "Energieaktion abgebrochen".
Grenze: Ob die Rücknahme die Hauptschleife (ca. 500 ms) oder der Energiepfad speichert, entscheidet die Tippzeit; die Probe nennt die Zeile
"Rechteeintraege in Downloads zurueckgenommen", die nur die Hauptschleife schreibt. Der Abbruchpfad bei Speicherfehler ist nicht abgedeckt.
Aufruf: python3 scripts/test-linux-home-revoke-guest.py --iso <iso> --key <pem>; vorher sh experiments/LinuxAbi/build.sh n7home.
Protokolle unter .tools/linux-home-revoke-guest/. Ein Gast zur selben Zeit; CPU-Zahl aus ZEHOS_QEMU_SMP (scripts/test-wasm-doom-desktop.py).
"""
import argparse
import importlib.util
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
PROGRAM = ROOT / "experiments/LinuxAbi/out/n7home/home_revoke"
OTHER = "bob"
FORBIDDEN = ["Panic", "CPU EXCEPTION", "Error Storage", "Energieaktion abgebrochen"]


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def command(guest, line: str, wait: float = 2.0) -> None:
    guest.qmp.line(line)
    time.sleep(wait)


def login_as(guest, tools, name: str) -> None:
    """Meldet die Textshell-Sitzung um; die Kennwortberechnung (PBKDF2) laeuft im Hintergrund."""
    mark = guest.mark()
    guest.qmp.line(f"login {name}")
    time.sleep(1)
    guest.qmp.line(tools.TEST_PASSWORD)
    guest.wait("Benutzer angemeldet.", 120, mark)
    time.sleep(1)


def run_replace(guest, text: str) -> None:
    """Startet das Programm und meldet die Marke seines Endes; kein Warten danach (der Aufrufer tippt sofort weiter)."""
    mark = guest.mark()
    guest.qmp.line(f"run --pkg /usr/bin/home_revoke replace {text}")
    guest.wait("LINUXRUN OUT " + "replace ok\n".encode("ascii").hex().upper(), 120, mark)
    guest.wait("LINUXRUN END exit 0", 60, mark)


def mtools_read(raw: Path, path: str) -> str | None:
    done = subprocess.run(["mtype", "-i", f"{raw}@@{63 * 512}", f"::/{path}"], capture_output=True, text=True,
                          env={**os.environ, "MTOOLS_SKIP_CHECK": "1"})
    return done.stdout if done.returncode == 0 else None


def mtools_check(image: Path, raw: Path, user: str) -> None:
    """Prueft die Ergebnisdateien der Probe nach dem Ausschalten (Rohkopie, Partition ab Sektor 63 wie bei vvfat)."""
    subprocess.run(["qemu-img", "convert", "-O", "raw", str(image), str(raw)], check=True)
    bob, owner = f"home/{OTHER}", f"home/{user}"

    def read(path: str) -> str | None:
        content = mtools_read(raw, path)
        return None if content is None else content.strip()

    def must(path: str, expected: str, why: str) -> None:
        got = read(path)
        if got != expected:
            raise RuntimeError(f"Platte: {path} = {got!r}, erwartet {expected!r} ({why})")

    def denied(path: str, secret: str, why: str) -> None:
        got = read(path)
        if got is not None and secret in got:
            raise RuntimeError(f"Platte: {path} = {got!r}: {OTHER} hat die ersetzte Datei gelesen ({why})")

    # Vorbedingungen: ohne sie waere "abgelehnt" nach dem Neustart nichts wert.
    must(f"{bob}/kopie-vorher.txt", "alt", "Vorbedingung: bob liest die freigegebene Datei vor dem Ersetzen nicht")
    if "shared.txt" not in (read(f"{bob}/liste-vorher.txt") or ""):
        raise RuntimeError("Platte: liste-vorher.txt zeigt shared.txt nicht (Vorbedingung)")
    must(f"{bob}/kopie2-vorher.txt", "privat", "Vorbedingung des zweiten Szenarios: bob liest die neu freigegebene Datei nicht")
    # Szenario 1: Neustart direkt nach dem Ersetzen.
    denied(f"{bob}/kopie-nachher.txt", "privat", "Rücknahme ging beim Neustart verloren")
    if "shared.txt" in (read(f"{bob}/liste-nachher.txt") or ""):
        raise RuntimeError("Platte: liste-nachher.txt zeigt shared.txt trotz Rücknahme")
    must(f"{owner}/kopie-eigner.txt", "privat", "tester liest den neuen Inhalt nicht")
    # Szenario 2: Aushaengen, dann Neustart.
    denied(f"{bob}/kopie2-nachher.txt", "privat2", "Rücknahme ging beim Aushaengen verloren (BeforeUnmount)")
    if "shared.txt" in (read(f"{bob}/liste2-nachher.txt") or ""):
        raise RuntimeError("Platte: liste2-nachher.txt zeigt shared.txt trotz Rücknahme nach dem Aushaengen")
    must(f"{owner}/Downloads/shared.txt", "privat2", "Eigentuemer-Datei hat nicht den neuen Inhalt")
    print("Platte: Vorbedingungen erfuellt (bob las alt und privat), danach keine Kopie und kein Listeneintrag von bob, Eigentuemer sieht privat2", flush=True)


def serial_check(log: str) -> None:
    for text in FORBIDDEN:
        if text in log:
            raise RuntimeError(f"Serielles Protokoll enthaelt '{text}'")
    lines = [line for line in log.splitlines() if "Rechteeintraege in Downloads zurueckgenommen" in line]
    print("Serielle Zeilen 'Rechteeintraege in Downloads zurueckgenommen' (nur Hauptschleife): "
          + (" | ".join(lines) if lines else "keine (Rücknahme lief ueber den Energiepfad oder BeforeUnmount)"), flush=True)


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
    home = load("linux_home", "test-linux-home.py")
    home.PROGRAM = PROGRAM
    work = ROOT / ".tools/linux-home-revoke-guest" / uuid.uuid4().hex[:12]
    repo = work / "seed" / "repo1"
    key = args.key.resolve()
    home.package(key, repo, work / "scratch", "homer", ["files"], "home_revoke")
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic())
    owner = tools.TEST_USER
    downloads = f"/data/home/{owner}/Downloads"
    shared = f"{downloads}/shared.txt"
    bob = f"/data/home/{OTHER}"

    def read_as_bob(suffix: str) -> None:
        login_as(guest, tools, OTHER)
        command(guest, f"ls {downloads} > {bob}/liste{suffix}.txt")
        command(guest, f"cp {shared} {bob}/kopie{suffix}.txt")
        login_as(guest, tools, owner)

    def share() -> None:
        # Lesen einer Datei im fremden Home braucht Leserechte auch auf den Ordnern darueber (docs/handbuch/BEDIENUNG.md).
        for path in (f"/data/home/{owner}", downloads, shared):
            command(guest, f"grant {path} {OTHER} r")

    def reboot_and_wait() -> None:
        mark = guest.mark()
        guest.qmp.line("reboot")
        guest.wait("Desktop ist bereit", 240, mark)
        time.sleep(1)
        guest.login(first=False)
        guest.shell()

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        guest.pkg("native update --from /data/repo1", "Katalog v2 geladen (Generation 1, 1 Pakete).", 300)
        guest.pkg("native install --from /data/repo1 homer", "v2 installiert: homer 1.0.0-r1.", 300)
        # Zweites Konto (Nicht-Administrator, dasselbe Testkennwort); "user add" fragt das Kennwort verdeckt ab.
        command(guest, f"user add {OTHER} user", 1)
        command(guest, tools.TEST_PASSWORD, 3)

        # 1. Datei anlegen lassen (Zuordnung zum Konto nach dem Ende), freigeben, Vorbedingung
        mark = guest.mark()
        guest.qmp.line("run --pkg /usr/bin/home_revoke seed alt")
        guest.wait("LINUXRUN END exit 0", 120, mark)
        guest.wait(f"in Downloads dem Konto {owner} zugeordnet.", 30, mark)
        share()
        read_as_bob("-vorher")
        print("Vorbedingung gesendet: bob liest die freigegebene Datei (Pruefung auf der Platte am Ende)", flush=True)

        # 2. Ersetzen und sofort neu starten
        run_replace(guest, "privat")
        reboot_and_wait()
        print("Neustart nach Ersetzen ohne Abbruch", flush=True)

        # 3. bob darf nicht mehr lesen, der Eigentuemer sieht den neuen Inhalt
        read_as_bob("-nachher")
        command(guest, f"cp {shared} /data/home/{owner}/kopie-eigner.txt")

        # 4. zweites Szenario: Aushaengen statt Neustart
        share()
        read_as_bob("2-vorher")
        run_replace(guest, "privat2")
        mark = guest.mark()
        guest.qmp.line("disk unmount")
        guest.wait("Befehl: disk unmount", 20, mark)
        time.sleep(2)
        reboot_and_wait()
        read_as_bob("2-nachher")

        # 5. Ausschalten und Platte pruefen
        try:
            guest.qmp.line("shutdown")
        except ConnectionError:
            pass  # QEMU kann schon zwischen Enter-Druck und -Loslassen enden
        try:
            vm.wait(120)
        except subprocess.TimeoutExpired as error:
            raise RuntimeError("Gast schaltet nicht aus") from error
        serial_check((vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace"))
        mtools_check(vm_dir / "data.qcow2", work / "data.raw", owner)
        (work / "data.raw").unlink()
        print(f"LINUX_HOME_REVOKE_GUEST PASS Freigabe nach Ersetzen+Neustart und Ersetzen+Aushaengen+Neustart zurueckgenommen; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        if vm.poll() is None:
            guest.shot("fehler")
        print(f"LINUX_HOME_REVOKE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
