"""Tests fuer die reinen Hilfsfunktionen von scripts/test-linux-js.py (Gastlauf selbst nicht)."""
import importlib.util
from pathlib import Path
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "test-linux-js.py"
spec = importlib.util.spec_from_file_location("test_linux_js", SCRIPT)
js = importlib.util.module_from_spec(spec)
spec.loader.exec_module(js)


class ArgsTests(unittest.TestCase):
    def test_ohne_paket(self):
        self.assertEqual(js.parse_args(["a.iso", "lb", "w"]), (False, Path("a.iso"), Path("lb"), Path("w"), "1", None))

    def test_mit_paket_vorn_und_hinten(self):
        for argv in (["--from-package", "a.iso", "r", "w", "4", "1G"], ["a.iso", "r", "w", "4", "1G", "--from-package"]):
            self.assertEqual(js.parse_args(argv), (True, Path("a.iso"), Path("r"), Path("w"), "4", "1G"))

    def test_zu_wenige_argumente(self):
        with self.assertRaises(SystemExit):
            js.parse_args(["--from-package", "a.iso", "r"])

    def test_zu_viele_argumente(self):
        with self.assertRaises(SystemExit):
            js.parse_args(["a", "b", "c", "d", "e", "f"])


class CommandTests(unittest.TestCase):
    def test_start_lose_platte(self):
        self.assertEqual(js.js_command(False, "-l -c 1+1"), "run bin/js -l -c 1+1")
        self.assertEqual(js.js_command(False, ""), "run bin/js")

    def test_start_aus_paket(self):
        self.assertEqual(js.js_command(True, "-l -c 1+1"), "run --pkg /usr/bin/js -l -c 1+1")
        self.assertEqual(js.js_command(True, ""), "run --pkg /usr/bin/js")

    def test_marke_passt_zum_befehl(self):
        # Die Marke ist der dritte Teil des Befehls (wie in test-package2-guest.py: command.split()[2]).
        self.assertEqual(js.begin_marker(True), "LINUXRUN BEGIN " + js.js_command(True, "").split()[2])
        self.assertEqual(js.begin_marker(False), "LINUXRUN BEGIN " + js.js_command(False, "").split()[1])

    def test_paketschritte(self):
        schritte = js.package_steps()
        self.assertEqual(schritte[0][0], "native update --from /data/repo")
        self.assertEqual(schritte[1][0], "native install --from /data/repo js")


if __name__ == "__main__":
    unittest.main()
