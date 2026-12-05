"""Prueft, dass pkgs/doom dieselben Quellen traegt wie die Wasm-Fassung und libzehos (ein Rezept sieht nur sich selbst)."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
RECIPE = ROOT / "pkgs/doom"
PROBE = ROOT / "experiments/Wasm.DoomProbe"


def sources(text: str, pattern: str) -> list[str]:
    return re.search(pattern, text, re.S).group(1).split()


class DoomRecipeTests(unittest.TestCase):
    def test_copies_match_sources(self):
        pairs = [("doomgeneric_native.c", PROBE / "platform/doomgeneric_native.c"), ("zehos.h", ROOT / "pkgs/libzehos/zehos.h"),
                 ("libzehos.c", ROOT / "pkgs/libzehos/libzehos.c")]
        for name, original in pairs:
            self.assertEqual((RECIPE / name).read_bytes(), original.read_bytes(), name)

    def test_license_and_local_list(self):
        expected = (ROOT / "experiments/Wasm.DoomProbe/LICENSE").read_bytes().replace(b"\r\n", b"\n")
        self.assertEqual((RECIPE / "COPYING").read_bytes(), expected)
        recipe = (RECIPE / "package.toml").read_text()
        for name in ("doomgeneric_native.c", "zehos.h", "libzehos.c", "COPYING"):
            self.assertIn(f'"{name}"', recipe, name)

    def test_source_list_and_commit_match_wasm_build(self):
        wasm = (PROBE / "build.py").read_text()
        native = (RECIPE / "build.sh").read_text()
        self.assertEqual(sources(native, r'SOURCES="(.*?)"'), sources(wasm, r'SOURCES = """(.*?)"""'))
        commit = re.search(r'COMMIT = "([0-9a-f]{40})"', wasm).group(1)
        self.assertIn(commit, (RECIPE / "package.toml").read_text())
        self.assertIn(commit, native)


if __name__ == "__main__":
    unittest.main()
