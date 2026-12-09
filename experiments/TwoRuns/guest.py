#!/usr/bin/env python3
"""N3 (Wegwerf-Versuch): Laeufe L1 bis L14 des Versuchsprotokolls in QEMU/KVM; misst nur, urteilt nicht (Befund = Protokoll lesen).
guest.py --iso ISO --smp N --out ORDNER --key PEM --build pkgc-in --tick BINAER lauf [lauf ...]"""
import argparse
import importlib.util
import os
import re
import shutil
import socketserver
import subprocess
import sys
import threading
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


live = load("live", "test-package2-upgrade-live-guest.py")
rech = load("rech", "test-rechner-native-guest.py")
home = load("linux_home", "test-linux-home.py")
BAD = re.compile(r"KERNEL PANIC|System halting|FAILFAST|Unhandled|CPU exception [0-9]|registry is full|OutOfMemory", re.I)


class Echo(socketserver.BaseRequestHandler):
    def handle(self):
        self.request.settimeout(10)
        try:
            self.request.sendall(self.request.recv(200))
        except OSError:
            pass


class Run:
    def __init__(self, args, name):
        self.args, self.name = args, name
        self.dir = args.out / f"{args.iso.stem}-smp{args.smp}-{name}"
        n = 2
        while self.dir.exists():
            self.dir, n = args.out / f"{args.iso.stem}-smp{args.smp}-{name}-{n}", n + 1
        self.vmdir = self.dir / "vm"
        self.vmdir.mkdir(parents=True)

    def boot(self, packages=False, memory=None, extra=None):
        key, seed = self.args.key.resolve(), self.dir / "seed"
        (seed / "n3").mkdir(parents=True)
        (seed / "n4").mkdir()
        shutil.copy(self.args.tick, seed / "n3/tick")
        shutil.copy(self.args.tick, seed / "n4/tick")
        if packages:
            live.build_seed(key, seed, self.dir / "scratch", 60)
            home.PROGRAM = self.args.tick.resolve()
            for repo, generation in (("repo1", 11), ("repo2", 12)):
                for pid in ("musl", "rechner"):
                    rech.package(key, seed / repo, self.args.build, pid)
                for pid, caps in (("filer", ["files"]), ("netter", ["net"])):
                    home.package(key, seed / repo, self.dir / "scratch" / repo, pid, caps, pid)
                live.base.catalog(key, seed / repo, generation)
        tools = self.tools = live.base.load_tools()
        tools.create_disk(seed, self.vmdir / "data.qcow2")
        shutil.rmtree(seed)
        os.environ["ZEHOS_QEMU_SMP"] = str(self.args.smp)
        port = tools.free_port()
        self.vm = tools.start_qemu(self.args.iso.resolve(), self.vmdir / "data.qcow2", self.vmdir, port, "kvm", None, memory, extra)
        g = self.g = tools.Guest(self.vmdir, port, "", time.monotonic())
        g.wait("Desktop ist bereit", 240)
        g.connect()
        g.login(first=True)
        g.shell("security adopt /data/n3 tester", "security adopt /data/n3/tick tester")
        time.sleep(2)
        if packages:
            g.pkg("update --from /data/repo1", "Katalog geladen (Generation 11", 300)
            for p in ("rechner", "lang", "filer", "netter"):
                g.pkg(f"install --from /data/repo1 {p}", f"{p} ", 300)
        g.desktop()
        time.sleep(1)

    def terminals(self, count=2, folder="/data/n3"):
        for _ in range(count):
            self.g.launch("Terminal")
            time.sleep(3)
            self.g.qmp.tap("ret")
            self.g.qmp.line(f"cd {folder}")
            time.sleep(1)

    def focus(self, n):
        self.g.qmp.click(*((300, 132) if n == 1 else (1230, 735)), 1920, 1080)
        time.sleep(0.7)

    def type(self, n, command, pause=3):
        self.focus(n)
        self.g.qmp.line(command)
        time.sleep(pause)

    def both(self, a, b, pause=3):
        self.type(1, a, pause)
        self.type(2, b, pause)

    def log(self):
        return (self.vmdir / "serial.log").read_text(encoding="utf-8", errors="replace")

    def ends(self, count, timeout):
        """Wartet auf so viele LINUXRUN END, einen Kernelhalt oder das Ende der VM."""
        until = time.monotonic() + timeout
        while time.monotonic() < until and self.vm.poll() is None:
            t = self.log()
            if t.count("LINUXRUN END") >= count or "System halting" in t or "KERNEL PANIC" in t:
                break
            time.sleep(1)
        time.sleep(2)

    def alive(self):
        """Nimmt der Kernel danach noch einen Befehl an? Neues Terminal, run tick ALIVE 2."""
        if self.vm.poll() is not None:
            return "VM aus"
        mark = self.g.mark()
        self.g.launch("Terminal")
        time.sleep(3)
        self.g.qmp.tap("ret")
        self.g.qmp.line("cd /data/n3")
        self.g.qmp.line("run tick tick ALIVE 2")
        time.sleep(6)
        text = live.output_since(self.g, mark)[0]
        self.shot("alive")
        return "ok" if "<ALIVE> tick 1" in text else "NEIN " + repr(text[-200:])

    def shot(self, name):
        if self.vm.poll() is None:
            self.g.shot(name)

    def report(self, after):
        t = self.log()
        lines = t.splitlines()
        with (self.dir / "bericht.txt").open("w") as f:
            def out(s):
                print(s, flush=True)
                f.write(s + "\n")
            out(f"=== {self.dir.name} vm={'lebt' if self.vm.poll() is None else 'aus ' + str(self.vm.returncode)} danach={after}")
            for l in lines:
                if ("LINUXRUN" in l and "LINUXRUN OUT" not in l) or "TWORUNS" in l or BAD.search(l) or "StorageBusy" in l:
                    out("  " + l[:260])
            text = "".join(bytes.fromhex(h).decode("utf-8", "replace") for h in re.findall(r"LINUXRUN OUT ((?:[0-9A-F]{2})+)", t))
            (self.dir / "ausgabe.txt").write_text(text)
            marks = {}
            for m, rest in re.findall(r"<(\w+)> ([^\n]*)", text):
                marks.setdefault(m, []).append(rest)
            for m, rest in marks.items():
                out(f"  [{m}] {len(rest)} Zeilen, FALSCH={sum('FALSCH' in r for r in rest)}: {' | '.join(rest[:4])} ... {' | '.join(rest[-3:])}")
        if BAD.search(t):
            (self.dir / "letzte60.txt").write_text("\n".join(lines[-60:]))


