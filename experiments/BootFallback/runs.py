#!/usr/bin/env python3
"""N4: Laeufe R1 bis R9 auf QEMU/OVMF. Jeder Lauf nimmt eine eigene Sparse-Kopie der installierten Platte (--base, von install.py).

Dateien im Ordner --kit: a.elf (0.8.901), b.elf (0.8.902), kaputt-haengt.elf, n4*.efi, limine.efi.
Die serielle Datei enthaelt OVMF-Konsole, Ausgabe des Vorschaltprogramms ("N4: ...") und das Kernelprotokoll hintereinander.
"""
import argparse, hashlib, json, os, random, re, shutil, socket, subprocess, sys, time
from pathlib import Path

ENV = dict(os.environ, MTOOLS_SKIP_CHECK="1")
OFFSET = 2048 * 512
ENTRY = "/ZehOS (Platz {L})\n    protocol: limine\n    path: boot():/boot/kernel-{l}.elf\n    cmdline: zehos.slot={l}\n    resolution: 1920x1080x32\n"


def config(slot): return f"timeout: 3\ndefault_entry: {1 if slot == 'a' else 2}\n\n" + ENTRY.format(L="A", l="a") + "\n" + ENTRY.format(L="B", l="b")


def state(active="a", a="0.8.901", b="0.8.902", trial="none", tries=0, rejected="none"):
    return f"zehos-slots 1\nactive={active}\na={a}\nb={b}\ntrial={trial}\ntries={tries}\nrejected={rejected}\nend\n"


class Disk:
    def __init__(self, path): self.path = path

    def tool(self, name, *arguments, data=None, check=True):
        return subprocess.run([name, "-i", f"{self.path}@@{OFFSET}", *arguments], input=data, capture_output=True, check=check, env=ENV)

    def put(self, target, data):
        if isinstance(data, str): data = data.encode()
        if isinstance(data, Path): self.tool("mcopy", "-o", str(data), "::" + target)
        else: self.tool("mcopy", "-o", "-", "::" + target, data=data)

    def get(self, name):
        r = self.tool("mtype", "::" + name, check=False)
        return r.stdout if r.returncode == 0 else None

    def delete(self, name): self.tool("mdel", "::" + name)

    def fsck(self):
        with self.path.open("rb") as f: f.seek(OFFSET + 32); sectors = int.from_bytes(f.read(4), "little")
        esp = self.path.with_suffix(".esp")
        subprocess.run(["dd", f"if={self.path}", f"of={esp}", "bs=1M", "skip=1", f"count={sectors * 512 // 2**20 + 1}", "conv=sparse", "status=none"], check=True)
        r = subprocess.run(["fsck.fat", "-n", str(esp)], capture_output=True, text=True); esp.unlink()
        return r.returncode, r.stdout.strip()


