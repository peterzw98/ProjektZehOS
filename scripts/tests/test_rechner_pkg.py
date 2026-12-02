"""Prueft, dass pkgs/rechner dieselben Quellen traegt wie die Wasm-Version und libzehos (ein Rezept sieht nur sich selbst)."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
RECIPE = ROOT / "pkgs/rechner"
SRC = ROOT / "experiments/Rechner.Wasi"


class RechnerRecipeTests(unittest.TestCase):
    def test_copies_match_sources(self):
        pairs = [("calc.c", SRC / "src/calc.c"), ("calc.h", SRC / "src/calc.h"), ("app_native.c", SRC / "src/app_native.c"),
                 ("calc_test.c", SRC / "tests/calc_test.c"), ("zehos.h", ROOT / "pkgs/libzehos/zehos.h"),
                 ("libzehos.c", ROOT / "pkgs/libzehos/libzehos.c")]
        for name, original in pairs:
            self.assertEqual((RECIPE / name).read_bytes(), original.read_bytes(), name)

    def test_license_and_local_list(self):
        expected = (ROOT / "LICENSE").read_bytes().replace(b"\r\n", b"\n")
        self.assertEqual((RECIPE / "COPYING").read_bytes(), expected)
        recipe = (RECIPE / "package.toml").read_text()
        for name in ("app_native.c", "calc.c", "calc.h", "calc_test.c", "zehos.h", "libzehos.c", "COPYING"):
            self.assertIn(f'"{name}"', recipe, name)


if __name__ == "__main__":
    unittest.main()