def l1(r):
    r.boot(); r.terminals(); r.both("run tick tick A 12", "run tick tick B 12"); r.shot("beide"); r.ends(2, 40)


def l2(r):
    r.boot(); r.terminals(); r.both("run tick tick A 60", "run tick tick B 20")
    r.focus(1); r.g.qmp.tap("ctrl", "c"); time.sleep(3); r.shot("nach-strg-c"); r.ends(2, 40)


def l2b(r):
    """Umgekehrt: der zweite (Platz 1) wird abgebrochen, danach startet ein dritter in den freien Platz."""
    r.boot(); r.terminals(); r.both("run tick tick A 40", "run tick tick B 60")
    r.focus(2); r.g.qmp.tap("ctrl", "c"); time.sleep(3); r.type(2, "run tick tick C 8"); r.ends(3, 60)


def l3(r):
    r.boot(); r.terminals(); r.both("run tick tick A 15", "run tick segv B"); r.type(2, "run tick segv C"); r.ends(3, 40)


def l3b(r):
    r.boot(); r.terminals(); r.both("run tick spin A", "run tick spin B"); r.ends(2, 50)


def l4(r):
    r.boot(True); r.g.launch("Rechner"); time.sleep(6); r.shot("rechner")
    r.terminals(1); r.g.qmp.line("run tick tick B 10"); time.sleep(5); r.shot("rechner-und-tick"); r.ends(1, 30)


def l5(r):
    r.boot(True)
    for i in (1, 2):
        r.g.launch("Rechner"); time.sleep(6); r.shot(f"rechner{i}")
    r.g.qmp.text("42"); time.sleep(1); r.shot("42-im-zweiten")
    r.g.qmp.click(300, 122, 1920, 1080); time.sleep(1); r.g.qmp.text("7"); time.sleep(1); r.shot("7-im-ersten")
    r.g.qmp.click(841, 128, 1920, 1080); time.sleep(8); r.shot("erstes-zu")


def l6(r):
    r.boot(); r.terminals(); r.both("run tick fork A 25", "run tick fork B 25", 2); r.ends(2, 90)


def l7(r):
    r.boot(); r.terminals(); r.both("run tick mem A 400", "run tick mem B 400", 1); r.ends(2, 90)


