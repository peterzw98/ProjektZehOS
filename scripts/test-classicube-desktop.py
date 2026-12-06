#!/usr/bin/env python3
"""Prueft das ClassiCube-Paket als Testpaket in einer frischen QEMU-Platte.

Das ISO muss mit dem oeffentlichen Gegenstueck von --key (ausschliesslich Testschluessel) gebaut sein.
--package bezeichnet die unsignierten Paketdateien des Ports (Wasm und Ressourcen).
Das Paket mit build.py --world-seed 1 bauen: Die Schritte sind fuer diese feste Welt abgestimmt (offene Wiese am
Spawnpunkt); mit Zufallswelt stand der Spieler etwa in einer Baumkrone oder Wasser trieb die Schwelle hoch.
Fuer das veroeffentlichte Paket (Zufallswelt) wiederholt das Skript nur das Blocksetzen mit gedrehtem Blick.
Vorhandene VM-Images werden nicht gelesen. Bilder/Protokolle bleiben unter .tools/classicube-guest/ erhalten.
Ablauf: lokal installieren, Start aus dem Menue, Launcher "Singleplayer", Welt sichtbar, Bewegung (W), Blick per Maus,
Block entfernen (links) und setzen (rechts), "Save level" im Pausenmenue, Schliessen ueber das Fenster, drei Starts
mit freiem Speicher. Ohne --storage muss das Speichern scheitern, ohne das Spiel zu beenden. Mit --storage erhaelt das
Paket den App-Speicher /save (Etappe 13.4): die Welt wird mit einem zusaetzlich gesetzten Block gespeichert, im
zweiten Start ueber "Load level" gefunden und geladen; danach liest das Skript options.txt (Sichtweite per F
umgeschaltet) und die Welt aus der Testplatte. --disk-full fuellt die Platte vorab, Speichern muss dann scheitern.
--unmount (mit --storage) haengt /data per "disk unmount" aus, waehrend die App laeuft: Der Benutzer wird abgemeldet,
die App endet sauber, die Anzeige ist gesperrt und die Textshell bedienbar. "disk mount" ist ohne Konten (liegen auf
/data) abgelehnt; nach "reboot" und Anmeldung muss "Load level" die gespeicherte Welt laden.
--quota (mit --storage) prueft die Quote des App-Speichers (64 MiB): ClassiCube einmal starten und schliessen (legt den
Kontoordner mit zufaelliger ID an), herunterfahren, auf dem Host Fuelldateien in diesen Ordner kopieren (mtools), bis nur
noch 16 KiB Quote frei sind, die Platte aber Hunderte MiB frei hat; neu booten, "Save level" muss scheitern, keine Welt
auf der Platte entstehen und die App ueber X schliessen.
"""
import argparse
import gzip
import importlib.util
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("package_guest", ROOT / "scripts/test-wasm-doom-desktop.py")
tools = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tools)


# Grenzen und Ordneranteil aus ProjektZeh/Storage/AppSave/AppSaveStore.cs (AppSaveLimits, DirectoryBytes); dort geaendert,
# hier mitziehen.
QUOTA_BYTES = 64 * 1024 * 1024
QUOTA_FILE_BYTES = 16 * 1024 * 1024
QUOTA_DIRECTORY_BYTES = 32 * 1024
# Rest nach dem Fuellen: Die leere Datei beim Anlegen (O_CREAT, 0 Bytes) passt noch, die Welt (rund 75 KB) nicht mehr.
QUOTA_REST = 16 * 1024


