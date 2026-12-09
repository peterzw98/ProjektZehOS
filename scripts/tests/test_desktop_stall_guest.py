import importlib.util
from pathlib import Path
import unittest

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('desktop_stall_guest', SCRIPTS / 'test-desktop-stall-guest.py')
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)


class ParseDesktopTests(unittest.TestCase):
    def test_reads_median_p95_max_and_count_of_desktop(self):
        line = 'FRAMETIMES Anteile (ms, median/p95/max) app=- desktop=2.1/3.0/8665.4 n=812 anzeige=1.0/1.2/2.0 n=812'
        self.assertEqual((2.1, 3.0, 8665.4, 812), guest.parse_phase(line, 'desktop'))
        self.assertEqual((1.0, 1.2, 2.0, 812), guest.parse_phase(line, 'anzeige'))

    def test_missing_desktop_is_an_error(self):
        with self.assertRaises(ValueError):
            guest.parse_phase('FRAMETIMES Anteile (ms, median/p95/max) app=- desktop=- schleife=1.0/2.0/3.0 n=4', 'desktop')


if __name__ == '__main__':
    unittest.main()
