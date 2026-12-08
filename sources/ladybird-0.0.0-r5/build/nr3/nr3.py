#!/usr/bin/env python3
"""Erzeugt nr3.json aus den Linkzeilen (linkline-<Programm>.txt). Aufruf: nr3.py <linkline-ordner> [<build-ordner> <strip>]
Ohne build-ordner nur per_target (zum Abgleich mit r2)."""
import json, os, shlex, subprocess, sys, tempfile

d = sys.argv[1]
build = sys.argv[2] if len(sys.argv) > 2 else None
strip = sys.argv[3] if len(sys.argv) > 3 else None
LGPL = ("libavcodec", "libavutil", "libswresample", "libidn2", "libunistring")

per, files = {}, {}
for name in sorted(os.listdir(d)):
    if not name.startswith("linkline-"):
        continue
    t = name[len("linkline-"):-len(".txt")]
    toks = shlex.split(open(os.path.join(d, name)).read())
    ins = []
    for i, k in enumerate(toks):
        if k.startswith("-") or k in (":", "&&", "/usr/bin/g++"):
            continue
        if toks[i - 1] == "-o" or toks[i - 1] in ("-isystem", "-B", "-L", "-MF", "-MT"):
            continue
        if k.endswith((".a", ".o", ".so")):
            ins.append(k)
    lg = sorted({os.path.basename(k) for k in ins if os.path.basename(k).startswith(LGPL)})
    per[t] = {"inputs": len(ins), "lgpl": lg, "lgpl_count": len(lg)}
    for k in ins:
        files[k] = os.path.basename(k).startswith(LGPL)

out = {"per_target": per}
if build:
    def size_raw(p): return os.path.getsize(os.path.join(build, p))
    def size_strip(p):
        with tempfile.TemporaryDirectory() as tmp:
            c = os.path.join(tmp, "x")
            subprocess.run([strip, "--strip-debug", "-o", c, os.path.join(build, p)], check=True)
            return os.path.getsize(c)
    non = sorted(k for k, l in files.items() if not l)
    lg = sorted(k for k, l in files.items() if l)
    out.update({"unique_nonlgpl_files": len(non),
                "nonlgpl_raw_bytes": sum(size_raw(p) for p in non),
                "nonlgpl_strip_debug_bytes": sum(size_strip(p) for p in non),
                "unique_lgpl_files": len(lg),
                "lgpl_raw_bytes": sum(size_raw(p) for p in lg),
                "lgpl_names": sorted({os.path.basename(p) for p in lg})})
json.dump(out, sys.stdout, indent=1)
