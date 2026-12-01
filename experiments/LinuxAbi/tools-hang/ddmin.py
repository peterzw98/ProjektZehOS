import subprocess, sys, os
lo, hi = int(sys.argv[1]), int(sys.argv[2])
os.environ["FZ_REBUILD"] = "0"
n = [0]
def test(keep):
    keep = set(keep); skip = [i for i in range(lo, hi) if i not in keep]
    n[0] += 1
    cfg = f"{lo} {hi} " + " ".join(map(str, skip))
    out = subprocess.run([sys.executable, "-I", "fztools/trial.py", f"dd{n[0]}", cfg, "1"], capture_output=True, text=True).stdout
    h = "HANG" in out
    print(f"Versuch {n[0]}: behalten {len(keep)} -> {'HANG' if h else 'ok'}  {out.strip()[-50:]}", flush=True)
    return h
S = list(range(lo, hi)); g = 2
assert test(S)
while len(S) >= 2:
    chunk = max(1, len(S) // g); subsets = [S[i:i+chunk] for i in range(0, len(S), chunk)]
    done = False
    for sub in subsets:
        if test(sub): S = sub; g = 2; done = True; break
    if not done:
        for sub in subsets:
            comp = [x for x in S if x not in sub]
            if comp and test(comp): S = comp; g = max(g - 1, 2); done = True; break
    if not done:
        if g >= len(S): break
        g = min(len(S), g * 2)
print("MINIMAL", S, flush=True)
