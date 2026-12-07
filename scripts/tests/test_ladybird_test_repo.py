import importlib.util
from pathlib import Path
import sys
import tempfile
import tomllib
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "build-ladybird-test-repo.py"
sys.path.insert(0, str(SCRIPT.parent))


class LadybirdTestRepoTests(unittest.TestCase):
    def setUp(self):
        spec = importlib.util.spec_from_file_location("ladybird_test_repo", SCRIPT)
        self.builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.builder)

    def test_application_lists_headless_hub_and_js(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            targets = self.builder.ladybird_programs(root)
        hub = "usr/lib/ladybird/bin/Hub"
        self.assertIn(hub, targets)
        self.assertIn("usr/lib/ladybird/bin/js", targets)
        self.assertEqual(root / "build/bin/Hub", targets[hub])
        self.assertNotIn("usr/bin/ladybird", targets)

    def test_strip_keeps_debug_outside_package(self):
        import subprocess
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            source = root / "hello.c"
            source.write_text("int main(void){return 0;}\n")
            binary = root / "Hub"
            subprocess.run(["gcc", "-g", "-o", str(binary), str(source)], check=True)
            debug = root / "debug"
            result = self.builder.strip_programs({"usr/lib/ladybird/bin/Hub": binary}, root / "out", debug)
            stripped = result["usr/lib/ladybird/bin/Hub"]
            self.assertLess(stripped.stat().st_size, binary.stat().st_size)
            self.assertTrue((debug / "Hub.debug").is_file())
            self.assertIn(b".gnu_debuglink", subprocess.run(["readelf", "-S", str(stripped)], capture_output=True, check=True).stdout)
            self.assertNotIn(b".debug_info", subprocess.run(["readelf", "-S", str(stripped)], capture_output=True, check=True).stdout)

    def test_size_limit_rejects_100_mib(self):
        with tempfile.TemporaryDirectory() as temporary:
            big = Path(temporary) / "big"
            with big.open("wb") as handle:
                handle.truncate(self.builder.MAX_FILE)
            with self.assertRaises(SystemExit):
                self.builder.check_size_limit({"usr/big": big})

    def test_jit_test_repo_uses_same_name_and_separate_release(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            cache = root / "build/CMakeCache.txt"
            cache.parent.mkdir()
            cache.write_text("ENABLE_JS_JIT:BOOL=OFF\n", encoding="utf-8")
            baseline, _ = next(self.builder.package_set(root, root, root))
            self.assertEqual(tomllib.loads(baseline.read_text(encoding="utf-8"))["release"], 1)

            cache.write_text("ENABLE_JS_JIT:BOOL=ON\n", encoding="utf-8")
            cache.with_name("zehos-js-jit-mode").write_text("ON\n", encoding="utf-8")
            jit, _ = next(self.builder.package_set(root, root, root, jit=True))
            fields = tomllib.loads(jit.read_text(encoding="utf-8"))
            self.assertEqual((fields["id"], fields["version"], fields["release"]), ("ladybird", "0.0.0", 2))

    def test_jit_test_repo_requires_the_explicit_flag_and_matching_cache(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            with self.assertRaisesRegex(ValueError, "ENABLE_JS_JIT"):
                next(self.builder.package_set(root, root, root, jit=True))
            cache = root / "build/CMakeCache.txt"
            cache.parent.mkdir()
            cache.write_text("ENABLE_JS_JIT:BOOL=ON\n", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "ENABLE_JS_JIT"):
                next(self.builder.package_set(root, root, root))

    def test_jit_rejects_reconfiguration_without_completed_build(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            cache = root / "build/CMakeCache.txt"
            cache.parent.mkdir()
            mode = cache.with_name("zehos-js-jit-mode")
            mode.write_text("pending\n", encoding="utf-8")
            for jit in (False, True):
                cache.write_text(f"ENABLE_JS_JIT:BOOL={'ON' if jit else 'OFF'}\n", encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "erfolgreich abgeschlossener Bau"):
                    next(self.builder.package_set(root, root, root, jit=jit))

    def test_frontend_manifest_resolves_menu_entry_and_public_link(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            frontend, programs = next(self.builder.package_set(root, root, root, with_frontend=True))
            fields = tomllib.loads(frontend.read_text(encoding="utf-8"))
        entry = "usr/lib/ladybird/bin/ladybird-zehos"
        self.assertEqual(fields["entry"], entry)
        self.assertIn(entry, fields["exec"])
        self.assertIn(entry, programs)
        self.assertIn("libzehos>=1.1.0-r1", fields["depends"])
        self.assertEqual(fields["link"]["usr/bin/ladybird"], "../lib/ladybird/bin/ladybird-zehos")
        self.assertEqual(fields["memory-mib"], self.builder.MEMORY_MIB)
        self.assertEqual(self.builder.MEMORY_MIB, 1536)

    def test_input_fixture_installs_form_and_link_target_together(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            transport = root / "source/Base/res/ladybird/pdfjs/pdfjs-ladybird-transport.mjs"
            transport.parent.mkdir(parents=True)
            transport.touch()
            for subdir in ("build", "web"):
                (root / "build/vcpkg_installed/x64-linux/share/pdfjs" / subdir).mkdir(parents=True)
            package = self.builder.package_set(root, root, root, with_frontend=True, input_fixture=True)
            next(package)
            _, resources = next(package)
        destination = "usr/lib/ladybird/share/Lagom/ladybird"
        self.assertEqual(resources[f"{destination}/zehos-start.html"].name, "form.html")
        self.assertEqual(resources[f"{destination}/static.html"].name, "static.html")

    def test_navigation_fixture_installs_second_page_with_static_start(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            transport = root / "source/Base/res/ladybird/pdfjs/pdfjs-ladybird-transport.mjs"
            transport.parent.mkdir(parents=True)
            transport.touch()
            for subdir in ("build", "web"):
                (root / "build/vcpkg_installed/x64-linux/share/pdfjs" / subdir).mkdir(parents=True)
            package = self.builder.package_set(root, root, root, with_frontend=True, navigation_fixture=True)
            next(package)
            _, resources = next(package)
        destination = "usr/lib/ladybird/share/Lagom/ladybird"
        self.assertEqual(resources[f"{destination}/zehos-start.html"].name, "static.html")
        self.assertEqual(resources[f"{destination}/nav.html"].name, "nav.html")
        self.assertEqual(resources[f"{destination}/klick.html"].name, "klick.html")

    def test_zehos_pages_replace_newtab_and_add_error_templates(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            transport = root / "source/Base/res/ladybird/pdfjs/pdfjs-ladybird-transport.mjs"
            transport.parent.mkdir(parents=True)
            transport.touch()
            newtab = root / "source/Base/res/ladybird/about-pages/newtab.html"
            newtab.parent.mkdir(parents=True)
            newtab.write_text("upstream", encoding="utf-8")
            (newtab.parent / "history.html").write_text("upstream", encoding="utf-8")
            for subdir in ("build", "web"):
                (root / "build/vcpkg_installed/x64-linux/share/pdfjs" / subdir).mkdir(parents=True)
            package = self.builder.package_set(root, root, root)
            next(package)
            _, resources = next(package)
            destination = "usr/lib/ladybird/share/Lagom/ladybird"
            for kind in ("ungueltig", "zertifikat", "nicht-erreichbar"):
                page = resources[f"{destination}/templates/zehos-fehler-{kind}.html"]
                self.assertEqual(page.name, f"fehler-{kind}.html")
                self.assertTrue(page.is_file())
            text = resources[f"{destination}/about-pages/newtab.html"].read_text(encoding="utf-8")
        self.assertEqual(resources[f"{destination}/about-pages/einstellungen.html"].name, "einstellungen.html")
        # ui-zehos-14: verlauf.html ersetzt Ladybirds about:history.
        self.assertEqual(resources[f"{destination}/about-pages/history.html"].name, "verlauf.html")
        # ui-zehos-16: Suchfeld von "Neuer Tab" ueber about:suche.
        self.assertEqual(resources[f"{destination}/about-pages/suche.html"].name, "suche.html")
        self.assertIn("Ladybird 6fba5b78 auf ZehOS", text)
        self.assertNotIn("@LADYBIRD_COMMIT@", text)
        self.assertNotIn("upstream", text)

    def test_frontend_repo_carries_image_pages_probe_and_fonts(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            transport = root / "source/Base/res/ladybird/pdfjs/pdfjs-ladybird-transport.mjs"
            transport.parent.mkdir(parents=True)
            transport.touch()
            for subdir in ("build", "web"):
                (root / "build/vcpkg_installed/x64-linux/share/pdfjs" / subdir).mkdir(parents=True)
            package = self.builder.package_set(root, root, root, with_frontend=True)
            next(package)
            _, resources = next(package)
        destination = "usr/lib/ladybird/share/Lagom/ladybird"
        for name in ("static.html", "css.html", "js.html", "img.html", "probe.png",
                     "fonts/DejaVuSans.ttf", "fonts/DejaVuSerif.ttf"):
            self.assertTrue(resources[f"{destination}/{name}"].is_file(), name)
        self.assertEqual(resources[f"{destination}/zehos-start.html"].name, "static.html")

    def test_page_patch_names_the_packaged_templates(self):
        patch = (SCRIPT.parents[1] / "pkgs/ladybird/patches/ui-zehos-6-seiten.patch").read_text(encoding="utf-8")
        for name in self.builder.ERROR_PAGES:
            self.assertIn(f'"resource://ladybird/templates/zehos-{name}"sv', patch)
