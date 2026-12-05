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
  1. tester: Programm legt Downloads/shared.txt ("alt") an (die Probe legt die Datei nicht selbst an: Downloads entsteht erst beim Lauf),
     dann ein Neustart (auch das Anlegen ist vorgemerkt; im Nachweisbau nopoll speichert erst die Energieaktion);
     tester gibt Home, Downloads und die Datei fuer bob lesend frei. VORBEDINGUNG: bob kopiert die Datei und listet Downloads (kopie-vorher
     muss "alt" enthalten, liste-vorher "shared.txt"), sonst FAIL.
  2. Das Programm ersetzt die Datei ("privat"), sofort danach "reboot" ohne die 500 ms der Hauptschleife abzuwarten.
  3. Nach dem Neustart: bob darf die Datei nicht lesen (kopie-nachher fehlt) und sieht sie nicht in der Liste; tester liest "privat".
  4. Zweites Szenario (BeforeUnmount): tester gibt die neue Datei erneut frei, bob liest sie (Vorbedingung), das Programm ersetzt sie
     ("privat2"), dann "disk unmount" und "reboot" (nach dem Aushaengen sind die Konten bis zum Neustart gesperrt, ein erneutes
     "disk mount" mit Anmeldung ist deshalb nicht erreichbar); danach darf bob wieder nicht lesen.
  5. Drittes Szenario (Ausschalten): erneut freigeben, bob liest (Vorbedingung), das Programm ersetzt ("privat3"), sofort "shutdown";
     QEMU startet neu auf derselben Platte, danach darf bob nicht lesen.
  6. "shutdown", mtools auf einer Rohkopie der Platte; im seriellen Protokoll weder Panic, CPU EXCEPTION, Error Storage noch
     "Energieaktion abgebrochen".
