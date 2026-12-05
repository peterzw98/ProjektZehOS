"""Prueft die Rezepte pkgs/sdl3 und pkgs/sdl3-dev (SDL3-Plan, SDL-0): gleicher Bau, gleiche Quelle, Backends aus."""
from pathlib import Path
import tomllib
import unittest

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "pkgs/sdl3"
DEV = ROOT / "pkgs/sdl3-dev"


def manifest(recipe: Path) -> dict:
    return tomllib.loads((recipe / "manifest.toml").read_text(encoding="utf-8"))


class Sdl3RecipeTests(unittest.TestCase):
    def test_both_recipes_share_build_and_source(self):
        # build.sh sieht nur das eigene Rezept; beide Pakete muessen aus demselben Bau mit derselben Quelle stammen.
        for name in ("build.sh", "package.toml"):
            self.assertEqual((LIB / name).read_bytes(), (DEV / name).read_bytes(), name)
        # Patches (ab SDL-1) muessen in beiden Rezepten gleich sein, sonst bauen die Pakete verschiedene Bibliotheken.
        patches = {recipe: {p.name: p.read_bytes() for p in sorted((recipe / "patches").glob("*.patch"))} for recipe in (LIB, DEV)}
        self.assertEqual(patches[LIB], patches[DEV])

    def test_version_matches_pinned_source(self):
        recipe = tomllib.loads((LIB / "package.toml").read_text(encoding="utf-8"))
        (source,) = recipe["source"]
        self.assertEqual(source["name"], "SDL3-3.4.22.tar.gz")
        self.assertIn("/release-3.4.22/", source["url"])
        self.assertEqual(manifest(LIB)["version"], "3.4.22")
        self.assertEqual(manifest(DEV)["version"], "3.4.22")
        # SDL (Zlib) mit yuv2rgb (BSD-3-Clause); libSDL3.a in sdl3-dev enthaelt zusaetzlich src/libm (SunPro).
        self.assertEqual(manifest(LIB)["license"], "Zlib AND BSD-3-Clause")
        self.assertEqual(manifest(DEV)["license"], "Zlib AND BSD-3-Clause AND SunPro")
        build = (LIB / "build.sh").read_text()
        for line in ('cp SDL3-3.4.22/LICENSE.txt "$out/usr/share/licenses/$id/LICENSE.txt"',
                     'cp SDL3-3.4.22/src/video/yuv2rgb/LICENSE "$out/usr/share/licenses/$id/yuv2rgb-LICENSE"',
                     '"$out/usr/share/licenses/$id/libm-NOTICE"'):
            self.assertIn(line, build)
        self.assertIn("sdl3>=3.4.22-r1", manifest(DEV)["depends"])

    def test_backends_outside_plan_stay_off(self):
        build = (LIB / "build.sh").read_text(encoding="utf-8")
        for option in ("X11", "WAYLAND", "AUDIO", "OPENGL", "OPENGLES", "VULKAN", "GPU", "TESTS", "JOYSTICK", "HAPTIC",
                       "CAMERA", "HIDAPI", "KMSDRM", "PIPEWIRE", "DBUS", "LIBUDEV", "DEPS_SHARED"):
            self.assertIn(f"-DSDL_{option}=OFF", build, option)
        for option in ("VIDEO", "DUMMYVIDEO", "OFFSCREEN"):
            self.assertNotIn(f"-DSDL_{option}=OFF", build, option)

    def test_links_point_to_shipped_library(self):
        self.assertIn('cp "$lib" "$out/usr/lib/libSDL3.so.0.4.22"', (LIB / "build.sh").read_text(encoding="utf-8"))
        self.assertEqual(manifest(LIB)["link"], {"usr/lib/libSDL3.so.0": "libSDL3.so.0.4.22"})
        self.assertEqual(manifest(DEV)["link"], {"usr/lib/libSDL3.so": "libSDL3.so.0"})
        self.assertEqual(manifest(LIB)["provides"], ["so:libSDL3.so.0"])

    def test_cmake_config_imports_soname_link(self):
        # Ein neueres sdl3 (depends >=) behaelt den Soname, nicht libSDL3.so.0.4.22; build.sh schreibt die Config um.
        build = (LIB / "build.sh").read_text()
        self.assertIn("SDL3sharedTargets-release.cmake", build)
        self.assertIn("sed -i 's|/lib/libSDL3\\.so\\.0\\.4\\.22\"|/lib/libSDL3.so.0\"|'", build)
        self.assertIn("! grep -q 'libSDL3.so.0.4.22' \"$targets\"", build)


if __name__ == "__main__":
    unittest.main()
