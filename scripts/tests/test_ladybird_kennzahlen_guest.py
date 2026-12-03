import importlib.util
from pathlib import Path
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / 'test-ladybird-kennzahlen-guest.py'
spec = importlib.util.spec_from_file_location('ladybird_kennzahlen_guest', SCRIPT)
kg = importlib.util.module_from_spec(spec)
spec.loader.exec_module(kg)

# Format wie ProbePss in ProjektZeh/Runtime/CosmosLinuxRun.cs, mit Debugzeilen dazwischen wie im seriellen Protokoll.
AUSGABE = (
    "LBPROBE PSS pid=1 exe=/usr/lib/ladybird/bin/ladybird-zehos Rss=1000 Pss=800 Pss_Dirty=800 Pss_Anon=700 Pss_File=0 Pss_Shmem=100\n"
    "[linux-run] etwas anderes\n"
    "LBPROBE PSS pid=5 exe=/usr/lib/ladybird/bin/WebContent Rss=300 Pss=200 Pss_Dirty=200 Pss_Anon=150 Pss_File=0 Pss_Shmem=50\n"
    "LBPROBE PSS pid=6 exe=/usr/lib/ladybird/bin/WebContent Rss=30 Pss=20 Pss_Dirty=20 Pss_Anon=20 Pss_File=0 Pss_Shmem=0\n"
    "LBPROBE PSS END n=3 frei_mib=900 gesamt_mib=1900\n"
)


class KennzahlenGastTests(unittest.TestCase):
    def test_pss_summe_und_dienste(self):
        r = kg.parse_pss(AUSGABE)
        self.assertEqual((r["pss_kib"], r["rss_kib"], r["frei_mib"], r["gesamt_mib"]), (1020, 1330, 900, 1900))
        self.assertEqual(r["dienste_pss_kib"], {"ladybird-zehos": 800, "WebContent": 220})
        self.assertEqual(r["prozesse"][1]["Pss_Shmem"], 50)

    def test_unvollstaendig(self):
        with self.assertRaises(ValueError):
            kg.parse_pss(AUSGABE.replace("n=3", "n=4"))
        with self.assertRaises(ValueError):
            kg.parse_pss(AUSGABE.rsplit("LBPROBE PSS END", 1)[0])


if __name__ == '__main__':
    unittest.main()