Im Normalbau entscheidet die Tippzeit, ob die Hauptschleife (ca. 500 ms) oder der Energie-/Aushaengepfad speichert. Deshalb zwei Nachweisbauten
(nur Testbau, -p:ZehOSLinuxRun=true -p:ZehOSRevokeProbe=...):
  --single-path mit ZehOSRevokeProbe=nopoll: Die Hauptschleife speichert nie. Jedes Szenario besteht dann nur ueber seinen Weg; die Probe
     verlangt je Szenario dessen Protokollzeile im passenden Abschnitt ("vor der Energieaktion gespeichert" bei reboot und shutdown, "vor dem
     Aushaengen gespeichert" bei disk unmount) und keine Zeile der Hauptschleife.
  --expect leak mit ZehOSRevokeProbe=nosave (Positivkontrolle): Kein Weg speichert; nach jedem Neustart MUSS bob die ersetzte Datei lesen.
     Belegt, dass die Probe einen fehlenden Speicherweg erkennt (ein Fehlschlag aus anderem Grund, etwa ein verlorener cp, ergaebe hier FAIL).
Der Abbruchpfad bei Speicherfehler ist nicht abgedeckt.
Aufruf: python3 scripts/test-linux-home-revoke-guest.py --iso <iso> --key <pem> [--single-path | --expect leak]; vorher
sh experiments/LinuxAbi/build.sh n7home.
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
POLL_LINE = "Rechteeintraege in Downloads zurueckgenommen"
POWER_LINE = "Ruecknahmen in Downloads vor der Energieaktion gespeichert."
UNMOUNT_LINE = "Ruecknahmen in Downloads vor dem Aushaengen gespeichert."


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


def mtools_check(image: Path, raw: Path, user: str, leak: bool) -> None:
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
        if leak:
            # Positivkontrolle: Ohne Speicherweg gilt nach dem Neustart die alte Freigabe; bob muss den neuen Inhalt lesen.
            if got != secret:
                raise RuntimeError(f"Positivkontrolle: {path} = {got!r}, erwartet {secret!r} (Probe erkennt den fehlenden Speicherweg nicht)")
            return
        if got is not None and secret in got:
            raise RuntimeError(f"Platte: {path} = {got!r}: {OTHER} hat die ersetzte Datei gelesen ({why})")

    def unlisted(path: str, why: str) -> None:
        listed = "shared.txt" in (read(path) or "")
        if leak and not listed:
            raise RuntimeError(f"Positivkontrolle: {path} zeigt shared.txt nicht")
        if not leak and listed:
            raise RuntimeError(f"Platte: {path} zeigt shared.txt trotz Rücknahme ({why})")

    # Vorbedingungen: ohne sie waere "abgelehnt" nach dem Neustart nichts wert.
    must(f"{bob}/kopie-vorher.txt", "alt", "Vorbedingung: bob liest die freigegebene Datei vor dem Ersetzen nicht")
    if "shared.txt" not in (read(f"{bob}/liste-vorher.txt") or ""):
        raise RuntimeError("Platte: liste-vorher.txt zeigt shared.txt nicht (Vorbedingung)")
    must(f"{bob}/kopie2-vorher.txt", "privat", "Vorbedingung des zweiten Szenarios: bob liest die neu freigegebene Datei nicht")
    # Szenario 1: Neustart direkt nach dem Ersetzen.
    denied(f"{bob}/kopie-nachher.txt", "privat", "Rücknahme ging beim Neustart verloren")
    unlisted(f"{bob}/liste-nachher.txt", "Neustart")
    must(f"{owner}/kopie-eigner.txt", "privat", "tester liest den neuen Inhalt nicht")
    # Szenario 2: Aushaengen, dann Neustart.
    denied(f"{bob}/kopie2-nachher.txt", "privat2", "Rücknahme ging beim Aushaengen verloren (BeforeUnmount)")
    unlisted(f"{bob}/liste2-nachher.txt", "Aushaengen")
    # Szenario 3: Ausschalten, neuer Start.
    must(f"{bob}/kopie3-vorher.txt", "privat2", "Vorbedingung des dritten Szenarios: bob liest die neu freigegebene Datei nicht")
    denied(f"{bob}/kopie3-nachher.txt", "privat3", "Rücknahme ging beim Ausschalten verloren")
    unlisted(f"{bob}/liste3-nachher.txt", "Ausschalten")
    must(f"{owner}/Downloads/shared.txt", "privat3", "Eigentuemer-Datei hat nicht den neuen Inhalt")
    if leak:
        print("Platte (Positivkontrolle): Vorbedingungen erfuellt, bob las nach jedem Neustart den ersetzten Inhalt (privat, privat2, privat3)", flush=True)
    else:
        print("Platte: Vorbedingungen erfuellt (bob las alt, privat, privat2), danach keine Kopie und kein Listeneintrag von bob, Eigentuemer sieht privat3", flush=True)


def serial_check(log: str) -> None:
    for text in FORBIDDEN:
        if text in log:
            raise RuntimeError(f"Serielles Protokoll enthaelt '{text}'")
    for text in (POLL_LINE, POWER_LINE, UNMOUNT_LINE):
        print(f"Serielle Zeilen '{text}': {log.count(text)}", flush=True)


def single_path_check(sections: dict[str, str]) -> None:
    """Nachweisbau nopoll: Jedes Szenario hat genau die Zeile seines Weges, keines eine der Hauptschleife."""
    expected = {"vorbereitung": POWER_LINE, "neustart": POWER_LINE, "aushaengen": UNMOUNT_LINE, "ausschalten": POWER_LINE}
    for name, text in sections.items():
        if POLL_LINE in text:
            raise RuntimeError(f"Einzelnachweis: Abschnitt {name} enthaelt die Zeile der Hauptschleife (kein nopoll-Bau?)")
        for line in (POWER_LINE, UNMOUNT_LINE):
            count = text.count(line)
            if count != (1 if line == expected[name] else 0):
                raise RuntimeError(f"Einzelnachweis: Abschnitt {name} enthaelt '{line}' {count}x")
    print("Einzelnachweis: reboot und shutdown speichern ueber die Energieaktion, disk unmount ueber BeforeUnmount (je genau eine Zeile)", flush=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    parser.add_argument("--single-path", action="store_true", help="Nachweisbau ZehOSRevokeProbe=nopoll: Zeilen je Weg verlangen")
    parser.add_argument("--expect", choices=["revoked", "leak"], default="revoked",
                        help="leak: Positivkontrolle mit ZehOSRevokeProbe=nosave, bob muss nach jedem Neustart lesen")
    args = parser.parse_args()
    leak = args.expect == "leak"
    if leak and args.single_path:
        parser.error("--single-path und --expect leak schliessen sich aus")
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
        guest.shot("bob" + suffix)
        login_as(guest, tools, owner)

    def share() -> None:
        # Lesen einer Datei im fremden Home braucht Leserechte auch auf den Ordnern darueber (docs/handbuch/BEDIENUNG.md).
        for path in (f"/data/home/{owner}", downloads, shared):
            command(guest, f"grant {path} {OTHER} r")

    sections: dict[str, str] = {}

    def serial() -> str:
        return (guest.work / "serial.log").read_text(encoding="utf-8", errors="replace")

    def shutdown(machine: subprocess.Popen) -> None:
        """Tippt shutdown in die Textshell und wartet auf das Ende von QEMU."""
        try:
            guest.qmp.line("shutdown")
        except ConnectionError:
            pass  # QEMU kann schon zwischen Enter-Druck und -Loslassen enden
        try:
            machine.wait(120)
        except subprocess.TimeoutExpired as error:
            raise RuntimeError("Gast schaltet nicht aus") from error

    def reboot_and_wait(name: str, start: int) -> None:
        """Neustart; der Abschnitt name reicht vom Ersetzen (start) bis zum Desktop des neuen Boots (gleiche serial.log)."""
        mark = guest.mark()
        guest.qmp.line("reboot")
        ready = guest.wait("Desktop ist bereit", 240, mark)
        sections[name] = serial()[start:ready]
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
        # Die Kennwortberechnung laeuft im Hintergrund; ein "grant ... bob" davor scheitert still (Konto unbekannt), und die
        # Vorbedingung fiele aus. Erst wenn sich bob anmelden kann, existiert das Konto.
        login_as(guest, tools, OTHER)
        login_as(guest, tools, owner)

        # 1. Datei anlegen lassen (Zuordnung zum Konto nach dem Ende), freigeben, Vorbedingung
        mark = guest.mark()
        guest.qmp.line("run --pkg /usr/bin/home_revoke seed alt")
        guest.wait("LINUXRUN END exit 0", 120, mark)
        guest.wait(f"in Downloads dem Konto {owner} zugeordnet.", 30, mark)
        # Auch das Anlegen ist ein Namenswechsel und wird vorgemerkt; im Nachweisbau nopoll speichert erst eine Energieaktion, bis
        # dahin sperrt Check bob. Ein Neustart vor der Freigabe macht den Ausgangsstand in allen Bauten gleich.
        reboot_and_wait("vorbereitung", mark)
        share()
        guest.shot("freigabe")
        read_as_bob("-vorher")
        print("Vorbedingung gesendet: bob liest die freigegebene Datei (Pruefung auf der Platte am Ende)", flush=True)

        # 2. Ersetzen und sofort neu starten
        start = guest.mark()
        run_replace(guest, "privat")
        reboot_and_wait("neustart", start)
        print("Neustart nach Ersetzen ohne Abbruch", flush=True)

        # 3. bob darf nicht mehr lesen, der Eigentuemer sieht den neuen Inhalt
        read_as_bob("-nachher")
        command(guest, f"cp {shared} /data/home/{owner}/kopie-eigner.txt")

        # 4. zweites Szenario: Aushaengen statt Neustart
        share()
        read_as_bob("2-vorher")
        start = guest.mark()
        run_replace(guest, "privat2")
        mark = guest.mark()
        guest.qmp.line("disk unmount")
        guest.wait("Befehl: disk unmount", 20, mark)
        time.sleep(2)
        reboot_and_wait("aushaengen", start)
        read_as_bob("2-nachher")

        # 5. drittes Szenario: Ersetzen und sofort ausschalten, dann neuer QEMU-Start auf derselben Platte
        share()
        read_as_bob("3-vorher")
        start = guest.mark()
        run_replace(guest, "privat3")
        shutdown(vm)
        sections["ausschalten"] = serial()[start:]
        serial_check(serial())
        print("Ausschalten nach Ersetzen ohne Abbruch", flush=True)
        vm_dir = work / "vm2"
        vm_dir.mkdir()
        port = tools.free_port()
        vm = tools.start_qemu(args.iso.resolve(), work / "vm" / "data.qcow2", vm_dir, port, args.accel, None)
        guest = tools.Guest(vm_dir, port, "", time.monotonic())
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=False)
        guest.shell()
        read_as_bob("3-nachher")

        # 6. Ausschalten und Platte pruefen
        shutdown(vm)
        serial_check(serial())
        if args.single_path:
            single_path_check(sections)
        mtools_check(work / "vm" / "data.qcow2", work / "data.raw", owner, leak)
        (work / "data.raw").unlink()
        if leak:
            print(f"LINUX_HOME_REVOKE_GUEST PASS Positivkontrolle: ohne Speicherweg las bob nach Neustart, Aushaengen+Neustart und Ausschalten; Protokolle: {work}", flush=True)
        else:
            print(f"LINUX_HOME_REVOKE_GUEST PASS Freigabe nach Ersetzen+Neustart, Ersetzen+Aushaengen+Neustart und Ersetzen+Ausschalten zurueckgenommen"
                  f"{' (Einzelnachweis je Weg)' if args.single_path else ''}; Protokolle: {work}", flush=True)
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
