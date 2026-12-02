"""Prueft, dass pkgs/classicube dieselben Patches, Texturen und libzehos-Quellen traegt wie ihre Vorlagen (ein Rezept
sieht nur sich selbst) und dass das Rezept die Wasm-Rasterfunktion nicht mitnimmt (N5-F: SoftGPU im Prozess)."""
from pathlib import Path
import tomllib
import unittest

ROOT = Path(__file__).resolve().parents[2]
RECIPE = ROOT / "pkgs/classicube"
WASM = ROOT / "experiments/ClassiCube.Wasi"


def text(path: Path) -> bytes:
    # pkgs/** ist im Repository LF, die Wasm-Patches tragen teils CRLF des Upstreams; build.sh gleicht ohnehin an.
    return path.read_bytes().replace(b"\r\n", b"\n")


class ClassiCubeRecipeTests(unittest.TestCase):
    def test_copies_match_sources(self):
        pairs = [("zehos.h", ROOT / "pkgs/libzehos/zehos.h"), ("libzehos.c", ROOT / "pkgs/libzehos/libzehos.c"),
                 ("Measure_ZehOS.c", WASM / "platform/Measure_ZehOS.c")]
        pairs += [(name, WASM / "texpack" / name) for name in
                  ("char.png", "default.png", "gui.png", "icons.png", "terrain.png", "TEXTURES.txt", "CC-BY-SA-3.0.txt")]
        for name, original in pairs:
            self.assertEqual(text(RECIPE / name), text(original), name)

    def test_patches_are_wasm_patches_without_raster(self):
        names = sorted(path.name for path in (RECIPE / "patches").glob("*.patch"))
        wasm = ["0001-core-zehos-target.patch", "0002-zehos-bitmap-font-only.patch", "0004-zehos-multiplayer.patch"]
        # 0005 nur nativ: SoftGPU laeuft nur hier (die Wasm-Fassung rastert im Kernel ueber raster_draw).
        self.assertEqual(names, sorted(wasm + ["0005-zehos-softgpu-delete-bound-texture.patch"]))
        for name in wasm:
            self.assertEqual(text(RECIPE / "patches" / name), text(WASM / "patches" / name), name)

    def test_license_and_local_list(self):
        self.assertEqual((RECIPE / "COPYING").read_bytes(), text(ROOT / "experiments/Wasm.DoomProbe/LICENSE"))
        recipe = tomllib.loads((RECIPE / "package.toml").read_text())
        files = {path.name for path in RECIPE.iterdir() if path.is_file()}
        files -= {"package.toml", "manifest.toml", "build.sh", "README.md", ".gitattributes"}
        self.assertEqual(sorted(recipe["local"]), sorted(files))

    def test_published_build_has_no_test_switch(self):
        self.assertIn("\nTEST=0\n", (RECIPE / "build.sh").read_text())


if __name__ == "__main__":
    unittest.main()
