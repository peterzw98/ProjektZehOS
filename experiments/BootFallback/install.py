#!/usr/bin/env python3
"""N4: installiert ZehOS einmal in QEMU/OVMF auf eine neue 32-GiB-Platte (Sparse) und prueft offline. Ergebnis: <work>/target.img."""
import argparse, importlib.util, shutil, sys
from pathlib import Path
root = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("gpt", root / "scripts/test-installer-gpt-guest.py")
gpt = importlib.util.module_from_spec(spec); spec.loader.exec_module(gpt)
p = argparse.ArgumentParser(description=__doc__)
for name in ("iso", "payload", "boot-config", "work"): p.add_argument("--" + name, type=Path, required=True)
p.add_argument("--version", required=True); p.add_argument("--timeout", type=float, default=300)
a = p.parse_args(); a.accel = "kvm"; a.iso_recovery = a.iso
work = gpt.storage.new_work_dir(a.work)
shutil.copyfile("/usr/share/OVMF/OVMF_VARS_4M.fd", work / "vars.fd")
gpt.storage.MACHINE_BASE += ["-drive", "if=pflash,format=raw,readonly=on,file=/usr/share/OVMF/OVMF_CODE_4M.fd",
                             "-drive", f"if=pflash,format=raw,file={work / 'vars.fd'}", *gpt.CDROM_FIRST]
gpt.install(a, work, 32 * gpt.GIB)
print("installiert:", work / "target.img")
