"""Prueft die Rezepte pkgs/sdl2-compat und pkgs/sdl2-compat-dev (SDL3-Plan, SDL-3): gleicher Bau, gleiche Quellen, Abhaengigkeiten."""
from pathlib import Path
import tomllib
import unittest

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "pkgs/sdl2-compat"
DEV = ROOT / "pkgs/sdl2-compat-dev"
SDL3 = ROOT / "pkgs/sdl3"


def toml(path: Path) -> dict:
    return tomllib.loads(path.read_text(encoding="utf-8"))


class Sdl2CompatRecipeTests(unittest.TestCase):
    def test_both_recipes_share_build_and_source(self):
        # build.sh sieht nur das eigene Rezept; beide Pakete muessen aus demselben Bau mit denselben Quellen stammen.
        for name in ("build.sh", "package.toml"):
            self.assertEqual((LIB / name).read_bytes(), (DEV / name).read_bytes(), name)

    def test_sources_are_pinned(self):
        sources = {s["name"]: s for s in toml(LIB / "package.toml")["source"]}
        self.assertEqual(set(sources), {"sdl2-compat-2.32.74.tar.gz", "SDL3-3.4.22.tar.gz"})
        self.assertIn("/release-2.32.74/", sources["sdl2-compat-2.32.74.tar.gz"]["url"])
        # Die SDL3-Header kommen aus derselben Quelle wie das Paket sdl3.
        (sdl3_source,) = toml(SDL3 / "package.toml")["source"]
        self.assertEqual(sources["SDL3-3.4.22.tar.gz"], sdl3_source)
        for source in sources.values():
            self.assertRegex(source["sha256"], r"^[0-9a-f]{64}$")

    def test_manifests(self):
        lib, dev = toml(LIB / "manifest.toml"), toml(DEV / "manifest.toml")
        self.assertEqual((lib["id"], dev["id"]), ("sdl2-compat", "sdl2-compat-dev"))
        self.assertEqual((lib["version"], dev["version"]), ("2.32.74", "2.32.74"))
        self.assertEqual(lib["license"], "Zlib")
        self.assertEqual(dev["license"], "Zlib AND RSA-MD")
        # libSDL3.so.0 laedt sdl2-compat per dlopen; ohne das Paket sdl3 startet kein SDL2-Programm.
        self.assertIn("sdl3>=3.4.22-r1", lib["depends"])
        self.assertIn("sdl2-compat>=2.32.74-r1", dev["depends"])
        self.assertEqual(lib["provides"], ["so:libSDL2-2.0.so.0"])
        self.assertEqual(lib["link"], {"usr/lib/libSDL2-2.0.so.0": "libSDL2-2.0.so.0.3200.74"})
        self.assertEqual(dev["link"], {"usr/lib/libSDL2-2.0.so": "libSDL2-2.0.so.0", "usr/lib/libSDL2.so": "libSDL2-2.0.so"})

    def test_build_checks_soname_and_needed(self):
        build = (LIB / "build.sh").read_text(encoding="utf-8")
        self.assertIn('cp "$lib" "$out/usr/lib/libSDL2-2.0.so.0.3200.74"', build)
        self.assertIn("-DSDL2COMPAT_X11=OFF", build)
        self.assertIn('[ "$needed" = "libc.musl-x86_64.so.1 " ]', build)
        self.assertIn('LICENSE.txt "$out/usr/share/licenses/$id/LICENSE.txt"', build)

    def test_dev_ships_md5_notice(self):
        # libSDL2_test.a enthaelt SDL_test_md5.c (RSA Data Security); der Hinweis muss mitgeliefert werden.
        build = (LIB / "build.sh").read_text(encoding="utf-8")
        self.assertIn("libSDL2_test.a", build)
        self.assertIn("sdl2-compat-2.32.74/src/test/SDL_test_md5.c", build)
        self.assertIn('"$out/usr/share/licenses/$id/md5-NOTICE"', build)
        self.assertIn("These notices must be retained", build)


if __name__ == "__main__":
    unittest.main()
