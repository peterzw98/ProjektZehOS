import importlib.util
from pathlib import Path
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "build-ladybird-test-repo.py"
sys.path.insert(0, str(SCRIPT.parent))


class LadybirdTestRepoTests(unittest.TestCase):
    def test_application_lists_headless_hub_and_js(self):
        spec = importlib.util.spec_from_file_location("ladybird_test_repo", SCRIPT)
        builder = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(builder)
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            targets = builder.ladybird_programs(root)
        hub = "usr/lib/ladybird/bin/Hub"
        self.assertIn(hub, targets)
        self.assertIn("usr/lib/ladybird/bin/js", targets)
        self.assertEqual(root / "build/bin/Hub", targets[hub])
        self.assertNotIn("usr/bin/ladybird", targets)
