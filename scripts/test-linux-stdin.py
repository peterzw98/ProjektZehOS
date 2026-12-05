"""Ladybird V3 stdin im Desktop-Terminal (KVM, Testbau -p:ZehOSLinuxRun=true).

Nutzung: scripts/test-linux-stdin.py <iso> <arbeitsordner> [smp]
Vorher: CC=<musl-gcc> sh experiments/LinuxAbi/build.sh v3stdin v3neg n5stdin
Prueft: REPL-Zeilen hin und zurueck (poll ohne Frist, dann fgets/readv), Strg+D -> exit 0, Strg+C bei rechnendem
Programm -> signal 2, Esc bei wartendem Programm -> signal 2 ohne den Desktop zu verlassen, danach run wieder frei;
N5-J F6 (killread.c, n5stdin): read/poll im Kind beendet kill sofort; termios (tty.c): isatty 0-2, kanonisch mit Echo, Fenstergroesse, Rohmodus gespeichert, Vordergrundgruppe, und stdout
zeilenweise gepuffert (die Zeilen erscheinen ohne fflush, waehrend das Programm in fgets wartet);
Rohmodus (raw.c, V3 raw): Prozessgruppe/Sitzung, Antwort auf ESC [ 6 n, jede Taste einzeln (Pfeil, Backspace), Zeile wie
LibLine selbst gezeichnet, Esc geht als Byte an das Programm, Strg+C bricht weiter ab (ISIG).
Marken aus dem seriellen Spiegel (LINUXRUN BEGIN/OUT/END); Bildschirmfotos im Arbeitsordner.
"""
import importlib.util, sys, time, shutil
from pathlib import Path
R = Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location("t", R / "scripts/test-wasm-doom-desktop.py"); t = importlib.util.module_from_spec(spec); spec.loader.exec_module(t)
iso, work = Path(sys.argv[1]), Path(sys.argv[2]); smp = sys.argv[3] if len(sys.argv) > 3 else "1"
work.mkdir()
import os; os.environ["ZEHOS_QEMU_SMP"] = smp
d = work / "appdir"; d.mkdir(); (d / "t").mkdir()
for name, sub in (("repl", "v3stdin"), ("tty", "v3stdin"), ("raw", "v3stdin"), ("spin", "v3neg"), ("killread", "n5stdin")):
    shutil.copy2(R / "experiments/LinuxAbi/out" / sub / name, d / "t" / name)
disk = work / "app.qcow2"; t.create_disk(d, disk)
port = t.free_port()
p = t.start_qemu(iso, disk, work, port, "kvm", None)
ok = []
def out_since(mark):
    """Ausgabe des Programms seit mark: Der Spiegel zeigt jeden writev-Teil einzeln (musl schreibt zeilenweise gepuffert als
    Puffer plus Rest), deshalb werden die LINUXRUN-OUT-Stuecke aneinandergehaengt."""
    text = (work / "serial.log").read_text(encoding="utf-8", errors="replace")[mark:]
    out = b""
    for line in text.splitlines():
        if "LINUXRUN OUT " in line:
            try: out += bytes.fromhex(line.split("LINUXRUN OUT ", 1)[1].split()[0])
            except ValueError: pass
    return out.decode("utf-8", errors="replace")
def wait_out(want, timeout, mark):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if want in out_since(mark): return True
        time.sleep(0.5)
    return False
def check(name, cond):
    ok.append((name, cond)); print(("PASS " if cond else "FAIL ") + name, flush=True)