def quota_fillers(used: int, rest: int = QUOTA_REST) -> list[int]:
    """Groessen der Fuelldateien, nach denen von der Quote genau rest Bytes frei bleiben. Keine ueber 16 MiB: Die Belegung
    zaehlt zwar jede Groesse, eine groessere Datei waere aber keine, die eine App selbst schreiben koennte."""
    total = QUOTA_BYTES - used - rest
    if total <= 0:
        raise ValueError(f"App-Speicher belegt schon {used} Bytes; Quote {QUOTA_BYTES}, Rest {rest}")
    sizes = [QUOTA_FILE_BYTES] * (total // QUOTA_FILE_BYTES)
    return sizes + ([total % QUOTA_FILE_BYTES] if total % QUOTA_FILE_BYTES else [])


# Das veroeffentlichte Paket erzeugt eine Zufallswelt; steht der Spieler etwa vor einer Steinwand, aendert ein gesetzter
# Steinblock das Bild kaum. Vor jedem weiteren Versuch dreht der Blick waagrecht (Mauspixel, rund 0,15 Grad je Pixel):
# erst weit nach rechts, dann zurueck auf etwa die halbe Strecke. Mehr Versuche verdecken eher einen echten Fehler.
BLOCK_TURNS = (1200, -600)
# Zeiger nach dem Blick zum Boden (waagrecht 160 Pixel rechts der Inhaltsmitte); die Drehungen muessen innerhalb der
# QEMU-Anzeige bleiben, sonst kappt das Tablet die Koordinate und die Drehung faellt kleiner aus.
BLOCK_POINTER_X = 33 + 399 + 160
SCREEN_WIDTH = 1920


def settled(snap, differs, what, tries=5):
    """Nimmt per snap() Bilder (etwa eins je 3 s; unter TCG kommt mitunter weniger als ein Bild je Sekunde), bis zwei aufeinanderfolgende sich nicht unterscheiden, und liefert
    das letzte. Unter TCG kommt das Ende einer Drehung erst spaeter an; ein frueher genommenes Vergleichsbild liesse
    dieses Nachzeichnen als gesetzten Block zaehlen."""
    before = snap()
    for _ in range(tries):
        after = snap()
        if not differs(before, after):
            return after
        before = after
    raise AssertionError(f"Ansicht kommt {what} in {tries + 1} Bildern nicht zur Ruhe")


def place_block(place, turn, turns=BLOCK_TURNS):
    """Ruft place(versuch) bis zu len(turns)+1 mal, davor ab dem zweiten Versuch turn(pixel). place liefert die Ansicht
    nach dem Rechtsklick, wenn sie sich ueber die Schwelle geaendert hat, sonst None. Ergebnis: (Ansicht, Versuche)."""
    for attempt in range(1, len(turns) + 2):
        if attempt > 1:
            turn(turns[attempt - 2])
        after = place(attempt)
        if after is not None:
            return after, attempt
    raise AssertionError(f"Rechtsklick setzt keinen Block, auch nicht nach {len(turns)} Blickwechseln")


def inject(raw: Path, folder: str, sizes: list[int], work: Path) -> None:
    """Kopiert Fuelldateien (Nullen) per mcopy in einen Ordner der FAT-Partition der Rohplatte."""
    with raw.open("rb") as image:
        offset = struct.unpack_from("<I", image.read(512), 446 + 8)[0] * 512
    for index, size in enumerate(sizes):
        source = work / f"quota-{index}.bin"
        with source.open("wb") as filler:
            filler.truncate(size)
        subprocess.run(["mcopy", "-i", f"{raw}@@{offset}", str(source), f"::/{folder}/quota-{index}.bin"], check=True)
        source.unlink()


def disk_raw(work: Path) -> Path:
    """Rohkopie der Datenplatte (qcow2 -> raw) zum Lesen auf dem Host."""
    tool, environment = tools.qemu_img()
    raw = work / "data.raw"
    subprocess.run([*tool, "convert", "-O", "raw", str(work / "data.qcow2"), str(raw)], check=True, env=environment)
    return raw


def fat16(raw: Path):
    """Minimaler Leser fuer die vvfat-Testplatte (MBR, eine FAT16-Partition): freie Bytes, Clustergroesse und eine
    Funktion, die eine Datei per Pfad (lange Namen, Grossschreibung egal) liest oder None liefert."""
    data = raw.read_bytes()
    start = struct.unpack_from("<I", data, 446 + 8)[0] * 512
    sector, per_cluster, reserved, fats, roots, total, _, fat_sectors = struct.unpack_from("<HBHBHHBH", data, start + 11)
    assert fat_sectors > 0 and roots > 0, "Nur FAT16 (vvfat-Testplatte) wird gelesen"
    total = total or struct.unpack_from("<I", data, start + 32)[0]
    cluster = sector * per_cluster
    fat = start + reserved * sector
    root = fat + fats * fat_sectors * sector
    first = root + roots * 32
    clusters = (total * sector - (first - start)) // cluster
    table = struct.unpack_from(f"<{clusters + 2}H", data, fat)

    def chain(number):
        seen = set()
        while 2 <= number < 0xFFF8:
            assert number not in seen and number < len(table), f"FAT-Kette defekt bei Cluster {number}"
            seen.add(number)
            yield data[first + (number - 2) * cluster:first + (number - 1) * cluster]
            number = table[number]

    def entries(raw_dir):
        long_name = []
        for offset in range(0, len(raw_dir), 32):
            entry = raw_dir[offset:offset + 32]
            if entry[0] == 0:
                return
            if entry[0] == 0xE5:
                long_name = []
            elif entry[11] == 0x0F:
                part = (entry[1:11] + entry[14:26] + entry[28:32]).decode("utf-16-le").split("\0")[0]
                long_name = [part] + ([] if entry[0] & 0x40 else long_name)
            else:
                base, extension = (entry[0:8].decode("ascii", "replace").rstrip(),
                                   entry[8:11].decode("ascii", "replace").rstrip())
                short = base + ("." + extension if extension else "")
                yield ("".join(long_name) or short).lower(), entry[11], \
                    struct.unpack_from("<H", entry, 26)[0], struct.unpack_from("<I", entry, 28)[0]
                long_name = []

    def read(path):
        current = data[root:first]
        for index, name in enumerate(path.lower().split("/")):
            found = next((e for e in entries(current) if e[0] == name), None)
            if found is None:
                return None
            current = b"".join(chain(found[2]))
            if index == len(path.split("/")) - 1:
                return current if found[1] & 0x10 else current[:found[3]]
        return current

    def usage(path):
        """Belegung eines Ordners wie AppSaveStore.Usage: (Bytes, Eintraege), Dateigroessen plus 32 KiB je Ordner.
        Ein .zehos-Name (Sicherung des Dateidienstes) zaehlt selbst nicht, sein Inhalt aber wie im Kernel schon."""
        total, count = 0, 0
        for name, attributes, _, size in entries(read(path)):
            if name in (".", "..") or attributes & 0x08:
                continue
            hidden = name.startswith(".zehos-")
            if attributes & 0x10:
                inner = usage(f"{path}/{name}")
                total, count = total + inner[0], count + inner[1]
            if hidden:
                continue
            count += 1
            total += QUOTA_DIRECTORY_BYTES if attributes & 0x10 else size
        return total, count

    def names(path):
        """Namen in einem Ordner (fuer den Kontoordner mit unbekannter ID)."""
        directory = read(path)
        return [] if directory is None else [e[0] for e in entries(directory) if e[0] not in (".", "..")]

    read.names = names
    read.usage = usage
    return table[2:].count(0) * cluster, cluster, read


def main():
    # N5-K Stufe 2 (#867): Wasm-Pakete lassen sich nicht mehr installieren (pkg install-local entfaellt); das Skript
    # bleibt nur fuer die Hilfsfunktionen und Skripttests, die es laden.
    sys.exit("test-classicube-desktop.py: entfaellt mit N5-K Stufe 2 (#867), Wasm-Pakete lassen sich nicht mehr installieren")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--iso", type=Path, required=True)
    parser.add_argument("--package", type=Path, required=True)
    parser.add_argument("--key", type=Path, required=True)
    parser.add_argument("--entry", default="classicube.wasm", help="Wasm-Datei im Paketverzeichnis")
    parser.add_argument("--accel", choices=["tcg", "whpx", "kvm"], default="tcg")
    # Paket aus build.py --raster-toggle: F8 wechselt zwischen Kernel- und Gast-Rasterisierung derselben Szene.
    parser.add_argument("--raster-compare", action="store_true")
    parser.add_argument("--storage", action="store_true", help="Paket mit capability=storage: Welt speichern und laden")
    parser.add_argument("--disk-full", action="store_true", help="mit --storage: fast volle Datenplatte, Speichern scheitert")
    parser.add_argument("--unmount", action="store_true", help="mit --storage: /data waehrend der App aushaengen")
    parser.add_argument("--quota", action="store_true", help="mit --storage: Quote vorbelegen, Speichern scheitert")
    args = parser.parse_args()
    if (args.disk_full or args.unmount or args.quota) and not args.storage:
        parser.error("--disk-full, --unmount und --quota brauchen --storage")
    if args.disk_full + args.unmount + args.quota > 1:
        parser.error("--disk-full, --unmount und --quota schliessen sich aus")
    if args.quota and not shutil.which("mcopy"):
        parser.error("--quota braucht mcopy (mtools)")
    work = ROOT / ".tools/classicube-guest" / uuid.uuid4().hex[:12]
    work.mkdir(parents=True)
    files = [str(p.resolve()) + "=" + p.relative_to(args.package).as_posix()
             for p in sorted(args.package.rglob("*")) if p.is_file()]
    subprocess.run([sys.executable, str(ROOT / "scripts/build-package.py"), "package", "--key", str(args.key.resolve()),
                    "--repo", str(work / "seed/pkgs"), "--id", "classicube", "--version", "1.0.0", "--name", "ClassiCube",
                    "--entry", args.entry, "--min-kernel", "0.2.22", *(["--storage"] if args.storage else []), *files],
                   check=True)
    tools.create_disk(work / "seed", work / "data.qcow2")
    if args.disk_full:
        # Die Quote laesst sich nicht vorbelegen: Der Kontoordner traegt eine bei der Ersteinrichtung gewuerfelte ID.
        # Stattdessen fuellt eine Datei die Platte so weit, dass Installation, Anmeldung und Ordner noch passen
        # (Paket plus rund 15 Cluster, gemessen 13), die gespeicherte Welt (rund 75 KB, 10 Cluster) aber nicht mehr.
        free, cluster, _ = fat16(disk_raw(work))
        package = sum(-(-p.stat().st_size // cluster) for p in (work / "seed/pkgs/classicube/1.0.0").rglob("*") if p.is_file())
        with (work / "seed/fuellung.bin").open("wb") as filler:
            filler.truncate(free - (package + 20) * cluster)
        tools.create_disk(work / "seed", work / "data.qcow2")
    port = tools.free_port()
    vm = tools.start_qemu(args.iso.resolve(), work / "data.qcow2", work, port, args.accel, None)
    guest = tools.Guest(work, port, "", time.monotonic())
    step = 0

    def capture(name):
        nonlocal step
        step += 1
        ppm = work / "screen.ppm"
        guest.qmp.command("screendump", {"filename": str(ppm)})
        header, size, maximum, pixels = ppm.read_bytes().split(b"\n", 3)
        assert header == b"P6" and maximum == b"255", "Unerwartetes QEMU-Bildformat"
        guest.size = tuple(map(int, size.split()))
        guest.qmp.shot(work / f"{step:02d}-{name}.png")
        return pixels

    # Erstes Paketfenster 800x560 bei 32,80, Inhalt 798x519 ab 33,120 (wie NetSurf/Doom).
    # Verglichen wird ein Ausschnitt um das Fadenkreuz, damit ziehende Wolken am Rand nicht zaehlen.
    def view(pixels):
        width, _ = guest.size
        left, top = 33 + 199, 120 + 130
        return b"".join(pixels[(row*width+left)*3:(row*width+left+400)*3] for row in range(top, top+260))

    def world(name):
        deadline = time.monotonic() + 120
        while True:
            region = view(capture(name))
            # Himmel und Gelaende ergeben viele Farben; Lade- oder Leerbild nur wenige.
            colours = {region[i:i+3] for i in range(0, len(region), 3*7)}
            if len(colours) >= 32:
                return region
            if time.monotonic() > deadline:
                raise AssertionError(f"{name}: keine Welt sichtbar ({len(colours)} Farben im Ausschnitt)")
            time.sleep(1)

    def difference(first, second):
        return sum(first[i:i+3] != second[i:i+3] for i in range(0, len(first), 3*4))

    # Wasser, Lava und nachladende Chunks aendern das Bild auch ohne Eingabe. Eine Eingabe gilt erst, wenn sie
    # deutlich mehr Pixel aendert als ein gleich langes Kontrollfenster ohne Eingabe (siehe idle_threshold).
    threshold = 0

    def idle_threshold(before):
        # Unter TCG laedt die Welt noch Sekunden nach; erst wenn ein Kontrollfenster ruhig ist, taugt es als Schwelle.
        nonlocal threshold
        for attempt in range(10):
            time.sleep(3)
            idle = view(capture("kontrolle-ohne-eingabe"))
            change = difference(before, idle)
            if change < 2000:
                break
            before = idle
        threshold = max(2 * change, 500)
        return idle

    def changed(before, name, message, seconds=30):
        # Unter TCG dauert ein Bild bis zu einigen Sekunden (unter Wasser mehr); auf das naechste Bild warten.
        # Ohne message liefert ein Ablauf None statt eines Fehlers (Wiederholung beim Blocksetzen).
        deadline = time.monotonic() + seconds
        while True:
            time.sleep(1)
            after = view(capture(name))
            if difference(before, after) > threshold:
                return after
            if time.monotonic() >= deadline:
                assert message is None, f"{message} (Schwelle {threshold} Pixel)"
                return None

    def start():
        # Menuesuche nach dem Menueeintrag; die serielle Marke nennt die Paket-ID.
        mark = guest.mark()
        guest.launch("ClassiCube")
        guest.wait("APP classicube erstes Bild", 180, mark)
        # Erst zeigt der Launcher; "Singleplayer" liegt 110 Pixel unter der Mitte des Inhalts (798x519). Jeder Start
        # versetzt das Fenster um 28 Pixel.
        time.sleep(3)
        launcher = view(capture("launcher"))
        run = launches.pop(0)
        offset = 28 * run
        if run == 0:
            # Enter ohne gewaehltes Widget startet Singleplayer (onEnterWidget); vorher zeigte es auf das unter
            # ZehOS ausgeblendete "Sign in" ohne OnClick und beendete die App mit einem Trap.
            guest.qmp.tap("ret")
        else:
            guest.qmp.click(33+399+offset, 120+259+110+offset, *guest.size)
        # Die verrauschte Launcher-Flaeche hat selbst viele Farben; erst wenn sie verschwunden ist, zaehlt world().
        deadline = time.monotonic() + 60
        while difference(launcher, view(capture("launcher-verlassen"))) < len(launcher) // 24:
            assert time.monotonic() < deadline, "Singleplayer im Launcher startet kein Spiel"
            time.sleep(1)

    launches = [0, 1, 2]

    def serial_since(mark):
        return (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]

    def storage_change(command):
        # Aus dem Pausenmenue per Esc in die Textshell (der Zeiger ist dort schon frei); disk meldet seriell
        # "Laufwerksaenderung abgeschlossen." nur bei Erfolg.
        mark = guest.mark()
        guest.shell(command)
        guest.wait("Laufwerksaenderung abgeschlossen.", 60, mark)

    def shutdown():
        # "shutdown" haengt /data aus und schreibt die Puffer; ein Abbruch der VM koennte Eintraege verlieren.
        try:
            guest.shell("shutdown")
        except ConnectionError:
            # Unter KVM schaltet der Gast schon beim Druecken von Enter ab; das Loslassen per QMP erreicht dann
            # kein QEMU mehr. Ob das Herunterfahren sauber war, entscheidet allein der Exitcode.
            pass
        vm.wait(timeout=120)
        assert vm.returncode == 0, f"shutdown endete mit {vm.returncode}; Plattenstand unsicher"

    def close(run, name):
        # Ist das Fenster beim Start aktiv, faengt ClassiCube die Maus; Esc gibt sie frei, dann ist X erreichbar.
        mark = guest.mark()
        guest.qmp.click(812+28*run, 100+28*run, *guest.size)
        time.sleep(2)
        capture(name)
        guest.wait_finished("classicube", mark)

    def button(name):
        for down in (True, False):
            guest.qmp.command("input-send-event", {"events":[{"type":"btn", "data":{"button":name,"down":down}}]})
            time.sleep(.15)

    # Pausenmenue (Menus.c, Ankerpunkt Inhaltsmitte 399,259): "Load level..." bei +160,0, "Save level..." bei +160,+50;
    # im Speicherdialog "Save" bei 0,+20, in der Liste von "Load level" der erste Eintrag bei 0,-100.
    def save_level(run, expect_saved):
        left, top = 33 + 399 + 28*run, 120 + 259 + 28*run
        pause = view(capture("pausenmenue-speichern"))
        guest.qmp.click(left + 160, top + 50, *guest.size)
        time.sleep(2)
        dialog = view(capture("speichern-dialog"))
        assert difference(pause, dialog) > len(pause) // 120, "Save level... oeffnet keinen Dialog"
        # Das Namensfeld ist gewaehlt und enthaelt den Weltnamen.
        guest.qmp.tap("end")
        for _ in range(24):
            guest.qmp.tap("backspace", hold=0.02)
        guest.qmp.text("zehtest")
        guest.qmp.click(left, top + 20, *guest.size)
        # Nach Erfolg kehrt ClassiCube ins Pausenmenue zurueck, nach einem Fehler bleibt der Dialog (Fehler im Chat).
        # Komprimieren und Schreiben dauern unter wasm3 einige Sekunden.
        deadline = time.monotonic() + 30
        while True:
            time.sleep(2)
            after = view(capture("gespeichert" if expect_saved else "speichern-abgelehnt"))
            saved = difference(pause, after) < difference(dialog, after)
            if saved or time.monotonic() > deadline:
                break
        assert saved == expect_saved, "Welt gespeichert" if saved else "Speichern scheitert"

    def load_level(run, fresh):
        # Die Liste bleibt nach dem Laden offen; "Done" (unten, 0,+213) fuehrt ins Pausenmenue, "Back to game" liegt
        # an derselben Stelle. Die geladene Welt traegt den vor dem Speichern gesetzten Block und den gespeicherten
        # Spawnpunkt; sie muss sich deshalb deutlich von der frisch erzeugten Welt unterscheiden.
        left, top = 33 + 399 + 28*run, 120 + 259 + 28*run
        guest.qmp.click(left + 160, top, *guest.size)
        time.sleep(2)
        capture("load-level-liste")
        guest.qmp.click(left, top - 100, *guest.size)
        time.sleep(10)
        capture("welt-geladen-liste")
        guest.qmp.click(left, top + 213, *guest.size)
        time.sleep(2)
        guest.qmp.click(left, top + 213, *guest.size)
        loaded = world("welt-geladen")
        time.sleep(5)
        loaded = view(capture("welt-geladen-ruhig"))
        change = difference(fresh, loaded)
        print(f"Geladene Welt weicht von der frisch erzeugten um {change} Stichproben ab (Schwelle {threshold})",
              flush=True)
        assert change > threshold, "Load level laedt die gespeicherte Welt nicht"

    try:
        guest.wait("Desktop ist bereit", 180)
        guest.connect()
        capture("boot")
        guest.login(first=True)
        guest.shell()
        guest.pkg("install-local /data/pkgs/classicube/1.0.0", "classicube 1.0.0 installiert.")
        guest.desktop()
        memory_mark = guest.mark()
        app_mark = memory_mark
        if args.quota:
            # Erster Start legt den Kontoordner (zufaellige ID) samt maps an; erst danach laesst er sich fuellen.
            start()
            world("welt")
            guest.qmp.tap("esc")
            time.sleep(3)
            close(0, "schliessen-vor-quote")
            shutdown()
            raw = disk_raw(work)
            _, _, read = fat16(raw)
            accounts = read.names(".zehos-apps/classicube")
            assert len(accounts) == 1, f"Ein Kontoordner erwartet: {accounts}"
            folder = f".zehos-apps/classicube/{accounts[0]}"
            used, count = read.usage(folder)
            sizes = quota_fillers(used)
            inject(raw, folder, sizes, work)
            free, _, read = fat16(raw)
            assert read.usage(folder)[0] == QUOTA_BYTES - QUOTA_REST, "Fuellung trifft die Quote nicht"
            print(f"Quote vorbelegt: {used} Bytes in {count} Eintraegen, dazu {len(sizes)} Fuelldateien "
                  f"({sum(sizes)} Bytes); Rest {QUOTA_REST} Bytes, Platte frei {free} Bytes", flush=True)
            tool, environment = tools.qemu_img()
            subprocess.run([*tool, "convert", "-f", "raw", "-O", "qcow2", str(raw), str(work / "data.qcow2")],
                           check=True, env=environment)
            # Der zweite QEMU-Lauf legt serial.log neu an; das Protokoll des ersten bleibt daneben erhalten.
            (work / "serial.log").rename(work / "serial-vor-quote.log")
            port = tools.free_port()
            vm = tools.start_qemu(args.iso.resolve(), work / "data.qcow2", work, port, args.accel, None)
            guest = tools.Guest(work, port, "", time.monotonic())
            guest.wait("Desktop ist bereit", 180)
            guest.connect()
            guest.login(first=False)
            launches[:] = [0]
            start()
            world("welt-nach-quote")
            guest.qmp.tap("esc")
            time.sleep(3)
            save_level(0, False)
            # Fenster schliessen geht nur, solange die App Ereignisse verarbeitet; shutdown danach braucht den Desktop.
            close(0, "schliessen-nach-quote")
            shutdown()
            free, _, read = fat16(disk_raw(work))
            assert read(folder + "/maps") is not None, "maps fehlt: /save war nicht aktiv"
            # O_CREAT legt die Datei leer an (0 Bytes passen in den Rest), erst das Schreiben der Welt scheitert.
            world_file = read(folder + "/maps/zehtest.cw")
            assert not world_file, f"Trotz voller Quote {len(world_file)} Bytes in maps/zehtest.cw"
            # Mit so viel freiem Platz kann nur die Quote das Speichern abgelehnt haben, nicht die Platte.
            assert free > 64 * 1024 * 1024, f"Platte hat nur {free} Bytes frei; Ablehnung nicht eindeutig die Quote"
            print("CLASSICUBE_GUEST PASS: lokal installieren, Start aus Menue, Quote auf dem Host bis auf "
                  f"{QUOTA_REST} Bytes vorbelegt, nach Neustart Save level abgelehnt ohne Abbruch, keine Welt auf der "
                  f"Platte ({'leere Datei' if world_file is not None else 'keine Datei'}), Platte frei {free} Bytes, "
                  "Schliessen ueber X, shutdown", flush=True)
            print("Bildschirmfotos visuell pruefen.", flush=True)
            return 0
        start()
        state = world("welt")
        # Measure_ZehOS.c meldet alle 5 s Bildrate und Anteile im Chat; zwei Berichtsfenster abwarten.
        time.sleep(12)
        capture("messung")
        if args.raster_compare:
            # Ein Lauf, zwei Rasterwege: Bild und Messzeile mit Kernel (Standard), dann mit SoftGPU im Gast.
            kernel = view(capture("raster-kernel"))
            guest.qmp.tap("f8")
            time.sleep(12)
            software = view(capture("raster-softgpu"))
            samples = len(kernel) // (3 * 4)
            print(f"RASTER_COMPARE abweichend {difference(kernel, software)} von {samples} Stichproben "
                  "(Wasser, Wolken und Nachladen aendern sich auch ohne Wechsel)", flush=True)
            guest.qmp.tap("f8")
            time.sleep(3)
        # Klick in den Inhalt startet den Zeigerfang (relative Maus, poll_event Typ 9). Hat ClassiCube die Maus beim
        # Start schon gefangen, wirkt er als Spielklick; der Ausgangszustand wird deshalb erst danach aufgenommen.
        guest.qmp.click(33+399, 120+259, *guest.size)
        time.sleep(2)
        state = idle_threshold(view(capture("nach-fang")))
        guest.qmp.hold("w", 1.5)
        state = changed(state, "bewegung-w", "W veraendert die Ansicht nicht")
        # hypothese: der Kernel bildet aus absoluten Tablet-Bewegungen die relativen Deltas; sonst auf "rel" umstellen.
        width, height = guest.size
        for dx in range(1, 9):
            guest.qmp.move(33+399+20*dx, 120+259, width, height)
            time.sleep(.1)
        state = changed(state, "blick-maus", "Mausbewegung dreht den Blick nicht")
        # Nach unten blicken, damit Block-Klicks sicher den Boden treffen. Mit 25 Pixeln je Schritt lag das Ziel an der
        # Reichweitengrenze (rund 5 Bloecke); je nach Laufweite von W fiel der Rechtsklick dann ins Leere.
        for dy in range(1, 9):
            guest.qmp.move(BLOCK_POINTER_X, 120+259+55*dy, width, height)
            time.sleep(.1)
        state = changed(state, "blick-boden", "Blick nach unten veraendert die Ansicht nicht")
        # Erst setzen, dann denselben Block entfernen: Ein entfernter Block direkt vor dem Spieler laesst sich nicht
        # wieder setzen (ClassiCube verbietet Bloecke im Spielerkoerper).
        pointer = [BLOCK_POINTER_X, 120+259+55*8]

        def calm(name, what):
            def snap():
                time.sleep(3)
                return view(capture(name))
            return settled(snap, lambda first, second: difference(first, second) > threshold, what)

        assert width == SCREEN_WIDTH, f"BLOCK_TURNS sind fuer {SCREEN_WIDTH} Pixel Breite bemessen, nicht {width}"
        # Auch der Blick zum Boden kann unter TCG noch nachzeichnen; das Vergleichsbild erst in Ruhe nehmen.
        base = [calm("blick-boden-ruhig", "nach dem Blick zum Boden")]

        def place(attempt):
            button("right")
            after = changed(base[0], f"block-gesetzt-{attempt}", None)
            print(f"Block setzen, Versuch {attempt}: {'gesetzt' if after else 'keine Aenderung'}", flush=True)
            return after

        def turn(pixels):
            # Der Blickwechsel muss selbst sichtbar sein (faengt eine kaputte Maus); das Vergleichsbild gilt erst, wenn
            # die Ansicht zur Ruhe gekommen ist. Ein nur unerkannt gesetzter Block bleibt in der Welt; das vergroessert
            # hoechstens den Unterschied der gespeicherten Welt.
            step = 40 if pixels > 0 else -40
            for _ in range(abs(pixels) // 40):
                pointer[0] += step
                guest.qmp.move(*pointer, width, height)
                time.sleep(.1)
            changed(base[0], "blick-wechsel", "Blickwechsel fuer neuen Blockversuch veraendert die Ansicht nicht")
            base[0] = calm("blick-wechsel-ruhig", "nach dem Blickwechsel")

        state, attempts = place_block(place, turn)
        print(f"Block nach {attempts} Versuch(en) gesetzt", flush=True)
        button("left")
        state = changed(state, "block-entfernt", "Linksklick entfernt keinen Block")
        if args.storage:
            # Die gespeicherte Welt soll sich von der frisch erzeugten unterscheiden.
            button("right")
            changed(state, "block-fuer-speicherstand", "Rechtsklick setzt keinen Block")
            # F schaltet die Sichtweite um (Option viewdist); ClassiCube schreibt options.txt beim Beenden.
            guest.qmp.tap("f")
            time.sleep(1)
        # Esc gibt den Zeiger frei und oeffnet das Pausenmenue; danach ist das Schliessen-Symbol erreichbar.
        guest.qmp.tap("esc")
        time.sleep(1)
        save_level(0, args.storage and not args.disk_full)
        if args.unmount:
            # "disk unmount" meldet den Benutzer ab (Konten liegen auf /data); die laufende App endet dabei sauber.
            mark = guest.mark()
            storage_change("disk unmount")
            # Die App endet erst, wenn der Desktop wieder laeuft (gesperrt), nicht schon in der Textshell.
            guest.desktop()
            guest.wait_finished("classicube", mark)
            assert "Benutzer abgemeldet." in serial_since(mark), "Aushaengen meldet den Benutzer nicht ab"
            time.sleep(2)
            capture("daten-ausgehaengt-gesperrt")
            # Meldung statt Absturz; die Textshell bleibt per Esc erreichbar und bedienbar (disk list).
            guest.shell("disk list")
            time.sleep(2)
            capture("daten-ausgehaengt-textshell")
            # Ohne Konten (liegen auf /data) gibt es keine Administratorrechte, auch "disk mount" ist abgelehnt:
            # den Weg zurueck bietet nur der Neustart ("reboot" braucht keine Rechte).
            mark = guest.mark()
            guest.qmp.line("reboot")
            guest.wait("Desktop ist bereit", 300, mark)
            time.sleep(1)
            guest.search = 0
            guest.login(first=False)
            launches[:] = [0, 1, 2]
            start()
            world("nach-neustart-ohne-daten")
            time.sleep(5)
            fresh = view(capture("nach-neustart-ohne-daten-ruhig"))
            guest.qmp.tap("esc")
            time.sleep(3)
            load_level(0, fresh)
            guest.qmp.tap("esc")
            time.sleep(3)
        for run in range(3):
            if run:
                start()
                world(f"neustart-{run}")
                # Nachladende Chunks abwarten; die Ansicht dient als Vergleich fuer die geladene Welt.
                time.sleep(5)
                fresh = view(capture(f"neustart-{run}-ruhig"))
            # Ist das Fenster beim Start aktiv, faengt ClassiCube die Maus sofort; Esc gibt sie frei und oeffnet
            # das Pausenmenue.
            if run:
                guest.qmp.tap("esc")
                time.sleep(3)
            if run == 1 and args.storage and not args.disk_full:
                load_level(run, fresh)
                guest.qmp.tap("esc")
                time.sleep(3)
            mark = guest.mark()
            if run < 2:
                guest.qmp.click(812+28*run, 100+28*run, *guest.size)
            else:
                # Letzter Lauf ueber "Quit game" (unten rechts im Pausenmenue, 120 breit, 5 Pixel Rand): Das Spiel
                # muss enden statt neu zu starten.
                capture("pausenmenue")
                guest.qmp.click(33+798-5-60+28*run, 120+519-5-20+28*run, *guest.size)
            time.sleep(2)
            capture(f"schliessen-{run}")
            guest.wait_finished("classicube", mark)
        free = guest.free_memory(memory_mark)
        runs = 4 if args.unmount else 3
        assert len(free) == runs, f"{runs} aufgeraeumte Laeufe erwartet: {free}"
        assert free[0]-free[-1] <= 8*1024, f"Speicherverlust ueber Starts: {free} KiB"
        saving = "Speichern ohne /save scheitert ohne Abbruch"
        if args.storage and not args.disk_full:
            # Abnahme 13.4 verlangt auch einen Neustart des Rechners: "reboot" in der Textshell haengt /data sauber aus,
            # QEMU setzt den Gast zurueck (-action reboot=reset) und bootet mit derselben Platte.
            mark = guest.mark()
            guest.shell("reboot")
            guest.wait("Desktop ist bereit", 300, mark)
            time.sleep(1)
            guest.search = 0
            guest.login(first=False)
            launches.append(0)
            start()
            world("nach-vm-neustart")
            time.sleep(5)
            fresh = view(capture("nach-vm-neustart-ruhig"))
            guest.qmp.tap("esc")
            time.sleep(3)
            load_level(0, fresh)
            guest.qmp.tap("esc")
            time.sleep(3)
            mark = guest.mark()
            guest.qmp.click(812, 100, *guest.size)
            time.sleep(2)
            capture("schliessen-nach-vm-neustart")
            guest.wait_finished("classicube", mark)
        if args.storage:
            # Platte nach dem Lauf auf dem Host lesen; der Kontoordner hat eine zufaellige ID. Vorher herunterfahren.
            shutdown()
            _, _, read = fat16(disk_raw(work))
            accounts = read.names(".zehos-apps/classicube")
            assert len(accounts) == 1, f"Ein Kontoordner erwartet: {accounts}"
            folder = f".zehos-apps/classicube/{accounts[0]}"
            # Ordner maps legt ClassiCube beim Spielstart nur unter /save an; er belegt, dass /save aktiv war.
            assert read(folder + "/maps") is not None, "maps fehlt: /save war nicht aktiv"
            world_file = read(folder + "/maps/zehtest.cw")
        if args.disk_full:
            assert world_file is None, "Auf voller Platte darf maps/zehtest.cw nicht entstehen"
            saving = "Speichern auf voller Platte scheitert ohne Abbruch (/save aktiv, keine Welt auf der Platte)"
        elif args.storage:
            # Mit --unmount endet der Lauf mit der F-Umschaltung durch das Abmelden; options.txt entsteht erst beim Beenden.
            options = read(folder + "/options.txt")
            if not args.unmount:
                assert options and b"viewdist=" in options, f"options.txt ohne viewdist: {options!r}"
            assert world_file, "maps/zehtest.cw fehlt"
            nbt = gzip.decompress(world_file)
            # NBT: Compound (10), Namenslaenge (u16, big endian), Name der Wurzel.
            assert nbt[0] == 10 and nbt[3:3 + struct.unpack(">H", nbt[1:3])[0]] == b"ClassicWorld", \
                f"maps/zehtest.cw ist keine ClassicWorld: {nbt[:16]!r}"
            viewdist = next((l for l in (options or b"").splitlines() if l.startswith(b"viewdist=")), b"-").decode()
            print(f"Platte: options.txt mit {viewdist!r}, maps/zehtest.cw {len(world_file)} Bytes "
                  f"({len(nbt)} Bytes ClassicWorld-NBT)", flush=True)
            saving = ("Welt speichern, nach App-Neustart und nach VM-Neustart ueber Load level laden, "
                      "options.txt und Welt auf der Platte")
            if args.unmount:
                saving = ("Welt speichern, disk unmount bei laufender App (abgemeldet, App beendet, gesperrte Anzeige, "
                          "Textshell bedienbar), Neustart, Welt laden, " + saving)
        print("CLASSICUBE_GUEST PASS: lokal installieren, Start aus Menue, Welt, W-Bewegung, Mausblick, "
              f"Block entfernen/setzen, {saving}, 2x Schliessen ueber X, 1x Quit game", flush=True)
        print("Bildschirmfotos visuell pruefen. Freier Speicher (KiB):", free, flush=True)
        return 0
    finally:
        if vm.poll() is None:
            vm.kill()
            vm.wait()
        print("Bilder und Protokoll:", work, flush=True)


if __name__ == "__main__":
    sys.exit(main())
