"""Ladybird js (LibJS) im Desktop-Terminal (Testbau -p:ZehOSLinuxRun=true): lose Platte (Stufe c) oder aus dem Paket (N6-C).

Nutzung: scripts/test-linux-js.py [--from-package] [--accel kvm|tcg|whpx] <iso> <ladybird-ordner|repo-ordner> <arbeitsordner> [smp] [speicher]

Lose Platte: <ladybird-ordner> ist ladybird/ aus story/ladybird-bin (bin/js, share/Lagom/icu/icudt78l.dat); er landet als /data/t auf der
Datenplatte, das Terminal wechselt dorthin und startet bin/js: /data/t ist dann die Prozesswurzel, js findet seine ICU-Daten ueber
/proc/self/exe (/bin/js) unter /share/Lagom/icu (V12).

--from-package (N6-C): Der zweite Ordner ist das signierte lokale Testrepo aus N6-B (scripts/build-ladybird-test-repo.py, Katalog catalog2,
neun Pakete); das ISO braucht dessen oeffentlichen Testschluessel (-p:ZehOSPackageKeyPath=.../public.b64). Das Repo landet wie in
scripts/test-ladybird-package-guest.py als /data/testrepo auf einer FAT32-Platte mit Platz fuer die installierte Kopie. Die Textshell
fuehrt "pkg update/install --from /data/testrepo ladybird" aus (js gehoert zum Paket ladybird, das die Kette mitbringt) und
prueft "pkg resolve /usr/lib/ladybird/bin/js"; js startet dann ueber "run --pkg /usr/lib/ladybird/bin/js" statt von der losen
Platte (kein cd, kein security adopt). Die Pruefungen danach sind in beiden Wegen gleich. Ohne [speicher] bekommt der Gast hier 2048M
wie die N6-B-Probe.

Prueft: run js -c 1+1 -> Ausgabe 2, exit 0; danach die REPL: Eingabeaufforderung, 1+1 -> 2, eine zweite Rechnung
((7*6).toString(2); das deutsche Layout hat ohne AltGr keine Klammern [ ] { }), die Sortierprobe (sort.js aus dem Plan, siehe
SORT_LINE), Strg+D beendet; Strg+C bricht eine Endlosschleife ab und das Terminal bleibt bedienbar.
Marken aus dem seriellen Spiegel (LINUXRUN BEGIN/OUT/END); Bildschirmfotos im Arbeitsordner. --accel tcg verlaengert alle Wartezeiten.

Linux-Vergleich der Sortierprobe: bin/js -l -c "$(python3 -c 'import importlib.util as u; s=u.spec_from_file_location("j","scripts/test-linux-js.py");
m=u.module_from_spec(s); s.loader.exec_module(m); print(m.SORT_LINE)')" muss genau SORT_EXPECTED ausgeben (ohne Farbfolgen).
"""
import importlib.util, os, re, sys, time, shutil
from pathlib import Path

PKG_REPO = "/data/testrepo"
PKG_PATH = "/usr/lib/ladybird/bin/js"
PKG_NAME = "ladybird"
# N6-B: ladybird und seine acht Abhaengigkeiten (PACKAGES in scripts/test-ladybird-package-guest.py) plus libzehos aus dem
# Testrepo mit Frontend (wie crash-/net-/window-guest); der Test prueft die Zahl gegen PACKAGES.
PKG_COUNT = 10
PKG_MEMORY = "2048M"

# Sortierprobe (sort.js im N6-Plan): 10000 Zahlen aus MINSTD (x*48271 mod 2^31-1, bleibt unter 2^53 und damit exakt), numerisch
# sortiert, danach Reihenfolge geprueft. Im Paketweg sieht js nur den Paketbestand und /tmp, nicht /data; die Probe wird deshalb als
# eine Zeile in die REPL getippt statt als Datei uebergeben. Das deutsche Layout tippt ohne AltGr weder { } [ ] < > | noch ' oder `:
# daher Function(...) statt Pfeilfunktionen, a.at(i) statt a[i] und Math.max statt Vergleich.
SORT_LINE = ('x=12345;a=Array.from(Array(10000),Function("return x=x*48271%2147483647"));'
             'a.sort(Function("p","q","return p-q"));'
             'ok=a.slice(1).every(Function("v","i","return Math.max(a.at(i),v)==v"));'
             '"SORT n="+a.length+" ok="+ok+" min="+a.at(0)+" mid="+a.at(5000)+" max="+a.at(-1)')