class Guest:
    def __init__(self, disk, work, extra=(), drive=""):
        self.serial = work / "serial.log"; self.serial.unlink(missing_ok=True); sock = work / "qmp"; sock.unlink(missing_ok=True)
        if not (work / "vars.fd").exists(): shutil.copyfile("/usr/share/OVMF/OVMF_VARS_4M.fd", work / "vars.fd")
        self.process = subprocess.Popen(
            ["qemu-system-x86_64", "-machine", "q35", "-accel", "kvm", "-cpu", "host", "-smp", "2", "-m", "2048", "-display", "none", "-vga", "std",
             "-drive", "if=pflash,format=raw,readonly=on,file=/usr/share/OVMF/OVMF_CODE_4M.fd", "-drive", f"if=pflash,format=raw,file={work / 'vars.fd'}",
             "-drive", f"file={disk.path},format=raw,if=none,id=d{drive}", "-device", "ide-hd,drive=d,bus=ide.0,bootindex=0",
             "-nic", "none", "-serial", f"file:{self.serial}", "-qmp", f"unix:{sock},server=on,wait=off", *extra],
            stdout=subprocess.DEVNULL, stderr=(work / "stderr.log").open("w"))
        for _ in range(100):
            try: self.s = socket.socket(socket.AF_UNIX); self.s.connect(str(sock)); break
            except OSError: time.sleep(0.05)
        self.f = self.s.makefile("rw"); self.f.readline(); self.events = []; self.qmp("qmp_capabilities")

    def qmp(self, command, **arguments):
        self.f.write(json.dumps({"execute": command, "arguments": arguments}) + "\n"); self.f.flush()
        while True:
            message = json.loads(self.f.readline())
            if "event" in message: self.events.append(message); continue
            if "error" in message: raise RuntimeError(message)
            return message["return"]

    def text(self): return self.serial.read_text("utf-8", "replace") if self.serial.exists() else ""

    def wait(self, pattern, timeout, start=0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            m = re.compile(pattern).search(self.text(), start)
            if m: return m
            if self.process.poll() is not None: raise RuntimeError(f"QEMU endete mit {self.process.returncode}")
            time.sleep(0.05)
        raise TimeoutError(pattern)

    def shot(self, path):
        self.qmp("screendump", filename=str(path), format="png")

    def kill(self): self.process.kill(); self.process.wait()


def starts(text):
    """Ereignisse in Reihenfolge: gewaehlter Platz des Vorschaltprogramms und gestartete Kernelversion."""
    return [m.group(1) and "N4:" + m.group(1) or m.group(2) and "K:" + m.group(2) or "HANG"
            for m in re.finditer(r"N4: Platz ([ab])|ZehOS (0\.8\.90\d)\+\S* startet|N4 HANG", text)]


READY = r"Desktop ist bereit\."


def new(a, name, efi, st, kernel_b=None):
    work = a.work / name; shutil.rmtree(work, ignore_errors=True); work.mkdir(parents=True)
    disk = Disk(work / "disk.img"); subprocess.run(["cp", "--sparse=always", str(a.base), str(disk.path)], check=True)
    if efi:
        disk.put("/EFI/BOOT/LIMINE.EFI", a.kit / "limine.efi"); disk.put("/EFI/BOOT/BOOTX64.EFI", a.kit / efi)
    if kernel_b is not None: disk.put("/boot/kernel-b.elf", kernel_b)
    if st is not None: disk.put("/boot/zehos-slots.txt", st)
    return work, disk


def prepare(a):
    """Aus der installierten Platte die Basis: zwei Plaetze, Zustand, Konfigurationen. Die alten Kernel und Limine bleiben liegen."""
    shutil.rmtree(a.base.parent, ignore_errors=True); a.base.parent.mkdir(parents=True)
    subprocess.run(["cp", "--sparse=always", str(a.installed), str(a.base)], check=True); d = Disk(a.base)
    for old in ("/boot/ProjektZeh.elf", "/boot/ProjektZeh.elf.bak"): d.delete(old)
    d.put("/boot/kernel-a.elf", a.kit / "a.elf"); d.put("/boot/kernel-b.elf", a.kit / "b.elf")
    d.put("/boot/limine/limine-a.conf", config("a")); d.put("/boot/limine/limine-b.conf", config("b"))
    d.put("/boot/limine/limine.conf", config("a")); d.put("/boot/zehos-slots.txt", state())
    for s in "ab":
        d.tool("mmd", f"::/EFI/zehos-{s}"); d.put(f"/EFI/zehos-{s}/LIMINE.EFI", a.kit / "limine.efi"); d.put(f"/EFI/zehos-{s}/limine.conf", config(s))
    broken = bytearray((a.kit / "a.elf").read_bytes()); broken[:4096] = bytes(4096); (a.kit / "kaputt-sofort.elf").write_bytes(broken)
    print(d.tool("mdir", "-/", "::/").stdout.decode()); print(d.fsck())


def report(name, ok, detail): print(f"{'PASS' if ok else 'FAIL'} {name}: {detail}", flush=True); return ok


def once(work, disk, pattern=READY, timeout=90, extra=()):
    g = Guest(disk, work, extra)
    try: g.wait(pattern, timeout); g.shot(work / "ende.png")
    except TimeoutError: g.shot(work / "ende.png")
    finally: g.kill()
    return g.text()


def clean(text): return re.sub(r"\x1b\[[0-9;?=]*[A-Za-z]", "", text)


def boot_files(disk):
    """Namen und Inhalt der kleinen Dateien unter /boot: was das Vorschaltprogramm anfassen koennte."""
    names = disk.tool("mdir", "-/", "-b", "::/boot").stdout.decode().split("\n")
    return {n: disk.get(n[2:]) for n in sorted(names) if n and not n.endswith(("/", ".elf"))}


SLOTS, CONF = "/boot/zehos-slots.txt", "/boot/limine/limine.conf"
AFTER_FALLBACK = state(rejected="0.8.902").encode()


def inplace(a):
    """Mit -DN4_INPLACE raeumt der Rueckfall die Datei nicht auf; das waere Sache des Kernels."""
    global AFTER_FALLBACK
    if a.inplace: AFTER_FALLBACK = state(trial="b", tries=0).encode()


def r1(a):
    w, d = new(a, "r1", a.efi, state()); before = boot_files(d); t = starts(once(w, d))
    return report("R1", t == ["N4:a", "K:0.8.901"] and boot_files(d) == before, f"{t}, Dateien unveraendert: {boot_files(d) == before}")


def r2(a):
    w, d = new(a, "r2", a.efi, state(trial="b", tries=3)); t = starts(once(w, d)); s = d.get(SLOTS)
    ok = t == ["N4:b", "K:0.8.902"] and s == state(trial="b", tries=2).encode()
    good = state(active="b"); d.put(SLOTS, good); t2 = starts(once(w, d))
    ok = ok and t2 == ["N4:b", "K:0.8.902"] and d.get(SLOTS) == good.encode()
    # letzter Versuch: tries=1 -> 0 bei gesetzter Probe; diesen Zustand lehnt BootSlots.Parse (K1a) ab
    d.put(SLOTS, state(trial="b", tries=1)); t3 = starts(once(w, d)); last = d.get(SLOTS)
    ok = ok and t3 == t2 and last == state(trial="b", tries=0).encode()
    # Rueckfall mit active=b und Probe a: der Rueckfall geht auf active, nicht immer auf A
    d.put(SLOTS, state(active="b", trial="a", tries=0)); t4 = starts(once(w, d))
    ok = ok and t4 == ["N4:b", "K:0.8.902"] and d.get(SLOTS) == (state(active="b", trial="a", tries=0) if a.inplace else state(active="b", rejected="0.8.901")).encode()
    return report("R2", ok, f"Probe {t}, danach active=b {t2}, letzter Versuch {t3}, Rueckfall auf active=b {t4}")


def fallback(a, name, kernel, seconds, remove_kernel=False, extra=(), efi=None):
    """R3, R4 mit TCO, R8: ohne jeden Eingriff bis zum Desktop von Platz A."""
    w, d = new(a, name, efi or a.efi, state(trial="b", tries=3), kernel)
    if remove_kernel: d.delete("/boot/kernel-b.elf")
    t0 = time.monotonic(); g = Guest(d, w, extra)
    try: g.wait(r"0\.8\.901\+(?s:.)*" + READY, seconds); g.shot(w / "ende.png")
    except TimeoutError: g.shot(w / "ende.png")
    finally: g.kill()
    t = starts(g.text()); s = d.get(SLOTS); resets = sum(e["event"] == "RESET" for e in g.events)
    ok = [x for x in t if x.startswith("N4")] == ["N4:b"] * 3 + ["N4:a"] and t[-1] == "K:0.8.901" and s == AFTER_FALLBACK
    return report(name, ok, f"{t} in {time.monotonic() - t0:.0f} s, Ereignisse RESET/WATCHDOG {resets}/{sum(e['event'] == 'WATCHDOG' for e in g.events)}, Datei {s!r}")


def stays(a, name, kernel, efi, seconds, pattern):
    """Gegenprobe: kommt der Gast nach dem Fehlstart binnen seconds von selbst zurueck? Danach drei Neustarts von aussen."""
    w, d = new(a, name, efi, state(trial="b", tries=3), kernel); g = Guest(d, w)
    g.wait(pattern, 60); time.sleep(seconds); alone = starts(g.text()).count("N4:b"); g.shot(w / "steht.png")
    for _ in range(3):
        mark = len(g.text()); g.qmp("system_reset"); g.wait(r"N4: Platz [ab]", 60, mark); time.sleep(8)
    try: g.wait(r"0\.8\.901\+(?s:.)*" + READY, 60)
    except TimeoutError: pass
    g.kill(); t = starts(g.text()); s = d.get(SLOTS)
    print(f"INFO {name}: nach {seconds} s ohne Eingriff {alone} Start(s) (1 = blieb stehen); mit 3 Neustarts von aussen {t}", flush=True)
    return report(name, [x for x in t if x.startswith("N4")] == ["N4:b"] * 3 + ["N4:a"] and t[-1] == "K:0.8.901" and s == AFTER_FALLBACK, f"Datei {s!r}")


def r3(a): return fallback(a, "R3", a.kit / "kaputt-sofort.elf", 3 * a.seconds + 90)
def r3w(a): return stays(a, "R3-nur-Firmware-Waechter", a.kit / "kaputt-sofort.elf", "n4.efi", a.seconds + 30, "Firmware-Waechter gestellt")
def r4(a): return stays(a, "R4-ohne-Hardware-Waechter", a.kit / "kaputt-haengt.elf", a.efi, a.seconds + 30, "N4 HANG")
def r4t(a): return fallback(a, "R4-TCO", a.kit / "kaputt-haengt.elf", 400, efi="n4tco.efi", extra=a.tco)


def r4g(a):
    """Gegenprobe: ein guter Kernel, der den TCO-Waechter nicht abschaltet, wird von ihm neu gestartet."""
    w, d = new(a, "R4-TCO-guter-Kernel", "n4tco.efi", state(trial="b", tries=3)); g = Guest(d, w, a.tco)
    g.wait(READY, 60); time.sleep(90); g.kill(); t = starts(g.text())
    print(f"INFO R4-TCO-guter-Kernel: {t} (mehr als ein Start = Waechter traf den guten Kernel)", flush=True); return True


def r5(a):
    w, d = new(a, "r5", a.efi, None); d.delete(SLOTS); before = boot_files(d); t = starts(once(w, d))
    return report("R5", t == ["N4:a", "K:0.8.901"] and boot_files(d) == before, f"{t}, nichts angelegt: {boot_files(d) == before}")


def r6(a):
    good = state(trial="b", tries=3); ok = True
    for name, data in {"muell": bytes(random.Random(4).randrange(256) for _ in range(200)), "0-bytes": b"", "600-bytes": b"x" * 600,
                       "600-gueltiger-anfang": good.encode() + b"\n" * (600 - len(good)), "crlf": good.replace("\n", "\r\n").encode(),
                       "abgeschnitten": good.encode()[:-3], "tries-zu-gross": good.replace("tries=3", "tries=12").encode(),
                       "probe-auf-leerem-platz": state(b="empty", trial="b", tries=3).encode(), "versuche-ohne-probe": state(tries=3).encode(),
                       "fuehrende-null": state(b="0.08.2", trial="b", tries=3).encode()}.items():
        w, d = new(a, "r6-" + name, a.efi, data); before = boot_files(d); t = starts(once(w, d))
        ok &= report("R6 " + name, t == ["N4:a", "K:0.8.901"] and boot_files(d) == before, f"{t}, unveraendert: {boot_files(d) == before}")
    return ok


def r7(a):
    """Abbruch beim Schreiben: Schreibzugriffe auf --iops je Sekunde gedrosselt, kill -9 gleichmaessig ueber das Schreibfenster verteilt."""
    w, d = new(a, "r7-probe", a.efi, state(trial="b", tries=3)); clean_fsck = d.fsck()[1].count("\n")
    g = Guest(d, w, drive=f",iops_wr={a.iops}"); g.wait(a.mark, 60); t0 = time.monotonic(); g.wait("gestellt", 120); window = time.monotonic() - t0
    writes = g.qmp("query-blockstats"); g.kill()
    print(f"INFO R7: Schreibfenster {window:.1f} s, Schreibzugriffe {[x['stats']['wr_operations'] for x in writes if x.get('qdev')]}", flush=True)
    ok = True; seen = {}
    for i in range(20):
        w, d = new(a, f"r7-{i:02}", a.efi, state(trial="b", tries=3)); g = Guest(d, w, drive=f",iops_wr={a.iops}")
        g.wait(a.mark, 60); time.sleep(window * (i + 0.5) / 20); g.kill()
        files = boot_files(d); left = {k.split("/")[-1]: (v or b"").count(b"\n") for k, v in files.items() if "slots" in k or k.endswith(("limine.conf", "limine.new"))}
        tries = re.search(rb"tries=(\d)", files.get("::" + SLOTS) or files.get("::/boot/zehos-slots.new") or b"")
        shutil.copyfile(w / "serial.log", w / "abbruch.log"); fs = d.fsck()[1]
        t = starts(once(w, d)); s = d.get(SLOTS)
        after = d.fsck()[1].count("\n") - clean_fsck; kernels = [hashlib.sha256(d.get(f"/boot/kernel-{x}.elf")).digest() for x in "ab"]
        good = len(t) == 2 and t[0] == "N4:b" and t[1] == "K:0.8.902" and s in (state(trial="b", tries=2).encode(), state(trial="b", tries=1).encode()) \
            and kernels == [hashlib.sha256((a.kit / x).read_bytes()).digest() for x in ("a.elf", "b.elf")]
        ok &= report(f"R7 {i:02}", good, f"nach Abbruch {left} tries={tries and tries.group(1).decode()}, fsck-Zeilen {fs.count(chr(10)) - clean_fsck:+d}; danach {t}, {re.search(rb'tries=.', s or b'?') and re.search(rb'tries=.', s).group().decode()}, fsck danach {after:+d}, Reste {[k for k in boot_files(d) if k.endswith('.new')]}")
    return ok


def r8(a): return fallback(a, "R8", None, 3 * a.seconds + 90, remove_kernel=True)


def series(g, count, want, name):
    bad = 0
    for i in range(count):
        mark = len(g.text())
        if i: g.qmp("system_reset")
        try: g.wait(READY, 60, mark if i else 0)
        except TimeoutError: pass
        t = starts(g.text()[mark if i else 0:])
        if t != want(i): bad += 1; print(f"FAIL {name} Start {i}: {t}", flush=True)
    return bad


def r9(a):
    w, d = new(a, "r9", a.efi, state()); before = boot_files(d); g = Guest(d, w)
    bad = series(g, 50, lambda i: ["N4:a", "K:0.8.901"], "R9"); g.kill()
    ok = report("R9", bad == 0 and boot_files(d) == before, f"50 Starts, {bad} Fehlstarts, Dateien unveraendert: {boot_files(d) == before}")
    # F2: dieselbe Zahl Starts, aber jeder schreibt: fuenfmal 9 Proben und 1 Rueckfall
    bad = 0; w, d = new(a, "r9-schreibend", a.efi, None)
    for _ in range(5):
        d.put(SLOTS, state(trial="b", tries=9)); g = Guest(d, w)
        bad += series(g, 10, lambda i: ["N4:b", "K:0.8.902"] if i < 9 else ["N4:a", "K:0.8.901"], "F2"); g.kill(); bad += d.get(SLOTS) != AFTER_FALLBACK
    return report("F2", bad == 0, f"50 schreibende Starts, {bad} Abweichungen") and ok


CASES = dict(r1=r1, r2=r2, r3=r3, r3w=r3w, r4=r4, r4t=r4t, r4g=r4g, r5=r5, r6=r6, r7=r7, r8=r8, r9=r9)

if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--kit", type=Path, required=True); p.add_argument("--installed", type=Path, required=True); p.add_argument("--work", type=Path, required=True)
    p.add_argument("--efi", default="n4t.efi"); p.add_argument("--seconds", type=int, default=120, help="Zeit, mit der --efi gebaut ist")
    p.add_argument("--tco", nargs="*", default=["-global", "ICH9-LPC.noreboot=false"]); p.add_argument("--iops", type=int, default=4, help="R7: Schreibzugriffe je Sekunde"); p.add_argument("--inplace", action="store_true", help="--efi ist mit -DN4_INPLACE gebaut")
    p.add_argument("cases", nargs="+")
    a = p.parse_args(); inplace(a); a.mark = "N4: Vorschaltprogramm" if a.inplace else "N4: Probe, ein"; a.base = a.work / "base" / "base.img"; result = True
    if "prepare" in a.cases: prepare(a)
    for c in a.cases:
        if c == "prepare": continue
        try: result &= bool(CASES[c](a))
        except Exception as e: result = False; print(f"FAIL {c}: {e!r}", flush=True)
    print("ALLE PASS" if result else "FEHLER DABEI", flush=True); sys.exit(not result)
