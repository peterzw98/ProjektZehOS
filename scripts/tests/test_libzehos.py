"""Prueft libzehos (pkgs/libzehos) gegen ein nachgebildetes /dev/zehos auf dem Host (benoetigt gcc)."""
from pathlib import Path
import hashlib
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "pkgs/libzehos"
DEV = ROOT / "pkgs/libzehos-dev"


class LibzehosCopyTests(unittest.TestCase):
    def test_dev_recipe_carries_same_sources(self):
        # build.sh sieht nur das eigene Rezept, deshalb liegen Header und Quelle in beiden; sie muessen gleich bleiben.
        for name in ("zehos.h", "libzehos.c"):
            self.assertEqual((LIB / name).read_bytes(), (DEV / name).read_bytes(), name)

    def test_recipes_carry_lgpl21_license(self):
        # Beide Pakete legen COPYING unter usr/share/licenses/<id>/ ab; libzehos steht unter LGPL-2.1-or-later (Lars, 5.12.:
        # SDL3 und andere Nicht-GPL-Programme duerfen linken; NetSurf, GPL-2.0-only, ebenso, deshalb nicht LGPL-3).
        # COPYING ist der unveraenderte LGPL-2.1-Text (Debian /usr/share/common-licenses/LGPL-2.1), geprueft per SHA-256.
        expected = "20e50fe7aae3e56378ebf0417d9de904f55a0e61e4df315333e632a4d3555d95"
        for recipe in (LIB, DEV):
            text = (recipe / "COPYING").read_bytes()
            self.assertEqual(hashlib.sha256(text).hexdigest(), expected, recipe.name)
            self.assertTrue(text.lstrip().startswith(b"GNU LESSER GENERAL PUBLIC LICENSE"), recipe.name)
            self.assertIn('"COPYING"', (recipe / "package.toml").read_text(), recipe.name)
            self.assertIn(f"/output/files/usr/share/licenses/{recipe.name}/COPYING",
                          (recipe / "build.sh").read_text(), recipe.name)

    def test_spdx_and_manifest_license_agree(self):
        # Quelle, Header und Manifest nennen dieselbe Lizenz (LGPL-2.1-or-later); die Rezepte mit Kopien von libzehos.c ebenso.
        for recipe in (LIB, DEV):
            self.assertIn('license = "LGPL-2.1-or-later"', (recipe / "manifest.toml").read_text(), recipe.name)
        for path in sorted((ROOT / "pkgs").glob("*/libzehos.c")) + sorted((ROOT / "pkgs").glob("*/zehos.h")):
            first = path.read_text().splitlines()[0]
            self.assertIn("SPDX-License-Identifier: LGPL-2.1-or-later", first, str(path))


@unittest.skipIf(shutil.which("gcc") is None, "gcc fehlt")
class LibzehosHostTests(unittest.TestCase):
    def test_contract_and_library_logic(self):
        with tempfile.TemporaryDirectory() as directory:
            program = Path(directory) / "libzehos-host"
            subprocess.run(["gcc", "-std=gnu11", "-O1", "-Wall", "-Wextra", "-Werror", "-I", LIB,
                            ROOT / "scripts/tests/libzehos-host.c", LIB / "libzehos.c",
                            "-Wl,--wrap=open,--wrap=ioctl", "-o", program], check=True)
            result = subprocess.run([program], capture_output=True, text=True, timeout=30)
            self.assertEqual((result.returncode, result.stdout.strip()), (0, "libzehos-host ok"),
                             result.stdout + result.stderr)

    def test_header_compiles_as_cpp(self):
        if shutil.which("g++") is None:
            self.skipTest("g++ fehlt")
        with tempfile.TemporaryDirectory() as directory:
            include = Path(directory) / "zehos"
            include.mkdir()
            shutil.copy(LIB / "zehos.h", include / "zehos.h")
            source = Path(directory) / "t.cpp"
            source.write_text("#include <zehos/zehos.h>\nint main() { zehos_event e{}; return e.type; }\n")
            subprocess.run(["g++", "-std=c++17", "-Wall", "-Werror", "-I", directory, "-c", source,
                            "-o", Path(directory) / "t.o"], check=True)


if __name__ == "__main__":
    unittest.main()
