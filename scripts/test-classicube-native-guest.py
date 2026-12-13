#!/usr/bin/env python3
"""Gastprobe N5-F: ClassiCube nativ (pkgs/classicube, Paket v2 mit entry) ueber das Startmenue des ZehOS-Desktops unter QEMU.

Das ISO muss mit -p:ZehOSLinuxRun=true und dem oeffentlichen Gegenstueck von --key (ausschliesslich
Testschluessel) in -p:ZehOSPackageKeyPath gebaut sein. --build ist der Ordner mit den Bauausgaben von
scripts/build-native-package.py: Unterordner "classicube" und "musl" (pkgs/classicube/README.md). Die Schritte sind fuer
die feste Welt der Testfassung abgestimmt (Rezeptkopie mit TEST=1: Seed 1 und Messanzeige im Chat).
Das Skript legt beide Pakete signiert in ein Testrepository auf eine frische Datenplatte (qcow2; vorhandene Images werden
nicht gelesen) und prueft im Gast:
  1. pkg update/install classicube (zieht musl nach), Startmenue "ClassiCube": Launcher, Enter startet Singleplayer,
     Welt sichtbar (viele Farben im Ausschnitt um das Fadenkreuz).
  2. Zeigerfang per Klick, Bewegung (W), Mausblick, Block setzen (rechts) und entfernen (links); jede Eingabe muss deutlich
     mehr Pixel aendern als ein Kontrollfenster ohne Eingabe.
  3. Esc oeffnet das Pausenmenue.
  4. Schliessen ueber X: "LINUXRUN WINDOW CLOSED", "LINUXRUN END exit 0" innerhalb 5 s, kein Signal; Wiederstart wie 1.
  5. Mehrspieler (ohne --no-multiplayer) gegen scripts/classic-test-server.py auf 127.0.0.1 des Hosts, im Gast 10.0.2.2
     (QEMU-Usermode-Netz, net dhcp): "Direct connect", Login am Server, Welt sichtbar, Bewegung und Block setzen/entfernen
     kommen als Ereignisse am Server an; Schliessen bei offener Verbindung (Server bemerkt den Abgang, exit 0); erneutes
     Verbinden, Serverausfall (Anzeige aendert sich, Fenster schliesst sauber), Start gegen den geschlossenen Port
     (Launcher zeigt einen Fehler, kein Client am Server, Fenster schliesst sauber).
  6. Speicherstand (mit --wasm-package, Ordner mit den Dateien der Wasm-Fassung v1, etwa classicube/1.1.0/files aus dem
     Branch packages): Vor dem nativen Paket installiert das Skript die Wasm-Fassung (mit /save, neu signiert mit --key),
     startet sie und speichert die Welt "wasmalt". Nach pkg install (gleiche id; die Wasm-Fassung kam ueber install-local, die Quelle hat keinen Wasm-Katalog, also waehlt pkg install nativ) laedt
     die native Fassung "wasmalt" ueber "Load level", speichert sie als "nativ" (LINUXRUN SAVE classicube), laedt "nativ"
     nach einem Neustart. Zuletzt "shutdown" und Pruefung der Platte auf dem Host: beide Welten als ClassicWorld im
     App-Ordner des Kontos, options.txt vorhanden.
Die Testfassung meldet beim Ende die Hoechstwerte von VmRSS und VmSize (ZEHOS_MEM, Platform_ZehOS.c); das Skript gibt
den groessten Wert aller Starts aus (Grundlage fuer memory-mib).
Mit --messen SEKUNDEN (N5-I) statt der Schritte 2-6: ClassiCube ohne Eingabe im Stand am Spawnpunkt (wie
measure-wasm-frametimes.py) so lange laufen lassen, dann die Messzeilen der Testfassung (alle 5 s "fps, je Bild: Raster,
Mesh, Present, Rest", stdout ueber LINUXRUN OUT) ausgeben; gewertet werden die 12 Berichte (60 s) vor dem letzten.
Mit --audio (AUD-9) haengt QEMU intel-hda mit WAV-Aufnahme an; im ersten Start folgt nach Block setzen der Tonschritt:
Block abbauen muss innerhalb von 2 s neue Aufnahmedaten mit Spitze ueber 1000 bringen, nach Sounds-Lautstaerke 0 (Pausenmenue,
Options..., Misc options...) nicht mehr. Ohne --audio muss die Testfassung genau einmal "ZEHOS_AUDIO kein Audiogeraet" melden
(Chatzeile "Kein Audiogeraet", das Spiel laeuft stumm).
Protokolle und Bildschirmfotos unter .tools/classicube-native-guest/. CPU-Zahl ueber ZEHOS_QEMU_SMP (etwa 1 und 4).
"""
import argparse
import gzip
import importlib.util
import json
from pathlib import Path
import re
import struct
import subprocess
import sys
import time
import tomllib
import uuid

