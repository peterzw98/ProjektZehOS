import importlib.util
from pathlib import Path
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / 'test-linux-run.py'
spec = importlib.util.spec_from_file_location('test_linux_run', SCRIPT)
run = importlib.util.module_from_spec(spec)
spec.loader.exec_module(run)


class DecodeSerialTests(unittest.TestCase):
    def test_roh_latin1_wird_zu_umlaut(self):
        # Beleg aus dem Seriallog: 'ausf\xfchrbar' (0xFC allein, kein gueltiges UTF-8)
        self.assertEqual(run.decode_serial(b'nicht ausf\xfchrbar'), 'nicht ausführbar')

    def test_utf8_wird_zu_umlaut(self):
        self.assertEqual(run.decode_serial('nicht ausführbar'.encode('utf-8')), 'nicht ausführbar')

    def test_ascii(self):
        self.assertEqual(run.decode_serial(b'abc'), 'abc')


class CanaryEvaluateTests(unittest.TestCase):
    """Review F1 P3: Ohne Waechterzeile oder mit ungesichertem Thread ist der Lauf rot."""

    WANTED = {'p': (['x'], 'exit 0')}

    def problems(self, canary):
        got = {'out': ['x'], 'status': 'exit 0', 'detail': ''}
        if canary is not None:
            got['canary'] = canary
        return run.evaluate({'p': got}, True, self.WANTED)

    def test_gesichert_gruen(self):
        self.assertEqual(self.problems((2, 0)), [])

    def test_zeile_fehlt_rot(self):
        self.assertEqual(self.problems(None), ['p: canary-Zeile fehlt'])

    def test_armed_null_rot(self):
        self.assertEqual(len(self.problems((0, 1))), 1)

    def test_failed_rot(self):
        self.assertEqual(len(self.problems((1, 1))), 1)

    def test_notrun_ohne_zeile_gruen(self):
        got = {'out': [], 'status': 'notrun', 'detail': ''}
        self.assertEqual(run.evaluate({'p': got}, True, {'p': (None, 'notrun')}), [])


if __name__ == '__main__':
    unittest.main()
