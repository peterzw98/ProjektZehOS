"""Referenzbild und Paketmanifeste der SDL-Beispiele."""
import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
import package2

spec = importlib.util.spec_from_file_location("sdl_demo_guest", ROOT / "scripts/test-sdl-guest.py")
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)
compare = guest.sysroot_guest.load("sdl_demo_compare", "png-compare.py")


class SdlDemoTests(unittest.TestCase):
    def test_reference_detects_wrong_pixel(self):
        with tempfile.TemporaryDirectory() as tmp:
            ref, changed = Path(tmp) / "ref.png", Path(tmp) / "changed.png"
            guest.reference(ref)
            width, height, rows, _, _ = compare.dekodiere(ref)
            self.assertEqual((width, height), guest.FRAME)
            rows[40] = bytearray(rows[40])
            rows[40][40 * 3] ^= 0xff
            guest.png(changed, width, height, rows)
            self.assertEqual(compare.vergleiche(ref, changed, 0)[3], 1)

    def test_package_specs_have_distinct_entries(self):
        for version in (2, 3):
            name = f"sdl{version}-demo"
            manifest = package2.load_spec(ROOT / "pkgs/sdl3-beispiele" / f"{name}.toml")
            self.assertEqual(manifest["entry"], f"usr/bin/{name}")
            self.assertIn("musl>=1.2.6-r3", manifest["depends"])


if __name__ == "__main__":
    unittest.main()
