#!/usr/bin/env python3
"""Gastprobe N3-Z Punkt 3 (cargo); Beschreibung und Optionen in sysroot_guest.py."""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import sysroot_guest  # noqa: E402

if __name__ == "__main__":
    sys.exit(sysroot_guest.main("cargo"))
