import importlib.util
from pathlib import Path
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / 'ladybird-kennzahlen.py'
spec = importlib.util.spec_from_file_location('ladybird_kennzahlen', SCRIPT)
kz = importlib.util.module_from_spec(spec)
spec.loader.exec_module(kz)


class KennzahlenTests(unittest.TestCase):
    def test_pss_summe(self):
        self.assertEqual(kz.pss_summe_mib(["Rss: 9 kB\nPss:       2048 kB\n", "Pss: 1024 kB\n"]), 3.0)

    def test_fehlende_pss_zeile(self):
        with self.assertRaises(ValueError):
            kz.pss_kib("Rss: 4 kB\n")
        with self.assertRaises(ValueError):
            kz.pss_summe_mib([])

    def test_memory_mib_spitze_plus_halb(self):
        self.assertEqual(kz.memory_mib([200.0, 301.0, 250.0]), 452)
        with self.assertRaises(ValueError):
            kz.memory_mib([])

    def test_streuung(self):
        s = kz.streuung([1.0, 2.0, 3.0, 4.0])
        self.assertEqual((s["n"], s["min"], s["median"], s["max"], s["p95"]), (4, 1.0, 2.5, 4.0, 4.0))
        self.assertEqual(kz.streuung([5.0])["stabw"], 0.0)


if __name__ == '__main__':
    unittest.main()
