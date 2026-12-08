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
        self.assertEqual(manifest(LIB)["release"], 2)
        self.assertEqual(manifest(DEV)["release"], 2)
        self.assertIn("sdl3>=3.4.22-r2", manifest(DEV)["depends"])

    def test_backends_outside_plan_stay_off(self):
        build = (LIB / "build.sh").read_text(encoding="utf-8")
        for option in ("X11", "WAYLAND", "DISKAUDIO", "ALSA", "JACK", "PULSEAUDIO", "SNDIO", "OPENGL", "OPENGLES", "VULKAN", "GPU", "TESTS", "JOYSTICK", "HAPTIC",
                       "CAMERA", "HIDAPI", "KMSDRM", "PIPEWIRE", "DBUS", "LIBUDEV", "DEPS_SHARED"):
            self.assertIn(f"-DSDL_{option}=OFF", build, option)
        for option in ("VIDEO", "DUMMYVIDEO", "OFFSCREEN"):
            self.assertNotIn(f"-DSDL_{option}=OFF", build, option)

    def test_audio_uses_oss_and_dummy(self):
        build = (LIB / "build.sh").read_text(encoding="utf-8")
        for option in ("AUDIO", "OSS", "DUMMYAUDIO"):
            self.assertIn(f"-DSDL_{option}=ON", build, option)
        self.assertIn("^#define SDL_AUDIO_DRIVER_OSS 1", build)

    def test_zehos_driver_links_libzehos(self):
        # SDL-1: Treiber zehos als Patch, libSDL3 linkt dynamisch gegen libzehos.so.1 (Paket libzehos, nicht eingebunden).
        for recipe in (LIB, DEV):
            for name in ("zehos.h", "libzehos.c"):
                self.assertEqual((recipe / name).read_bytes(), (ROOT / "pkgs/libzehos" / name).read_bytes(), f"{recipe.name}/{name}")
            self.assertEqual(tomllib.loads((recipe / "package.toml").read_text(encoding="utf-8"))["local"], ["zehos.h", "libzehos.c"])
        build = (LIB / "build.sh").read_text(encoding="utf-8")
        self.assertIn("-DSDL_ZEHOS=ON", build)
        self.assertIn('[ "$needed" = "libc.musl-x86_64.so.1 libzehos.so.1 " ]', build)
        self.assertIn("libzehos>=1.0.0-r1", manifest(LIB)["depends"])
        self.assertIn("libzehos-dev>=1.0.0-r1", manifest(DEV)["depends"])
        patch = (LIB / "patches/0001-video-zehos.patch").read_text(encoding="utf-8")
        for line in ("+#cmakedefine SDL_VIDEO_DRIVER_ZEHOS 1", "+    &ZEHOS_bootstrap,", "+    sdl_link_dependency(zehos LIBS zehos)",
                     "+++ b/src/video/zehos/SDL_zehosvideo.c", "+++ b/src/video/zehos/SDL_zehosframebuffer.c"):
            self.assertIn(line, patch)
        # Der Treiber steht in der Bootstrap-Liste vor offscreen und dummy (die nur auf Hinweis laufen).
        self.assertLess(patch.index("&ZEHOS_bootstrap"), patch.index(" #ifdef SDL_VIDEO_DRIVER_OFFSCREEN\n     &OFFSCREEN_bootstrap"))

    def test_events_patch_maps_device_events(self):
        # SDL-2: Ereignisse 1-10 von /dev/zehos, Scancode-Tabelle und relativer Modus ueber zehos_pointer_capture.
        patch = (LIB / "patches/0002-zehos-events.patch").read_text(encoding="utf-8")
        for line in ("+++ b/src/video/zehos/SDL_zehosevents.c", "+++ b/src/video/zehos/SDL_zehoskeys.c",
                     "+    SDL_GetMouse()->SetRelativeMouseMode = ZEHOS_SetRelativeMouseMode;",
                     "+    result = zehos_pointer_capture(data->fd, 1);", "+                zehos_pointer_capture(held->fd, 0);",
                     "+    ZEHOS_InitEvents(_this);",
                     # Tastaturfokus folgt der Eingabe je Fenster; Keycodes nach der deutschen Belegung des Kernels.
                     "+        SDL_SetKeyboardFocus(window);", "+    SDL_SetKeymap(ZEHOS_CreateKeymap(), false);", "+    SDL_SetKeymapEntry(keymap, SDL_SCANCODE_RALT, SDL_KMOD_NONE, SDLK_MODE);",
                     # Fenster mit Fokus zuerst; Wechsel gibt frei, was das alte Fenster hielt.
                     "+        ZEHOS_PumpWindow(focus);", "+            ZEHOS_ReleaseAll(focus);",
                     "+    { SDL_SCANCODE_Y, 'z', 'Z', 0 },", "+    { SDL_SCANCODE_Z, 'y', 'Y', 0 },",
                     "+    { SDL_SCANCODE_APOSTROPHE, 0xE4, 0xC4, 0 },", "+    { SDL_SCANCODE_MINUS, 0xDF, '?', '\\\\' },"):
            self.assertIn(line, patch)
        for event in ("KEY_DOWN", "KEY_UP", "TEXT", "POINTER_MOVE", "BUTTON_DOWN", "BUTTON_UP", "WHEEL", "RESET",
                      "POINTER_DELTA", "RESIZE"):
            self.assertIn(f"+    case ZEHOS_EV_{event}:", patch, event)
        # Pfeile (72/75/77/80), Entf 83, AltGr 96 wie in docs/PAKETE_ERSTELLEN.md; F11/F12 und die ISO-Taste.
        for code, scancode in ((72, "UP"), (75, "LEFT"), (77, "RIGHT"), (80, "DOWN"), (83, "DELETE"), (96, "RALT"),
                               (59, "F1"), (68, "F10"), (87, "F11"), (88, "F12"), (86, "NONUSBACKSLASH"), (55, "KP_MULTIPLY")):
            self.assertRegex(patch, rf"\[{code}\] = SDL_SCANCODE_{scancode}\b")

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