ROOT = Path(__file__).resolve().parents[1]
# Paketfenster wie bei der Wasm-Fassung: Inhalt 798x519 ab 33,120 beim ersten Fenster, jedes weitere 28 Pixel versetzt,
# nach drei Fenstern wieder von vorn (Desktop.cs, sequence % 3).
LEFT, TOP, WIDTH, HEIGHT, CASCADE = 33, 120, 798, 519, 28
# Das Willkommensfenster der Sitzung belegt den ersten Kaskadenplatz; ClassiCube liegt daher bei (run + 1) % 3.


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def linuxrun_text(serial: str) -> str:
    """stdout aus den Zeilen LINUXRUN OUT, jedes Hexstueck fuer sich dekodiert (der Kernel spiegelt in Stuecken zu
    hoechstens 256 Bytes). Schreibt eine andere CPU mitten in ein Stueck, bricht der Treffer dort ab; ein ungerader Rest
    faellt weg, statt mit bytes.fromhex das ganze Protokoll zu verwerfen (N5-K, classicube smp4 KVM)."""
    chunks = re.findall(r"LINUXRUN OUT ([0-9A-F]+)", serial)
    return b"".join(bytes.fromhex(chunk[:len(chunk) & ~1]) for chunk in chunks).decode("latin-1")