def l7b(r):
    r.boot(); r.terminals(); r.both("run tick memkind A 400", "run tick memkind B 400", 1); r.ends(2, 90)


def l7c(r):
    """Ein Unbeteiligter neben einem Speicherfresser."""
    r.boot(); r.terminals(); r.both("run tick tick A 40", "run tick memkind B 500", 1); r.ends(2, 90)


def l7d(r):
    """A haelt viel und ruht, B will wenig: wen trifft es?"""
    r.boot(); r.terminals(); r.both("run tick mem A 320", "run tick tick B 14", 1); r.ends(1, 40)
    r.type(2, "run tick memkind C 160"); r.ends(3, 90)


def l8(r):
    r.boot(memory="2048M"); r.terminals(); r.both("run tick threads A 400", "run tick threads B 400"); r.ends(2, 90)


def l8b(r):
    r.boot(); r.terminals(); r.both("run tick threads A 200", "run tick threads B 200"); r.ends(2, 90)


def l9(r):
    r.boot(); r.terminals(); r.both("run tick tick A 25", "run tick tick B 50"); r.terminals(1)
    for c in ("disk unmount", "shutdown"):
        r.g.qmp.line(c); time.sleep(3); r.shot(c.replace(" ", "-"))
        if r.vm.poll() is not None: return
    r.ends(1, 40)  # A ist fertig, B laeuft noch
    r.g.qmp.line("disk unmount"); time.sleep(3); r.shot("unmount-nach-einem-ende"); r.ends(2, 60)


def l10(r):
    r.boot(True); r.terminals()
    r.both("run --pkg /usr/bin/filer file A", "run --pkg /usr/bin/filer file B", 1); r.ends(2, 60); time.sleep(3)
    r.focus(2); r.g.qmp.line("ls /data/home/tester/Downloads"); time.sleep(2); r.shot("downloads")


def l11(r):
    r.boot(extra=["-audiodev", f"wav,id=snd,path={r.dir / 'ton.wav'}", "-device", "intel-hda", "-device", "hda-output,audiodev=snd"])
    r.terminals(); r.both("run tick dsp A 440", "run tick dsp B 660", 1); r.ends(2, 60)


def l12(r):
    r.boot(True); r.g.shell(); r.g.dhcp(); r.g.desktop(); r.terminals()
    with socketserver.ThreadingTCPServer(("127.0.0.1", 0), Echo) as s:
        threading.Thread(target=s.serve_forever, daemon=True).start()
        p = s.server_address[1]
        r.both(f"run --pkg /usr/bin/netter net A {p}", f"run --pkg /usr/bin/netter net B {p}", 1); r.ends(2, 120); s.shutdown()


def l13(r):
    r.boot(True); r.terminals(); r.both("run --pkg /usr/bin/lang", "run --pkg /usr/bin/lang", 4); r.terminals(1)
    r.g.pkg("update --from /data/repo2", "Katalog geladen", 120)
    r.g.pkg("upgrade --from /data/repo2", "lang 1.0.0-r2 aktualisiert", 120)
    r.ends(2, 120); m = r.g.mark()
    r.g.qmp.line("run --pkg /usr/bin/lang"); time.sleep(4); print("neu:", live.output_since(r.g, m))


def l15(r):
    """Zusatz: zwei Laeufe auf derselben Wurzel (Sperren, Lese-Cache)."""
    r.boot(); r.terminals(); r.both("run tick lock A 8", "run tick lock B 4"); r.ends(2, 30)
    r.both("run tick write A 14", "run tick read B 8"); r.ends(4, 40)


def main():
    p = argparse.ArgumentParser()
    for a in ("--iso", "--out", "--key", "--build", "--tick"):
        p.add_argument(a, type=Path, required=True)
    p.add_argument("--smp", type=int, default=1)
    p.add_argument("runs", nargs="+")
    args = p.parse_args()
    for name in args.runs:
        r, after = Run(args, name), "-"
        try:
            globals()[name](r)
            r.shot("ende")
            after = r.alive()
        except Exception as e:  # Versuch: jeder Fehler ist ein Befund, der naechste Lauf folgt
            after = f"{type(e).__name__}: {e}"
            try: r.shot("fehler")
            except Exception: pass
        finally:
            if hasattr(r, "vm"):
                r.report(after)
                if r.vm.poll() is None: r.vm.kill()
                r.vm.wait()
            for q in r.dir.rglob("*.qcow2"): q.unlink()


if __name__ == "__main__":
    sys.exit(main())
