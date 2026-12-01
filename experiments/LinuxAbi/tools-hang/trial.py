#!/usr/bin/env python3
# trial.py <name> "<cfg>" [smp]: baut Fuzz mit /fz.cfg, startet Gast, meldet HANG (i, nr) oder Ende.
import os, re, subprocess, sys, time, shutil, importlib.util, functools
from pathlib import Path
R = Path("/home/peter/zehos-team/agent-peter-engineer/wt-n5j"); W = Path("/home/peter/zehos-team/agent-peter-engineer/fz"); W.mkdir(exist_ok=True)
name, cfg = sys.argv[1], sys.argv[2]; smp = sys.argv[3] if len(sys.argv) > 3 else "1"
d = W / name; d.mkdir(exist_ok=True); (d / "fz.cfg").write_text(cfg)
env = dict(os.environ, DOTNET_ROOT=str(Path.home() / ".dotnet"), CC=str(Path.home() / "musl-wrap/musl-gcc"))
tools = sorted((R / ".tools/cosmos-tools").glob("*"))[-1]
env["PATH"] = f"{tools}:{Path.home()}/.dotnet:{env['PATH']}"
if os.environ.get("FZ_REBUILD", "1") == "1":
    subprocess.run(["sh", R / "experiments/LinuxAbi/build.sh", "fuzz"], env=env, check=True, capture_output=True)
subprocess.run([sys.executable, "-I", R / "scripts/test-linux-run.py", "bundle", d / "b", R / "experiments/LinuxAbi/out/fuzz/syscall_fuzz", "--file", f"/fz.cfg={d/'fz.cfg'}"], env=env, check=True, capture_output=True)
iso = R / "ProjektZeh/bin/Release/net10.0/linux-x64/cosmos/ProjektZeh.iso"; iso.unlink(missing_ok=True)
r = subprocess.run(["dotnet", "build", R / "ProjektZeh/ProjektZeh.csproj", "--configuration", "Release", "-warnaserror", "-p:ZehOSLinuxRunProbe=true", f"-p:ZehOSLinuxRunBundle={d/'b'}"], env=env, capture_output=True, text=True)
if r.returncode: print("BAU FEHLER", r.stdout[-1500:]); sys.exit(2)
shutil.copy(iso, d / "t.iso")
spec = importlib.util.spec_from_file_location("pg", R / "scripts/test-wasm-doom-desktop.py"); h = importlib.util.module_from_spec(spec); spec.loader.exec_module(h)
(d / "seed").mkdir(exist_ok=True); h.create_disk(d / "seed", d / "data.qcow2"); port = h.free_port()
os.environ["ZEHOS_QEMU_SMP"] = smp
orig = h.subprocess.Popen; h.subprocess.Popen = functools.partial(orig, start_new_session=True)
vm = h.start_qemu(d / "t.iso", d / "data.qcow2", d, port, "kvm", None); h.subprocess.Popen = orig
ser = d / "serial.log"; t0 = time.time(); res = "ZEIT"
while time.time() - t0 < 240 and vm.poll() is None:
    time.sleep(2)
    if not ser.exists(): continue
    t = ser.read_bytes().decode("latin1")
    if os.environ.get("FZ_DUMP") and "[FAILFAST]" in t: res = "FAILFAST"; break
    m = re.search(r"HANG i=\d+ nr=\S+", t)
    if m: res = m.group(0); break
    if "LINUX_RUN status syscall_fuzz" in t: res = "ENDE " + re.search(r"LINUX_RUN status syscall_fuzz.*", t).group(0)[:60]; break
if os.environ.get("FZ_DUMP") and res == "FAILFAST":
    import json, socket, bisect
    time.sleep(3)
    syms = []
    for line in subprocess.run(["nm", "-n", "--defined-only", str(R / "ProjektZeh/bin/Release/net10.0/linux-x64/ProjektZeh.elf")], capture_output=True, text=True).stdout.splitlines():
        q = line.split(None, 2)
        if len(q) == 3 and q[1] in "tTwWiI": syms.append((int(q[0], 16), q[2]))
    A = [a for a, _ in syms]
    def sym(a):
        i = bisect.bisect_right(A, a) - 1
        return f"{syms[i][1]}+0x{a-syms[i][0]:x}" if i >= 0 and a - syms[i][0] < 0x100000 else None
    s = socket.create_connection(("127.0.0.1", port), timeout=20); f = s.makefile("rw"); f.readline()
    f.write(json.dumps({"execute": "qmp_capabilities"}) + "\n"); f.flush(); f.readline()
    def hmp(c):
        f.write(json.dumps({"execute": "human-monitor-command", "arguments": {"command-line": c}}) + "\n"); f.flush()
        while True:
            r = json.loads(f.readline())
            if "return" in r: return r["return"]
    hmp("cpu 0"); rg = hmp("info registers"); rsp = re.search(r"RSP=([0-9a-f]{16})", rg).group(1); st = hmp(f"x/3072gx 0x{rsp}"); out = []
    for q in re.findall(r"0x([0-9a-f]{16})", st):
        v = int(q, 16)
        if v > 0xffffffff80000000:
            n = sym(v)
            if n: out.append(n)
    (d / "stack.raw").write_text(st); (d / "stack.txt").write_text("\n".join(out)); print("\n".join(out[:60]))
vm.kill(); (d / "data.qcow2").unlink(missing_ok=True)
print(f"{name}: {res} ({int(time.time()-t0)} s)")