def sort_expected():
    """Erwartete REPL-Zeile der Sortierprobe, unabhaengig von js in Python berechnet (mit Anfuehrungszeichen wie die REPL)."""
    x, values = 12345, []
    for _ in range(10000):
        x = x * 48271 % 2147483647
        values.append(x)
    values.sort()
    return f'"SORT n={len(values)} ok=true min={values[0]} mid={values[5000]} max={values[-1]}"'


SORT_EXPECTED = sort_expected()


def timeout_factor(accel):
    """TCG emuliert jeden Befehl; Boot, Installation und js-Start brauchen dort ein Vielfaches."""
    return 8 if accel == "tcg" else 1


def parse_args(argv):
    """Liefert (from_package, accel, iso, ordner, arbeit, smp, speicher); die Schalter duerfen an beliebiger Stelle stehen."""
    from_package, accel, rest = False, "kvm", []
    words = iter(argv)
    for word in words:
        if word == "--from-package":
            from_package = True
        elif word == "--accel":
            accel = next(words, None)
            if accel not in ("kvm", "tcg", "whpx"):
                raise SystemExit(__doc__)
        else:
            rest.append(word)
    if not 3 <= len(rest) <= 5:
        raise SystemExit(__doc__)
    smp = rest[3] if len(rest) > 3 else "1"
    memory = rest[4] if len(rest) > 4 else (PKG_MEMORY if from_package else None)
    return from_package, accel, Path(rest[0]), Path(rest[1]), Path(rest[2]), smp, memory


def js_command(from_package, args):
    """Kommandozeile im Terminal: aus dem Paketindex (run --pkg) oder von der losen Platte (bin/js, Arbeitsordner /data/t)."""
    return ("run --pkg " + PKG_PATH if from_package else "run bin/js") + (" " + args if args else "")


def begin_marker(from_package):
    """Programmname hinter "LINUXRUN BEGIN": der Pfad wie getippt."""
    return "LINUXRUN BEGIN " + (PKG_PATH if from_package else "bin/js")


def package_steps():
    """pkg-Schritte in der Textshell vor den Pruefungen: (Befehl, erwartete PKG-Ausgabe, Zeitgrenze bei KVM in s)."""
    return [("update --from " + PKG_REPO, f"keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, {PKG_COUNT} Pakete).", 300),
            ("install --from " + PKG_REPO + " " + PKG_NAME, PKG_NAME + " ", 900),
            ("resolve " + PKG_PATH, "resolve " + PKG_PATH[1:] + ": " + PKG_NAME + " ", 120)]


R = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location("t", R / "scripts/test-wasm-doom-desktop.py"); t = importlib.util.module_from_spec(spec); spec.loader.exec_module(t)
def main():
    from_package, accel, iso, lb, work, smp, memory = parse_args(sys.argv[1:])
    f = timeout_factor(accel)
    if from_package and not ((lb / "catalog2").is_file() and (lb / "catalog2.sig").is_file()):
        raise SystemExit("--from-package: " + str(lb) + " ist kein signiertes Format-2-Repo (catalog2, catalog2.sig fehlen)")
    work.mkdir()
    os.environ["ZEHOS_QEMU_SMP"] = smp
    disk = work / "app.qcow2"
    if from_package:
        # vvfat (create_disk) faengt keine 600 MB Repo plus installierte Kopie; die N6-B-Probe baut die Platte mit Freiraum.
        spec_pkg = importlib.util.spec_from_file_location("lbpkg", R / "scripts/test-ladybird-package-guest.py")
        lbpkg = importlib.util.module_from_spec(spec_pkg); spec_pkg.loader.exec_module(lbpkg)
        lbpkg.create_disk(lb, disk)
    else:
        d = work / "appdir"; d.mkdir()
        shutil.copytree(lb, d / "t")
        t.create_disk(d, disk)
    port = t.free_port()
    p = t.start_qemu(iso, disk, work, port, accel, None, memory)
    ok = []
    ANSI = re.compile(r"\x1b\[[0-9;?]*[A-Za-z]")
    def out_since(mark):
        """Ausgabe des Programms seit mark, ohne Steuerfolgen (libedit zeichnet die Zeile selbst)."""
        text = (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
        out = b""
        for line in text.splitlines():
            if "LINUXRUN OUT " in line:
                try: out += bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].split()[0])
                except ValueError: pass
        return ANSI.sub("", out.decode("utf-8", errors="replace"))
    def wait_out(want, timeout, mark):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            if want in out_since(mark): return True
            time.sleep(0.5)
        return False
    def lines_since(mark):
        return [l.strip() for l in re.split(r"\r\n|\r|\n", out_since(mark))]
    def wait_line(want, timeout, mark):
        """Wartet auf eine Ausgabezeile, die genau want ist (nicht nur irgendwo enthaelt)."""
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            if want in lines_since(mark): return True
            time.sleep(0.5)
        return False
    def ended_since(mark):
        return "LINUXRUN END" in (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
    def wait_serial(marker, timeout, mark):
        try: g.wait(marker, timeout, mark); return True
        except (TimeoutError, RuntimeError): return False
    def check(name, cond):
        ok.append((name, cond)); print(("PASS " if cond else "FAIL ") + name, flush=True)
    try:
        g = t.Guest(work, port, "http://127.0.0.1:1", time.monotonic(), accel=accel)
        g.wait("Desktop ist bereit", 240 * f); g.connect(); time.sleep(1); g.login(first=True)
        if from_package:
            g.shell()
            for command, expected, limit in package_steps(): g.pkg(command, expected, limit * f)
        else:
            g.shell("security adopt /data/t tester", "security adopt /data/t/bin tester", "security adopt /data/t/bin/js tester")
        time.sleep(1); g.desktop(); g.launch("Terminal"); time.sleep(3)
        if not from_package:
            g.qmp.line("cd /data/t"); time.sleep(1)
        # 1) Einzelrechnung; -l (print-last-result, js.rs) gibt das Ergebnis aus, -c allein schweigt wie unter Linux
        m = g.mark(); g.qmp.line(js_command(from_package, "-l -c 1+1"))
        check("js -c start", wait_serial(begin_marker(from_package), 60 * f, m))
        check("js -c ende exit 0", wait_serial("LINUXRUN END exit 0", 120 * f, m))
        check("js -c ausgabe 2", "2" in lines_since(m))
        print("AUSGABE -c: " + repr(out_since(m)[-200:]), flush=True)
        time.sleep(1); g.shot("js-c")
        # 2) REPL
        m = g.mark(); g.qmp.line(js_command(from_package, ""))
        check("repl aufforderung", wait_out("> ", 120 * f, m))
        time.sleep(2); g.shot("repl-prompt")
        m = g.mark(); g.qmp.line("1+1")
        check("repl 1+1 = 2", wait_line("2", 60 * f, m))
        print("AUSGABE 1+1: " + repr(out_since(m)[-200:]), flush=True)
        m = g.mark(); g.qmp.line("(7*6).toString(2)")
        check("repl toString(2)", wait_line('"101010"', 60 * f, m))
        print("AUSGABE toString: " + repr(out_since(m)[-200:]), flush=True)
        m = g.mark(); g.qmp.line(SORT_LINE)
        check("repl sortierprobe wie linux", wait_line(SORT_EXPECTED, 120 * f, m))
        print("AUSGABE sort: " + repr(out_since(m)[-200:]), flush=True)
        time.sleep(1); g.shot("repl-antwort")
        m = g.mark(); g.qmp.tap("ctrl", "d")
        check("strg+d beendet", wait_serial("LINUXRUN END exit 0", 60 * f, m))
        print("ENDE: " + repr([l for l in (work / "serial.log").read_text(errors="replace")[m:].splitlines() if "LINUXRUN END" in l]), flush=True)
        time.sleep(1); g.shot("repl-ende")
        # 3) Endlosschleife, Strg+C bricht ab, danach wieder frei
        m = g.mark(); g.qmp.line(js_command(from_package, "-c while(1);"))
        check("schleife start", wait_serial(begin_marker(from_package), 60 * f, m))
        time.sleep(5 * f)
        check("schleife laeuft noch", not ended_since(m))  # sonst belegte Strg+C nichts
        m = g.mark(); g.qmp.tap("ctrl", "c")
        check("strg+c beendet mit SIGINT", wait_serial("LINUXRUN END signal 2", 30 * f, m))
        m = g.mark(); g.qmp.line(js_command(from_package, "-l -c 6*7"))
        check("danach wieder frei", wait_serial("LINUXRUN END exit 0", 120 * f, m) and "42" in lines_since(m))
        time.sleep(1); g.shot("ende")
        try: g.qmp.line("shutdown")
        except Exception: pass
        p.wait(timeout=60 * f)
    finally:
        if p.poll() is None: p.kill(); p.wait()
    print(f"ERGEBNIS {sum(c for _, c in ok)}/{len(ok)}")
    sys.exit(0 if all(c for _, c in ok) else 1)


if __name__ == "__main__":
    main()