def package(key: Path, repo: Path, build: Path, pid: str) -> None:
    """Signiertes v2-Paket aus der Bauausgabe (manifest.toml ohne Dateizeilen, files/...)."""
    files = [f"{path}={path.relative_to(build / pid / 'files').as_posix()}"
             for path in sorted((build / pid / "files").rglob("*")) if path.is_file() and not path.is_symlink()]
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(key), "--repo", str(repo),
                    "--spec", str(build / pid / "manifest.toml"), *files], check=True, stdout=subprocess.DEVNULL)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True, help="privater Testschluessel (PEM), oeffentlicher Teil im ISO")
    parser.add_argument("--build", type=Path, required=True, help="Ordner mit den Bauausgaben classicube/ und musl/")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    parser.add_argument("--starts", type=int, default=2, help="Starts aus dem Menue (der erste mit Spielschritten)")
    parser.add_argument("--no-multiplayer", action="store_true", help="Schritt 5 (Classic-Testserver) auslassen")
    parser.add_argument("--wasm-package", type=Path, help="Dateien der Wasm-Fassung v1 fuer Schritt 6 (Speicherstand)")
    parser.add_argument("--messen", type=int, default=0, metavar="SEKUNDEN",
                        help="nur Messung: ein Start, ohne Eingabe am Spawnpunkt, Messzeilen ausgeben (mindestens 70, 130 wie measure-wasm-frametimes.py)")
    parser.add_argument("--audio", action="store_true", help="AUD-9: intel-hda mit WAV-Aufnahme, Tonschritt im ersten Start")
    args = parser.parse_args()
    if args.wasm_package:
        # N5-K Stufe 2 (#867): pkg installiert keine Wasm-Pakete mehr (install-local entfaellt); der v1-Teil ist nicht mehr pruefbar.
        parser.error("--wasm-package entfaellt mit N5-K Stufe 2 (#867): Wasm-Pakete lassen sich nicht mehr installieren")
    if 0 < args.messen < 70:
        # 12 Berichte zu je 5 s plus der letzte (Pausenmenue) brauchen mehr als 60 s Laufzeit.
        parser.error("--messen braucht mindestens 70 Sekunden")
    tools = load("package_guest_tools", "test-wasm-doom-desktop.py")
    desktop = load("classicube_desktop", "test-classicube-desktop.py")
    classic = load("classic_test_server", "classic-test-server.py")
    work = ROOT / ".tools/classicube-native-guest" / uuid.uuid4().hex[:12]
    key = args.key.resolve()
    repo = work / "seed" / "repo1"
    for pid in ("musl", "classicube"):
        package(key, repo, args.build.resolve(), pid)
    subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(key), "--repo", str(repo),
                    "--generation", "1"], check=True, stdout=subprocess.DEVNULL)
    if args.wasm_package:
        # Wasm-Fassung v1 mit /save wie im Katalog v1 (Version 1.1.0); nur die Signatur ist die des Testschluessels.
        wasm = args.wasm_package.resolve()
        files = [f"{path}={path.relative_to(wasm).as_posix()}" for path in sorted(wasm.rglob("*")) if path.is_file()]
        subprocess.run([sys.executable, str(ROOT / "scripts/build-package.py"), "package", "--key", str(key),
                        "--repo", str(work / "seed/pkgs"), "--id", "classicube", "--version", "1.1.0", "--name",
                        "ClassiCube", "--entry", "classicube.wasm", "--min-kernel", "0.2.22", "--storage", *files],
                       check=True, stdout=subprocess.DEVNULL)
    vm_dir = work / "vm"
    vm_dir.mkdir(parents=True)
    tools.create_disk(work / "seed", vm_dir / "data.qcow2")
    port = tools.free_port()
    wav = vm_dir / "audio.wav"
    if args.audio:
        # Wie Cosmos (QemuLauncher) und AUD-0: HDA mit Ausgang in eine WAV-Datei (s16); Geraete gehen nur in diesen Lauf ein.
        tools.MACHINE = [*tools.MACHINE, "-audiodev", f"wav,id=a0,path={wav}", "-device", "intel-hda",
                         "-device", "hda-duplex,audiodev=a0"]
    vm = tools.start_qemu(args.iso.resolve(), vm_dir / "data.qcow2", vm_dir, port, args.accel, None)
    guest = tools.Guest(vm_dir, port, "", time.monotonic(), accel=args.accel)
    step = 0

    def serial_since(mark: int) -> str:
        return (vm_dir / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]

    def wait_at(text: str, timeout: float, mark: int) -> float:
        begun = time.monotonic()
        while time.monotonic() - begun < timeout:
            if text in serial_since(mark):
                return time.monotonic()
            time.sleep(0.1)
        raise TimeoutError(f"Marke {text!r} fehlt nach {timeout:.0f} s")

    def capture(name: str) -> bytes:
        nonlocal step
        step += 1
        ppm = vm_dir / "screen.ppm"
        guest.qmp.command("screendump", {"filename": str(ppm)})
        header, size, maximum, pixels = ppm.read_bytes().split(b"\n", 3)
        if header != b"P6" or maximum != b"255":
            raise RuntimeError("Unerwartetes QEMU-Bildformat")
        guest.size = tuple(map(int, size.split()))
        guest.qmp.shot(vm_dir / f"{step:02d}-{name}.png")
        return pixels

    def view(pixels: bytes, run: int) -> bytes:
        # Ausschnitt um das Fadenkreuz, damit ziehende Wolken am Rand nicht zaehlen (wie test-classicube-desktop.py).
        width = guest.size[0]
        left, top = LEFT + CASCADE * ((run + 1) % 3) + 199, TOP + CASCADE * ((run + 1) % 3) + 130
        return b"".join(pixels[(row * width + left) * 3:(row * width + left + 400) * 3] for row in range(top, top + 260))

    def difference(first: bytes, second: bytes) -> int:
        return sum(first[i:i + 3] != second[i:i + 3] for i in range(0, len(first), 3 * 4))

    def world(name: str, run: int, minimum: int = 32) -> bytes:
        deadline = time.monotonic() + 120
        while True:
            region = view(capture(name), run)
            colours = {region[i:i + 3] for i in range(0, len(region), 3 * 7)}
            if len(colours) >= minimum:
                return region
            if time.monotonic() > deadline:
                raise RuntimeError(f"{name}: keine Welt sichtbar ({len(colours)} Farben im Ausschnitt)")
            time.sleep(1)

    threshold = 0

    def idle_threshold(before: bytes, run: int) -> bytes:
        nonlocal threshold
        change = 0
        for _ in range(10):
            time.sleep(3)
            idle = view(capture("kontrolle-ohne-eingabe"), run)
            change = difference(before, idle)
            if change < 2000:
                break
            before = idle
        threshold = max(2 * change, 500)
        return idle

    def changed(before: bytes, name: str, message: str, run: int) -> bytes:
        deadline = time.monotonic() + 30
        while True:
            time.sleep(1)
            after = view(capture(name), run)
            if difference(before, after) > threshold:
                return after
            if time.monotonic() > deadline:
                raise RuntimeError(f"{message} (Schwelle {threshold} Pixel)")

    def button(name: str) -> None:
        for down in (True, False):
            guest.qmp.command("input-send-event", {"events": [{"type": "btn", "data": {"button": name, "down": down}}]})
            time.sleep(.15)

    def start(run: int) -> int:
        mark = guest.mark()
        guest.launch("ClassiCube")
        guest.wait("LINUXRUN BEGIN /usr/bin/classicube", 60, mark)
        time.sleep(4)
        launcher = view(capture(f"launcher-{run}"), run)
        # Enter ohne gewaehltes Widget startet Singleplayer (onEnterWidget, Patch 0004).
        guest.qmp.tap("ret")
        deadline = time.monotonic() + 60
        while difference(launcher, view(capture(f"launcher-verlassen-{run}"), run)) < len(launcher) // 24:
            if time.monotonic() > deadline:
                raise RuntimeError("Enter im Launcher startet kein Spiel")
            time.sleep(1)
        world(f"welt-{run}", run)
        return mark

    def close_window(run: int, mark: int) -> float:
        # X der Titelleiste wie bei der Wasm-Fassung (812,100 beim ersten Fenster).
        closed = guest.mark()
        guest.qmp.click(812 + CASCADE * ((run + 1) % 3), 100 + CASCADE * ((run + 1) % 3), *guest.size)
        t_closed = wait_at("LINUXRUN WINDOW CLOSED", 30, closed)
        t_end = wait_at("LINUXRUN END exit 0", 30, closed)
        if "LINUXRUN WINDOW SIG" in serial_since(closed):
            raise RuntimeError("Signal nach Schliessen des Fensters")
        if t_end - t_closed > 5:
            raise RuntimeError(f"Ende erst {t_end - t_closed:.1f} s nach dem Schliessen")
        return t_end - t_closed

    def click(run: int, x: int, y: int) -> None:
        guest.qmp.click(LEFT + CASCADE * ((run + 1) % 3) + x, TOP + CASCADE * ((run + 1) % 3) + y, *guest.size)
        time.sleep(.5)

    def open_launcher(run: int) -> int:
        mark = guest.mark()
        guest.launch("ClassiCube")
        guest.wait("LINUXRUN BEGIN /usr/bin/classicube", 60, mark)
        time.sleep(4)
        capture(f"launcher-{run}")
        return mark

    def direct_connect(run: int, address: str, player: str, typed: bool) -> bytes:
        """Launcher (798x519) wie in test-classicube-multiplayer.py: Direct connect, Name, Adresse; liefert das Bild vor
        Connect. Mit /save merkt sich der Launcher Name und Adresse (options.txt); typed=False laesst sie stehen."""
        click(run, 399, 319)
        capture(f"direct-connect-{run}")
        if typed:
            # Klick ans rechte Feldende (Feld 235..563): die Einfuegemarke steht dann hinter dem gemerkten Text. Ein
            # Klick in den Text setzte sie mitten hinein, und "end" wirkt im Launcher nicht (erweiterter Scancode).
            click(run, 555, 139)
            for _ in range(24):
                guest.qmp.tap("backspace")
            guest.qmp.text(player)
            click(run, 555, 184)
            for _ in range(32):
                guest.qmp.tap("backspace")
            guest.qmp.text(address)
        guest.qmp.move(LEFT + CASCADE * ((run + 1) % 3), TOP + CASCADE * ((run + 1) % 3), *guest.size)
        time.sleep(.5)
        return view(capture(f"eingaben-{run}"), run)

    def server_event(server, predicate, timeout: float, mark: int, message: str) -> dict:
        try:
            return server.wait_for(predicate, timeout, mark)
        except TimeoutError:
            capture("fehlt-server-ereignis")
            raise RuntimeError(message) from None

    # Pausenmenue (Menus.c, Inhaltsmitte 399,259): "Load level..." bei +160,0, "Save level..." bei +160,+50; im
    # Speicherdialog "Save" bei 0,+20, in der Liste von "Load level" der erste Eintrag bei 0,-100, "Done" bei 0,+213
    # (wie test-classicube-desktop.py).
    def save_level(run: int, name: str) -> None:
        left, top = LEFT + CASCADE * ((run + 1) % 3) + 399, TOP + CASCADE * ((run + 1) % 3) + 259
        pause = view(capture(f"pausenmenue-speichern-{run}"), run)
        guest.qmp.click(left + 160, top + 50, *guest.size)
        time.sleep(2)
        dialog = view(capture(f"speichern-dialog-{run}"), run)
        if difference(pause, dialog) <= len(pause) // 120:
            raise RuntimeError("Save level... oeffnet keinen Dialog")
        guest.qmp.tap("end")
        for _ in range(24):
            guest.qmp.tap("backspace", hold=0.02)
        guest.qmp.text(name)
        guest.qmp.click(left, top + 20, *guest.size)
        # Nach Erfolg kehrt ClassiCube ins Pausenmenue zurueck, nach einem Fehler bleibt der Dialog (Fehler im Chat).
        deadline = time.monotonic() + 60
        while True:
            time.sleep(2)
            after = view(capture(f"gespeichert-{name}"), run)
            if difference(pause, after) < difference(dialog, after):
                return
            if time.monotonic() > deadline:
                raise RuntimeError(f"Welt {name} nicht gespeichert (Dialog bleibt offen)")

    def load_level(run: int, fresh: bytes, name: str) -> None:
        # Die Liste ist alphabetisch; der erste Eintrag ist der erwartete Name (wasmalt allein, danach nativ).
        left, top = LEFT + CASCADE * ((run + 1) % 3) + 399, TOP + CASCADE * ((run + 1) % 3) + 259
        guest.qmp.click(left + 160, top, *guest.size)
        time.sleep(2)
        capture(f"load-level-liste-{name}")
        guest.qmp.click(left, top - 100, *guest.size)
        time.sleep(10)
        capture(f"geladen-liste-{name}")
        guest.qmp.click(left, top + 213, *guest.size)
        time.sleep(2)
        guest.qmp.click(left, top + 213, *guest.size)
        world(f"geladen-{name}", run)
        time.sleep(5)
        loaded = view(capture(f"geladen-{name}-ruhig"), run)
        change = difference(fresh, loaded)
        guest.log(f"Speicherstand: {name} geladen, weicht von der frischen Welt um {change} Stichproben ab "
                  f"(Schwelle {threshold})")
        if change <= threshold:
            raise RuntimeError(f"Load level laedt {name} nicht")

    def wasm_save(run: int) -> None:
        mark = guest.mark()
        guest.launch("ClassiCube")
        guest.wait("APP classicube erstes Bild", 180, mark)
        time.sleep(3)
        launcher = view(capture(f"wasm-launcher-{run}"), run)
        guest.qmp.tap("ret")
        deadline = time.monotonic() + 120
        while difference(launcher, view(capture(f"wasm-launcher-verlassen-{run}"), run)) < len(launcher) // 24:
            if time.monotonic() > deadline:
                raise RuntimeError("Wasm: Enter im Launcher startet kein Spiel")
            time.sleep(1)
        world(f"wasm-welt-{run}", run)
        time.sleep(5)
        guest.qmp.tap("esc")
        time.sleep(3)
        save_level(run, "wasmalt")
        closed = guest.mark()
        guest.qmp.click(812 + CASCADE * ((run + 1) % 3), 100 + CASCADE * ((run + 1) % 3), *guest.size)
        guest.wait_finished("classicube", closed)
        guest.log("Speicherstand: Wasm-Fassung 1.1.0 hat wasmalt gespeichert und ist beendet")

    def native_save(first: int) -> int:
        # a) frische Welt (Seed 1), wasmalt laden, als nativ speichern
        run = first
        mark = start(run)
        fresh = idle_threshold(view(capture(f"frisch-{run}"), run), run)
        if f"LINUXRUN SAVE classicube" not in serial_since(mark):
            raise RuntimeError("Nativer Lauf ohne /save (LINUXRUN SAVE classicube fehlt)")
        guest.qmp.tap("esc")
        time.sleep(3)
        load_level(run, fresh, "wasmalt")
        guest.qmp.tap("esc")
        time.sleep(3)
        save_level(run, "nativ")
        seconds = close_window(run, mark)
        guest.log(f"Speicherstand: nativ gespeichert, geschlossen (exit 0, {seconds:.1f} s)")
        # b) Neustart laedt nativ
        run += 1
        mark = start(run)
        fresh = idle_threshold(view(capture(f"frisch-{run}"), run), run)
        guest.qmp.tap("esc")
        time.sleep(3)
        load_level(run, fresh, "nativ")
        guest.qmp.tap("esc")
        time.sleep(3)
        seconds = close_window(run, mark)
        guest.log(f"Speicherstand: nativ nach Neustart geladen, geschlossen (exit 0, {seconds:.1f} s)")
        return run + 1

    def check_disk() -> None:
        # "shutdown" haengt /data aus; unter KVM endet QEMU oft schon vor dem Loslassen der Taste (wie
        # test-classicube-desktop.py). Massgeblich ist der Exitcode von QEMU.
        try:
            guest.shell("shutdown")
        except ConnectionError:
            pass
        vm.wait(timeout=180)
        if vm.returncode != 0:
            raise RuntimeError(f"shutdown endete mit {vm.returncode}; Plattenstand unsicher")
        _, _, read = desktop.fat16(desktop.disk_raw(vm_dir))
        accounts = read.names(".zehos-apps/classicube")
        if len(accounts) != 1:
            raise RuntimeError(f"Ein Kontoordner erwartet: {accounts}")
        folder = f".zehos-apps/classicube/{accounts[0]}"
        sizes = []
        for name in ("wasmalt", "nativ"):
            data = read(f"{folder}/maps/{name}.cw")
            if not data:
                raise RuntimeError(f"maps/{name}.cw fehlt auf der Platte")
            nbt = gzip.decompress(data)
            if nbt[0] != 10 or nbt[3:3 + struct.unpack(">H", nbt[1:3])[0]] != b"ClassicWorld":
                raise RuntimeError(f"maps/{name}.cw ist keine ClassicWorld")
            sizes.append(f"{name}.cw {len(data)} Bytes")
        if not read(f"{folder}/options.txt"):
            raise RuntimeError("options.txt fehlt im App-Ordner")
        guest.log("Platte: " + ", ".join(sizes) + ", options.txt vorhanden")

    def memory_peak() -> tuple[int, int, int]:
        # LINUXRUN OUT traegt stdout hexkodiert; Zeilen koennen ueber mehrere Stuecke verteilt sein.
        text = linuxrun_text(serial_since(0))
        values = [(int(rss), int(size)) for rss, size in re.findall(r"ZEHOS_MEM peak VmRSS=(\d+) kB VmSize=(\d+) kB", text)]
        if not values:
            raise RuntimeError("Keine ZEHOS_MEM-Zeile (Testfassung mit TEST=1?)")
        return max(v[0] for v in values), max(v[1] for v in values), len(values)

    def multiplayer(first: int) -> None:
        nonlocal threshold
        server = classic.ClassicServer("127.0.0.1", 0)
        server.start()
        address, player = f"10.0.2.2:{server.port}", "zehos"
        joined = lambda mark: server_event(server, lambda e: e["type"] == "joined" and e["player"] == player, 120, mark,
                                           "Login am Classic-Testserver fehlt")
        try:
            # a) Verbinden, Welt, Bewegung, Block setzen/entfernen
            run = first
            started = open_launcher(run)
            mark = server.mark()
            direct_connect(run, address, player, True)
            click(run, 289, 279)
            login = joined(mark)
            world(f"mp-welt-{run}", run, 24)
            click(run, 399, 259)
            time.sleep(2)
            width, height = guest.size
            for dy in range(1, 9):
                guest.qmp.move(LEFT + CASCADE * ((run + 1) % 3) + 399, TOP + CASCADE * ((run + 1) % 3) + 259 + 25 * dy, width, height)
                time.sleep(.1)
            time.sleep(1)
            capture(f"mp-blick-boden-{run}")
            mark = server.mark()
            guest.qmp.hold("w", 0.8)
            server_event(server, lambda e: e["type"] == "position" and e["player"] == player and
                         (e["x"], e["z"]) != server.world.spawn()[::2], 30, mark, "Bewegung kommt nicht am Server an")
            mark = server.mark()
            button("right")
            placed = server_event(server, lambda e: e["type"] == "block" and e["mode"] == 1, 30, mark,
                                  "Gesetzter Block kommt nicht am Server an")
            capture(f"mp-block-gesetzt-{run}")
            mark = server.mark()
            button("left")
            removed = server_event(server, lambda e: e["type"] == "block" and e["mode"] == 0, 30, mark,
                                   "Entfernter Block kommt nicht am Server an")
            if (placed["x"], placed["y"], placed["z"]) != (removed["x"], removed["y"], removed["z"]):
                raise RuntimeError("Setzen und Entfernen betreffen verschiedene Bloecke")
            guest.log(f"Mehrspieler: Login von {login['player']}, Bewegung, Block {placed['x']},{placed['y']},"
                      f"{placed['z']} gesetzt und entfernt")
            # b) Schliessen bei offener Verbindung
            guest.qmp.tap("esc")
            time.sleep(2)
            mark = server.mark()
            seconds = close_window(run, started)
            server_event(server, lambda e: e["type"] == "disconnect" and e["player"] == player, 30, mark,
                         "Server bemerkt das Schliessen nicht")
            guest.log(f"Mehrspieler: bei offener Verbindung geschlossen (exit 0, {seconds:.1f} s), Server meldet Abgang")
            # c) Erneut verbinden, dann Serverausfall
            run += 1
            started = open_launcher(run)
            mark = server.mark()
            direct_connect(run, address, player, True)
            click(run, 289, 279)
            joined(mark)
            state = world(f"mp-welt-{run}", run, 24)
            state = idle_threshold(state, run)
            server.stop()
            guest.log("Mehrspieler: Server beendet")
            changed(state, "mp-abbruch-anzeige", "Verbindungsabbruch aendert die Anzeige nicht", run)
            guest.shell()
            guest.desktop()
            capture("mp-desktop-nach-ausfall")
            seconds = close_window(run, started)
            guest.log(f"Mehrspieler: nach Serverausfall geschlossen (exit 0, {seconds:.1f} s)")
            # d) Start gegen den geschlossenen Port
            run += 1
            joins = len([e for e in server.events if e["type"] == "joined"])
            started = open_launcher(run)
            before = direct_connect(run, address, player, True)
            threshold = 500
            click(run, 289, 279)
            changed(before, "mp-unerreichbar", "Launcher zeigt keine Fehlermeldung", run)
            time.sleep(3)
            capture("mp-unerreichbar-danach")
            if server.clients or len([e for e in server.events if e["type"] == "joined"]) != joins:
                raise RuntimeError("Server hat nach dem Stopp einen Client angenommen")
            seconds = close_window(run, started)
            guest.log(f"Mehrspieler: Start gegen geschlossenen Port, Fehleranzeige, geschlossen (exit 0, {seconds:.1f} s)")
        finally:
            server.stop()
            (vm_dir / "server-events.jsonl").write_text("".join(json.dumps(e) + "\n" for e in server.events),
                                                        encoding="utf-8")

    def wav_peak(offset: int) -> int:
        """Groesster Betrag der s16-Daten ab offset (QEMU schreibt in Pausen nichts; ab dem Kopf 44 Byte auf 4 Byte ausgerichtet)."""
        data = wav.read_bytes()[offset - offset % 4:]
        data = data[:len(data) - len(data) % 2]
        return max((abs(v) for v in struct.unpack(f"<{len(data) // 2}h", data)), default=0)

    def dig_sound(run: int, state: bytes, name: str) -> tuple[bytes, int]:
        """Block setzen, warten, Groesse merken, Block abbauen; Spitze der neuen Aufnahmedaten nach 2 s."""
        button("right")
        state = changed(state, f"{name}-gesetzt", "Rechtsklick setzt keinen Block", run)
        time.sleep(3)
        offset = wav.stat().st_size
        button("left")
        time.sleep(2)
        peak = wav_peak(offset)
        return changed(state, f"{name}-abgebaut", "Linksklick entfernt keinen Block", run), peak

    def sounds_off(run: int) -> None:
        """Pausenmenue > Options... > Misc options... > Sounds volume = 0, dann zurueck ins Spiel."""
        centre_x, centre_y = 399, 259
        guest.qmp.tap("esc")
        time.sleep(2)
        click(run, centre_x - 160, centre_y - 50)
        time.sleep(1)
        click(run, centre_x - 160, centre_y - 100)
        time.sleep(1)
        click(run, centre_x - 160, centre_y)
        time.sleep(1)
        capture("ton-eingabe")
        guest.qmp.tap("end")
        for _ in range(5):
            guest.qmp.tap("backspace")
        guest.qmp.tap("0")
        guest.qmp.tap("ret")
        time.sleep(1)
        capture("ton-null")
        # Zurueck ueber den Knopf unten statt Esc (Esc bei freiem Zeiger schaltet der Desktop auf die Textshell):
        # "Done" (Misc options), "Done" (Options), "Back to game" (Spielmenue) liegen an derselben Stelle.
        for name in ("ton-done-misc", "ton-done-options", "ton-zurueck"):
            click(run, centre_x, centre_y + 213)
            time.sleep(1)
            capture(name)

    def measure(run: int) -> int:
        """N5-I: ein Start ohne Eingabe, Messzeilen der Testfassung aus stdout; Mittel ueber die letzten 60 s."""
        mark = start(run)
        time.sleep(args.messen)
        guest.qmp.tap("esc")
        time.sleep(3)
        close_window(run, mark)
        # Erst nach dem Ende lesen: Bei Menuestarts ist stdout kein Terminal, musl puffert voll und leert beim Exit.
        text = linuxrun_text(serial_since(mark))
        rows = re.findall(r"(\d+)\.(\d) fps, je Bild: Raster (\d+), Mesh (\d+), Present (\d+), Rest (\d+) ms", text)
        for row in rows:
            print(f"Bericht {row[0]}.{row[1]} fps, Raster {row[2]}, Mesh {row[3]}, Present {row[4]}, Rest {row[5]} ms", flush=True)
        # 12 Berichte zu je 5 s; der letzte kann das Pausenmenue (Esc vor dem Schliessen) enthalten und zaehlt nicht.
        last = rows[-13:-1]
        if len(last) < 12:
            print(f"CLASSICUBE_NATIVE_MESSUNG FAIL nur {len(rows)} Berichte; Protokolle: {work}", flush=True)
            return 1
        def mean(i: int) -> float:
            return sum(int(r[i]) for r in last) / len(last)
        fps = sum(int(r[0]) + int(r[1]) / 10 for r in last) / len(last)
        print(f"CLASSICUBE_NATIVE_MESSUNG letzte 60 s: avg fps {fps:.1f}, je Bild Raster {mean(2):.1f}, Mesh {mean(3):.1f}, "
              f"Present {mean(4):.1f}, Rest {mean(5):.1f} ms ({len(rows)} Berichte); Protokolle: {work}", flush=True)
        return 0

    try:
        guest.wait("Desktop ist bereit", 240)
        guest.connect()
        guest.login(first=True)
        guest.shell()
        if not args.no_multiplayer:
            guest.dhcp()
        base = 0
        if args.wasm_package:
            guest.pkg("install-local /data/pkgs/classicube/1.1.0", "classicube 1.1.0 installiert.")
            guest.desktop()
            wasm_save(0)
            guest.shell()
            base = 1
        guest.pkg("update --from /data/repo1", "Katalog geladen (Generation 1, 2 Pakete).", 300)
        built = tomllib.loads((args.build / "classicube/manifest.toml").read_text(encoding="utf-8"))
        guest.pkg("install --from /data/repo1 classicube",
                  f"classicube {built['version']}-r{built['release']} installiert (nativ, mit musl 1.2.6-r3).", 300)
        guest.desktop()

        if args.messen:
            return measure(base)
        for run in range(base, base + args.starts):
            mark = start(run)
            if run == base:
                # Messanzeige (Testfassung) alle 5 s im Chat; zwei Fenster abwarten und fotografieren.
                time.sleep(12)
                capture("messung")
                guest.qmp.click(LEFT + CASCADE * ((run + 1) % 3) + 399, TOP + CASCADE * ((run + 1) % 3) + 259, *guest.size)
                time.sleep(2)
                state = idle_threshold(view(capture("nach-fang"), run), run)
                guest.qmp.hold("w", 1.5)
                state = changed(state, "bewegung-w", "W veraendert die Ansicht nicht", run)
                width, height = guest.size
                for dx in range(1, 9):
                    guest.qmp.move(LEFT + CASCADE * ((run + 1) % 3) + 399 + 20 * dx, TOP + CASCADE * ((run + 1) % 3) + 259, width, height)
                    time.sleep(.1)
                state = changed(state, "blick-maus", "Mausbewegung dreht den Blick nicht", run)
                for dy in range(1, 9):
                    guest.qmp.move(LEFT + CASCADE * ((run + 1) % 3) + 399 + 160, TOP + CASCADE * ((run + 1) % 3) + 259 + 55 * dy, width, height)
                    time.sleep(.1)
                state = changed(state, "blick-boden", "Blick nach unten veraendert die Ansicht nicht", run)
                button("right")
                state = changed(state, "block-gesetzt", "Rechtsklick setzt keinen Block", run)
                button("left")
                changed(state, "block-entfernt", "Linksklick entfernt keinen Block", run)
                guest.log("Bewegung, Mausblick, Block setzen und entfernen")
                if args.audio:
                    state, peak = dig_sound(run, view(capture("vor-ton"), run), "ton-an")
                    if peak <= 1000:
                        raise RuntimeError(f"Block abbauen: kein Ton in der Aufnahme (Spitze {peak})")
                    sounds_off(run)
                    # Nach dem Menue ist der Zeiger frei; Klick in die Mitte faengt ihn wieder.
                    guest.qmp.click(LEFT + CASCADE * ((run + 1) % 3) + 399, TOP + CASCADE * ((run + 1) % 3) + 259, *guest.size)
                    time.sleep(2)
                    _, silent = dig_sound(run, view(capture("vor-stumm"), run), "ton-aus")
                    if silent > 1000:
                        raise RuntimeError(f"Sounds-Lautstaerke 0: trotzdem Ton (Spitze {silent})")
                    guest.log(f"Ton: Abbauen Spitze {peak}, mit Lautstaerke 0 Spitze {silent}")
            # Esc gibt den Zeiger frei und oeffnet das Pausenmenue; danach ist das X erreichbar.
            guest.qmp.tap("esc")
            time.sleep(3)
            capture(f"pausenmenue-{run}")
            seconds = close_window(run, mark)
            if run == base and not args.audio:
                # stdout erst nach dem Ende vollstaendig (musl puffert); genau eine Meldung je Start.
                lines = linuxrun_text(serial_since(mark)).count("ZEHOS_AUDIO kein Audiogeraet")
                if lines != 1:
                    raise RuntimeError(f"ohne Audiogeraet {lines}x ZEHOS_AUDIO statt einmal")
                guest.log("Ohne Audiogeraet: stumm, eine Meldung")
            guest.log(f"Start {run - base + 1}: ueber X beendet (exit 0, {seconds:.1f} s, kein Signal)")
        following = base + args.starts
        if args.wasm_package:
            following = native_save(following)
        if not args.no_multiplayer:
            multiplayer(following)
        rss, size, count = memory_peak()
        guest.log(f"Speicher: hoechstens VmRSS {rss} kB ({rss / 1024:.1f} MiB), VmSize {size} kB "
                  f"({size / 1024:.1f} MiB) ueber {count} Starts")
        if args.wasm_package:
            check_disk()
        print(f"CLASSICUBE_NATIVE_GUEST PASS {args.starts} Starts"
              f"{'' if args.no_multiplayer else ' + Mehrspieler'}{' + Speicherstand' if args.wasm_package else ''}"
              f"; VmRSS max {rss} kB; Protokolle: {work}", flush=True)
        return 0
    except (RuntimeError, TimeoutError, StopIteration, AssertionError) as error:
        if guest.qmp:
            capture("fehler")
        print(f"CLASSICUBE_NATIVE_GUEST FAIL {error}; Protokolle: {work}", flush=True)
        return 1
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()


if __name__ == "__main__":
    sys.exit(main())