try:
    g = t.Guest(work, port, "http://127.0.0.1:1", time.monotonic())
    g.wait("Desktop ist bereit", 240); g.connect(); time.sleep(1); g.login(first=True)
    g.shell("security adopt /data/t tester", "security adopt /data/t/repl tester", "security adopt /data/t/spin tester", "security adopt /data/t/tty tester",
            "security adopt /data/t/raw tester", "security adopt /data/t/killread tester")
    time.sleep(1); g.desktop(); g.launch("Terminal"); time.sleep(3)
    def step(line, marker, timeout=30):
        m = g.mark(); g.qmp.line(line) if line else None
        if marker.startswith("OUT "): return wait_out(marker[4:], timeout, m)
        try: g.wait(marker, timeout, m); return True
        except (TimeoutError, RuntimeError): return False
    # 1) REPL: Zeile hin, Antwort zurueck, Strg+D -> exit 0
    check("repl start", step("run /data/t/repl", "OUT > "))
    time.sleep(1); g.shot("repl-prompt")
    check("repl zeile", step("hallo welt", "OUT = hallo welt (10)\n"))
    check("repl zweite zeile", step("1+1", "OUT = 1+1 (3)\n"))
    g.shot("repl-antwort")
    m = g.mark(); g.qmp.tap("ctrl", "d")
    try: g.wait("LINUXRUN END exit 0", 30, m); check("strg+d exit 0", True)
    except (TimeoutError, RuntimeError): check("strg+d exit 0", False)
    time.sleep(1); g.shot("repl-ende")
    # 2) Programm im Ring 3 dreht: Strg+C -> signal 2, Terminal danach bedienbar
    check("spin start", step("run /data/t/spin", "LINUXRUN BEGIN /data/t/spin"))
    time.sleep(3); g.shot("spin-laeuft")
    m = g.mark(); g.qmp.tap("ctrl", "c")
    try: g.wait("LINUXRUN END signal 2", 30, m); check("strg+c spin signal 2", True)
    except (TimeoutError, RuntimeError): check("strg+c spin signal 2", False)
    # 3) REPL wartet in read/poll: Esc -> signal 2 (Desktop bleibt)
    check("repl2 start", step("run /data/t/repl", "OUT > "))
    time.sleep(1); m = g.mark(); g.qmp.tap("esc")
    try: g.wait("LINUXRUN END signal 2", 30, m); check("esc repl signal 2", True)
    except (TimeoutError, RuntimeError): check("esc repl signal 2", False)
    m = g.mark(); time.sleep(2)
    check("esc verlaesst desktop nicht", "Textshell aktiv" not in (work / "serial.log").read_text(errors="replace")[m:])
    # 4) danach wieder frei: quit -> exit 3
    check("repl3 start", step("run /data/t/repl", "OUT > "))
    check("quit exit 3", step("quit", "LINUXRUN END exit 3"))
    # 5) termios: jede Zeile ein eigenes write (zeilenweise gepuffert), alle vor der Eingabe; Marke vor dem Start, die Zeilen
    # kommen schnell hintereinander.
    m = g.mark(); g.qmp.line("run /data/t/tty")
    for want in ("tty 111\n", "canon 1 echo 1\n", "winsz ok ", "raw gespeichert 1\n", "pgrp 1\n"):
        check("tty " + want.strip(), wait_out(want, 30, m))
    time.sleep(1); g.shot("tty")
    m = g.mark(); g.qmp.line("weiter")
    check("tty zeile", wait_out("= weiter\n", 30, m))
    try: g.wait("LINUXRUN END exit 0", 30, m); check("tty exit 0", True)
    except (TimeoutError, RuntimeError): check("tty exit 0", False)
    time.sleep(1); g.shot("tty-ende")
    # 6) Rohmodus: Tasten einzeln, die Zeile zeichnet das Programm ("abdz", Backspace, Pfeil links, "c" -> "abcd")
    m = g.mark(); g.qmp.line("run /data/t/raw")
    for want in ("pg 1111\n", "setsid 1\n", "dsr 1 1\n"):
        check("raw " + want.strip(), wait_out(want, 30, m))
    time.sleep(1)
    g.qmp.text("abdz"); g.qmp.tap("backspace"); g.qmp.tap("left"); g.qmp.text("c")
    time.sleep(1); g.shot("raw-zeile")
    g.qmp.tap("esc"); time.sleep(1)
    check("raw esc bricht nicht ab", "LINUXRUN END" not in (work / "serial.log").read_text(errors="replace")[m:])
    g.qmp.tap("ret")
    check("raw zeile abcd", wait_out("zeile [abcd] einzeln 1\n", 30, m))
    try: g.wait("LINUXRUN END exit 0", 30, m); check("raw exit 0", True)
    except (TimeoutError, RuntimeError): check("raw exit 0", False)
    time.sleep(1); g.shot("raw-ende")
    # 7) Rohmodus und Strg+C (ISIG an): bricht ab
    m = g.mark(); g.qmp.line("run /data/t/raw")
    check("raw2 start", wait_out("dsr 1 1\n", 30, m))
    time.sleep(1); m = g.mark(); g.qmp.tap("ctrl", "c")
    try: g.wait("LINUXRUN END signal 2", 30, m); check("raw strg+c signal 2", True)
    except (TimeoutError, RuntimeError): check("raw strg+c signal 2", False)
    # 8) N5-J F6: Kinder in read(0) und poll(0) werden vom Elternprozess mit SIGKILL beendet; wait4 meldet sie ohne Tastendruck.
    m = g.mark(); g.qmp.line("run /data/t/killread")
    check("killread read signal 9", wait_out("read(0) killed: signal 9\n", 40, m))
    check("killread poll signal 9", wait_out("poll(0) killed: signal 9\n", 40, m))
    try: g.wait("LINUXRUN END exit 0", 30, m); check("killread exit 0", True)
    except (TimeoutError, RuntimeError): check("killread exit 0", False)
    time.sleep(1); g.shot("ende")
    try: g.qmp.line("shutdown")
    except Exception: pass
    p.wait(timeout=60)
finally:
    if p.poll() is None: p.kill(); p.wait()
print(f"ERGEBNIS {sum(c for _, c in ok)}/{len(ok)}")
sys.exit(0 if all(c for _, c in ok) else 1)
