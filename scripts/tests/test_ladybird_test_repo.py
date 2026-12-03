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

    def test_frontend_manifest_resolves_menu_entry_and_public_link(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            frontend, programs = next(self.builder.package_set(root, root, root, with_frontend=True))
            fields = tomllib.loads(frontend.read_text(encoding="utf-8"))
        entry = "usr/lib/ladybird/bin/ladybird-zehos"
        self.assertEqual(fields["entry"], entry)
        self.assertIn(entry, fields["exec"])
        self.assertIn(entry, programs)
        self.assertIn("libzehos>=1.0.0-r1", fields["depends"])
        self.assertEqual(fields["link"]["usr/bin/ladybird"], "../lib/ladybird/bin/ladybird-zehos")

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
