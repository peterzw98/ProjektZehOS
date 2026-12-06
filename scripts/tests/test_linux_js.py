"""Tests fuer die reinen Hilfsfunktionen von scripts/test-linux-js.py (Gastlauf selbst nicht)."""
import importlib.util
from pathlib import Path
import sys
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
SCRIPT = SCRIPTS / "test-linux-js.py"
spec = importlib.util.spec_from_file_location("test_linux_js", SCRIPT)
js = importlib.util.module_from_spec(spec)
spec.loader.exec_module(js)
sys.path.insert(0, str(SCRIPTS))
import guest_keys  # noqa: E402

spec_pkg = importlib.util.spec_from_file_location("ladybird_package_guest", SCRIPTS / "test-ladybird-package-guest.py")
lbpkg = importlib.util.module_from_spec(spec_pkg)
spec_pkg.loader.exec_module(lbpkg)


class ArgsTests(unittest.TestCase):
    def test_ohne_paket(self):
        self.assertEqual(js.parse_args(["a.iso", "lb", "w"]), (False, "kvm", Path("a.iso"), Path("lb"), Path("w"), "1", None))

    def test_mit_paket_vorn_und_hinten(self):
        for argv in (["--from-package", "a.iso", "r", "w", "4", "1G"], ["a.iso", "r", "w", "4", "1G", "--from-package"]):
            self.assertEqual(js.parse_args(argv), (True, "kvm", Path("a.iso"), Path("r"), Path("w"), "4", "1G"))

    def test_paket_speicher_wie_n6b(self):
        # Ohne Angabe bekommt der Paketweg den Speicher der N6-B-Probe, die lose Platte den Standard der VM.
        self.assertEqual(js.parse_args(["--from-package", "a.iso", "r", "w"])[6], "2048M")

    def test_accel(self):
        self.assertEqual(js.parse_args(["--accel", "tcg", "--from-package", "a.iso", "r", "w", "4"])[:2], (True, "tcg"))
        for argv in (["--accel", "hvf", "a", "b", "c"], ["a", "b", "c", "--accel"]):
            with self.assertRaises(SystemExit):
                js.parse_args(argv)

    def test_zu_wenige_argumente(self):
        with self.assertRaises(SystemExit):
            js.parse_args(["--from-package", "a.iso", "r"])

    def test_zu_viele_argumente(self):
        with self.assertRaises(SystemExit):
            js.parse_args(["a", "b", "c", "d", "e", "f"])

    def test_tcg_wartet_laenger(self):
        self.assertEqual(js.timeout_factor("kvm"), 1)
        self.assertGreater(js.timeout_factor("tcg"), 1)


class CommandTests(unittest.TestCase):
    def test_start_lose_platte(self):
        self.assertEqual(js.js_command(False, "-l -c 1+1"), "run bin/js -l -c 1+1")
        self.assertEqual(js.js_command(False, ""), "run bin/js")

    def test_start_aus_paket(self):
        self.assertEqual(js.js_command(True, "-l -c 1+1"), "run --pkg /usr/lib/ladybird/bin/js -l -c 1+1")
        self.assertEqual(js.js_command(True, ""), "run --pkg /usr/lib/ladybird/bin/js")

    def test_marke_passt_zum_befehl(self):
        # Die Marke ist der dritte Teil des Befehls (wie in test-package2-guest.py: command.split()[2]).
        self.assertEqual(js.begin_marker(True), "LINUXRUN BEGIN " + js.js_command(True, "").split()[2])
        self.assertEqual(js.begin_marker(False), "LINUXRUN BEGIN " + js.js_command(False, "").split()[1])

    def test_paketschritte(self):
        schritte = js.package_steps()
        self.assertEqual([s[0] for s in schritte], ["update --from /data/testrepo",
                                                    "install --from /data/testrepo ladybird",
                                                    "resolve /usr/lib/ladybird/bin/js"])
        self.assertEqual(schritte[0][1], "keine Wasm-Pakete auf dieser Quelle; nativer Katalog geladen (Generation 1, 10 Pakete).")
        self.assertEqual(schritte[2][1], "resolve usr/lib/ladybird/bin/js: ladybird ")

    def test_paketweg_passt_zu_n6b(self):
        # Pfad, Paket, Paketzahl und Repo-Ordner muessen zum N6-B-Paketsatz und seiner Gastprobe passen.
        self.assertEqual(js.PKG_PATH, lbpkg.JS)
        self.assertEqual(lbpkg.PACKAGE_PATHS[js.PKG_PATH], js.PKG_NAME)
        self.assertEqual(js.PKG_COUNT, len(lbpkg.PACKAGES) + 1)  # + libzehos
        self.assertEqual(js.PKG_NAME, lbpkg.PACKAGES[0])


class SortTests(unittest.TestCase):
    def test_erwartung(self):
        # Gegen js unter Linux geprueft (story/ladybird-bin, Ladybird 6fba5b78, bin/js -l -c SORT_LINE), siehe Bericht N6-C.
        self.assertEqual(js.SORT_EXPECTED, '"SORT n=10000 ok=true min=386084 mid=1083685531 max=2147271030"')

    def test_zeile_ist_tippbar(self):
        # Jedes Zeichen muss ohne AltGr auf dem deutschen Gastlayout liegen, sonst wirft Qmp.text mitten im Lauf.
        for character in js.SORT_LINE:
            guest_keys.key_for(character)

    def test_zeile_ist_eine_zeile(self):
        self.assertNotIn("\n", js.SORT_LINE)


if __name__ == "__main__":
    unittest.main()
