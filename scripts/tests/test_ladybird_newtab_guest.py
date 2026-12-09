"""Einordnung und Testseite der #1039-Probe (test-ladybird-newtab-guest.py) ohne Gast."""
import importlib.util
from pathlib import Path
import tempfile
import types
import unittest
from contextlib import redirect_stdout
from io import StringIO


SCRIPT = Path(__file__).resolve().parents[1] / "test-ladybird-newtab-guest.py"


def load():
    spec = importlib.util.spec_from_file_location("ladybird_newtab_guest", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class NewTabProbeTests(unittest.TestCase):
    def setUp(self):
        self.probe = load()

    def test_einordnung_der_befundarten(self):
        classify = self.probe.classify
        entered = 100.0
        self.assertEqual("ok", classify({"gets": 1, "antwort": "vollstaendig", "geladen": 105.0}, 20, entered))
        # Spaete load-Meldung nach der Frist zaehlt nicht als ok; die Antwort war vollstaendig: Art c.
        self.assertEqual("c", classify({"gets": 1, "antwort": "vollstaendig", "geladen": 121.0}, 20, entered))
        self.assertEqual("b", classify({"gets": 0}, 20, entered))
        self.assertEqual("a", classify({"gets": 1, "antwort": "abgebrochen"}, 20, entered))
        # GET angekommen, Antwort noch nicht fertig geschrieben (kein Abbruch gemeldet): nicht "a".
        self.assertEqual("c", classify({"gets": 1}, 20, entered))

    def test_mitschrift_behaelt_ersten_wert_und_zaehlt_gets(self):
        log = self.probe.Log()
        log.update(7, gets=1, get=1.0)
        log.update(7, gets=1, get=2.0)
        log.update(7, antwort="vollstaendig")
        log.update(7, antwort="abgebrochen")
        self.assertEqual({"gets": 2, "get": 1.0, "antwort": "vollstaendig"}, log.get(7))
        self.assertEqual({"gets": 0}, log.get(8))

    def test_seite_hat_groesse_titel_und_load_meldung(self):
        body = self.probe.page(12, 64).decode()
        self.assertGreaterEqual(len(body), 64 * 1024)
        self.assertLess(len(body), 66 * 1024)
        self.assertIn("<title>Probe 12</title>", body)
        self.assertIn("fetch('/r/12?", body)

    def test_verzoegerung_fest_oder_reihum(self):
        fixed = types.SimpleNamespace(sweep=False, tab_delay=1.5)
        self.assertEqual(1.5, self.probe.tab_delay(fixed, 3))
        sweep = types.SimpleNamespace(sweep=True, tab_delay=1.5)
        delays = [round(self.probe.tab_delay(sweep, n), 2) for n in range(1, 12)]
        self.assertEqual([0.1, 0.3, 0.5, 0.7, 0.9, 1.1, 1.3, 1.5, 1.7, 1.9, 0.1], delays)

    def test_decode_gibt_ladybird_ausgabe_mit_position_aus(self):
        with tempfile.TemporaryDirectory() as temporary:
            work = Path(temporary)
            (work / "vm0").mkdir()
            line = "LINUXRUN OUT " + b"[History] reason=load\n".hex().upper()
            (work / "vm0" / "serial.log").write_text("[LAPIC] tick\n" + line + "\nLINUXRUN OUT ABC\n", encoding="utf-8")
            output = StringIO()
            with redirect_stdout(output):
                self.assertEqual(0, self.probe.decode(work))
        text = output.getvalue()
        self.assertIn("13: [History] reason=load", text)
        # Ungerade Hexlaenge (zerteilte Zeile) wird verworfen statt ValueError.
        self.assertNotIn("ABC", text)


if __name__ == "__main__":
    unittest.main()
