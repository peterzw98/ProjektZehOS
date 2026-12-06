#!/usr/bin/env python3
"""Gastprobe Review #862, Befund 4: Ein laufendes Linux-Programm mit Home haelt /data; Aushaengen und Energieaktion lehnen ab.

Baut auf scripts/test-linux-home.py auf (ISO, Testschluessel, Paket "homer" mit capability=files, frische Datenplatte); das Programm
ist experiments/LinuxAbi/src/n7home/home_hold.c (build.sh n7home): schreibt ~/Downloads/hold.txt, schlaeft 40 s, haengt dann "nach" an.
Das Programm laeuft im Vordergrund der Textshell und nimmt dort die Tastatur. Die Probe wechselt deshalb mit F4 auf den Desktop und
oeffnet ueber die Taskleiste ein Terminalfenster (eigene Shell-Sitzung), das waehrenddessen bedienbar bleibt.
Beweis, solange das Programm laeuft:
  1. "disk unmount" -> serielle Zeile "Befehl: Fehler: cause='StorageBusy' message='Linux-Programm laeuft" (CosmosStorageService.Unmount);
  2. "shutdown" -> die Meldung steht nur am Bildschirm, seriell gibt es keine Zeile. Beleg daher indirekt: 5 s danach lebt QEMU noch, und das
     Programm endet danach mit "hold end" und exit 0 (sein Anhaengen nach dem Schlaf haette sonst gegen ein ausgehaengtes /data
     oder einen ausgeschalteten Gast verloren; NEED -> exit 2).
Nach dem Ende des Programms: "shutdown" schaltet den Gast aus (die Sperre ist frei), und mtools findet auf der Platte
home/<konto>/Downloads/hold.txt mit "vor" und "nach".
Mit --save (Review #862, Befund 3) dasselbe fuer ein Paket "saver" mit capability=storage OHNE files: kein Home, kein Datenwurzel, aber
Paketdateien (lazy von /data) und /save liegen auf /data; das Programm haelt /save/hold.txt und endet mit "home_hold save". Aushaengen und
Energieaktion muessen auch hier ablehnen; auf der Platte steht danach <App-Zustand>/saver/<konto>/hold.txt mit "vor" und "nach" (gesucht
ueber ein rekursives mdir, der Zustandsordner haengt vom Profil ab). Ohne die Haltung nach Befund 3 gelingt "disk unmount" und die Probe scheitert.
Aufruf: python3 scripts/test-linux-home-hold-guest.py --iso <iso> --key <pem> [--save]; vorher sh experiments/LinuxAbi/build.sh n7home.
Die ISO braucht -p:ZehOSLinuxRun=true (explizit), sonst fehlt der serielle Spiegel LINUXRUN OUT, den die Probe liest.
Protokolle unter .tools/linux-home-hold-guest/. Ein Gast zur selben Zeit; CPU-Zahl aus ZEHOS_QEMU_SMP (scripts/test-wasm-doom-desktop.py).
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
PROGRAM = ROOT / "experiments/LinuxAbi/out/n7home/home_hold"
# Taskleistensymbol "Terminal" auf dem 1920x1080-Desktop (ohne offenes Fenster; sonst rutschen die Symbole).
TERMINAL_BUTTON = (984, 1052, 1920, 1080)


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def mtools_check(image: Path, raw: Path, user: str) -> None:
    """Liest hold.txt nach dem Ausschalten (Rohkopie, Partition ab Sektor 63 wie bei vvfat)."""
    subprocess.run(["qemu-img", "convert", "-O", "raw", str(image), str(raw)], check=True)
    done = subprocess.run(["mtype", "-i", f"{raw}@@{63 * 512}", f"::/home/{user}/Downloads/hold.txt"], capture_output=True, text=True,
                          env={**os.environ, "MTOOLS_SKIP_CHECK": "1"})
    if done.returncode != 0 or done.stdout.split() != ["vor", "nach"]:
        raise RuntimeError(f"Platte: Downloads/hold.txt = {done.stdout!r} ({done.stderr.strip()}), erwartet 'vor' und 'nach'")


def mtools_check_save(image: Path, raw: Path) -> None:
    """Wie mtools_check, aber hold.txt liegt im App-Zustand von "saver" (Ordner je Profil verschieden: rekursiv suchen)."""
    subprocess.run(["qemu-img", "convert", "-O", "raw", str(image), str(raw)], check=True)
    target = f"{raw}@@{63 * 512}"
    env = {**os.environ, "MTOOLS_SKIP_CHECK": "1"}
    listing = subprocess.run(["mdir", "-/", "-b", "-i", target, "::/"], capture_output=True, text=True, env=env).stdout.split()
    found = [name for name in listing if name.lower().endswith("/hold.txt") and "/saver/" in name.lower()]
    if len(found) != 1:
        raise RuntimeError(f"Platte: saver/.../hold.txt gefunden: {found!r}, erwartet genau eine Datei")
    done = subprocess.run(["mtype", "-i", target, found[0]], capture_output=True, text=True, env=env)
    if done.returncode != 0 or done.stdout.split() != ["vor", "nach"]:
        raise RuntimeError(f"Platte: {found[0]} = {done.stdout!r}, erwartet 'vor' und 'nach'")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="kvm")
    parser.add_argument("--save", action="store_true", help="Befund 3: Paket mit capability=storage ohne files, Programm haelt /save")
    args = parser.parse_args()
    if not PROGRAM.exists():
        print(f"{PROGRAM} fehlt: sh experiments/LinuxAbi/build.sh n7home", file=sys.stderr)
        return 2
    tools = load("package_guest", "test-wasm-doom-desktop.py")
    home = load("linux_home", "test-linux-home.py")
    home.PROGRAM = PROGRAM
    work = ROOT / ".tools/linux-home-hold-guest" / uuid.uuid4().hex[:12]
    repo = work / "seed" / "repo1"
    key = args.key.resolve()
    pid, caps, argument = ("saver", ["storage"], "save") if args.save else ("homer", ["files"], ".homer")
    home.package(key, repo, work / "scratch", pid, caps, "home_hold")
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
        guest.pkg("update --from /data/repo1", "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 1 Pakete).", 300)
        guest.pkg(f"install --from /data/repo1 {pid}", f"{pid} 1.0.0-r1 installiert (nativ).", 300)

        mark = guest.mark()
        guest.qmp.line(f"run --pkg /usr/bin/home_hold {argument}")
        guest.wait("LINUXRUN OUT " + b"hold begin\n".hex().upper(), 120, mark)
        guest.qmp.tap("f4")
        guest.wait("Desktop ist bereit", 30, mark)
        time.sleep(2)
        guest.qmp.click(*TERMINAL_BUTTON)
        time.sleep(3)

        # 1. Aushaengen waehrend des Laufs
        unmount = guest.mark()
        guest.qmp.line("disk unmount")
        guest.wait("Befehl: Fehler: cause='StorageBusy' message='Linux-Programm laeuft", 20, unmount)
        print("Aushaengen abgelehnt (StorageBusy, Linux-Programm laeuft)", flush=True)

        # 2. Energieaktion waehrend des Laufs
        running = guest.mark()
        guest.qmp.line("shutdown")
        time.sleep(5)
        log = (vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace")[running:]
        if vm.poll() is not None:
            raise RuntimeError("Gast hat sich waehrend des Laufs ausgeschaltet")
        if "LINUXRUN END" in log:
            raise RuntimeError("Das Programm endete schon vor dem Ausschalten; die Probe prueft nichts (HOLD_SECONDS zu klein?)")
        print("shutdown waehrend des Laufs: Gast lebt, Programm laeuft weiter", flush=True)

        # 3. Programm beendet sich selbst, nachdem es nach dem Aushaengen/Ausschalten noch schreiben konnte
        guest.wait("LINUXRUN OUT " + b"hold end\n".hex().upper(), 90, mark)
        guest.wait("LINUXRUN END exit 0", 10, mark)
        if not args.save:
            guest.wait("in Downloads dem Konto " + tools.TEST_USER + " zugeordnet.", 30, mark)
        print("Programm endete mit exit 0 nach dem Anhaengen", flush=True)

        # 4. Danach ist die Sperre frei: shutdown haengt /data aus und schaltet aus
        try:
            guest.qmp.line("shutdown")
        except ConnectionError:
            pass  # QEMU kann schon zwischen Enter-Druck und -Loslassen enden
        try:
            vm.wait(120)
        except subprocess.TimeoutExpired as error:
            raise RuntimeError("Gast schaltet nach dem Ende des Programms nicht aus (Sperre noch gehalten?)") from error
        if args.save:
            mtools_check_save(vm_dir / "data.qcow2", work / "data.raw")
        else:
            mtools_check(vm_dir / "data.qcow2", work / "data.raw", tools.TEST_USER)
        (work / "data.raw").unlink()
        print(f"LINUX_HOME_HOLD_GUEST PASS unmount und shutdown waehrend des Laufs abgelehnt, danach moeglich, hold.txt vor+nach auf der Platte; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError) as error:
        if vm.poll() is None:
            guest.shot("fehler")
        print(f"LINUX_HOME_HOLD_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
