import importlib.util
from pathlib import Path
import tempfile
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('desktop_storage_guest', SCRIPTS / 'test-desktop-storage-guest.py')
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)

LINE = 'FRAMETIMES Anteile (ms, median/p95/max) app=- desktop=2.1/3.0/9.0 n=5 schleife={} n={}'


class ParseLoopTests(unittest.TestCase):
    def test_reads_median_p95_max_and_count(self):
        self.assertEqual(guest.parse_loop(LINE.format('10.1/12.0/90.5', 800)), (10.1, 12.0, 90.5, 800))

    def test_missing_loop_is_an_error(self):
        with self.assertRaises(ValueError):
            guest.parse_loop('FRAMETIMES Anteile (ms, median/p95/max) app=- schleife=-')


class LimitTests(unittest.TestCase):
    def problems(self, p95, maximum, count=800):
        return guest.loop_problems(LINE.format(f'10.0/{p95}/{maximum}', count))

    def test_limits_are_inclusive(self):
        self.assertEqual(self.problems('25.0', '150.0'), [])

    def test_p95_and_max_violations_are_named(self):
        self.assertEqual(len(self.problems('25.1', '150.0')), 1)
        self.assertEqual(len(self.problems('12.0', '150.1')), 1)
        self.assertEqual(len(self.problems('900.0', '12000.0')), 2)

    def test_too_few_rounds_fail(self):
        # Steht die Schleife (master, cp 12 s), gibt es kaum Runden; das darf nicht als "alles kurz" gelten.
        self.assertTrue(self.problems('1.0', '2.0', count=3))

    def test_missing_measurement_fails(self):
        self.assertTrue(guest.loop_problems('FRAMETIMES Anteile app=-'))


class SerialTests(unittest.TestCase):
    def test_last_line_after_mark_survives_split_prefix(self):
        serial = 'x FRAMETIMES alt\nFOO[1 ms] FRAMETIMES neu\nnoch\n'
        self.assertEqual(guest.last_frametimes(serial), 'FRAMETIMES neu')
        self.assertIsNone(guest.last_frametimes(serial, len(serial)))


class SeedTests(unittest.TestCase):
    def test_seed_digest_matches_file(self):
        import hashlib
        with tempfile.TemporaryDirectory() as tmp:
            guest.BIG_MIB, guest.MANY_FILES = 1, 3
            digest = guest.seed(Path(tmp))
            self.assertEqual(digest, hashlib.sha256((Path(tmp) / 'gross').read_bytes()).digest())
            self.assertEqual(len(list((Path(tmp) / 'viele').iterdir())), 3)


if __name__ == '__main__':
    unittest.main()
