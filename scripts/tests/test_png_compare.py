"""Tests fuer scripts/png-compare.py (Bilder werden im Test erzeugt)."""
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

SKRIPT = Path(__file__).resolve().parents[1] / "png-compare.py"


def png(path: Path, pixel, breite, hoehe, farbtyp=2, kanaele=3, filter_=0):
    zeilen = b""
    for y in range(hoehe):
        zeilen += bytes([filter_]) + b"".join(bytes(pixel[y * breite + x]) for x in range(breite))

    def chunk(art, body):
        return struct.pack(">I", len(body)) + art + body + struct.pack(">I", zlib.crc32(art + body))

    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", breite, hoehe, 8, farbtyp, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(zeilen)) + chunk(b"IEND", b""))


def lauf(*args):
    r = subprocess.run([sys.executable, "-I", str(SKRIPT), *map(str, args)], capture_output=True, text=True)
    return r.returncode, r.stdout


class PngCompareTests(unittest.TestCase):
    def setUp(self):
        self.d = tempfile.TemporaryDirectory()
        self.p = Path(self.d.name)

    def tearDown(self):
        self.d.cleanup()

    def paar(self, a, b, **kw):
        png(self.p / "a.png", a, 2, 2, **kw)
        png(self.p / "b.png", b, 2, 2, **kw)
        return lauf(self.p / "a.png", self.p / "b.png")

    def test_identisch(self):
        px = [(1, 2, 3)] * 4
        code, out = self.paar(px, px)
        self.assertEqual(code, 0)
        self.assertIn("abweichende-pixel 0/4", out)

    def test_abweichung_eins_je_kanal_genuegt(self):
        a = [(10, 10, 10)] * 4
        b = [(11, 9, 10)] * 4
        code, out = self.paar(a, b)
        self.assertEqual(code, 0)
        self.assertIn("abweichende-pixel 0/4", out)

    def test_abweichung_zwei_scheitert_schon_bei_einem_pixel(self):
        a = [(10, 10, 10)] * 4
        b = list(a)
        b[3] = (10, 40, 10)
        code, out = self.paar(a, b)
        self.assertEqual(code, 1)
        self.assertIn("G=30", out)
        self.assertIn("abweichende-pixel 1/4", out)

    def test_zwei_pixel_scheitern(self):
        a = [(0, 0, 0)] * 4
        b = [(5, 0, 0), (0, 0, 7), (0, 0, 0), (0, 0, 0)]
        code, out = self.paar(a, b)
        self.assertEqual(code, 1)
        self.assertIn("R=5 G=0 B=7 abweichende-pixel 2/4", out)

    def test_max_pixel_erlaubt_ausreisser(self):
        a = [(10, 10, 10)] * 4
        b = list(a)
        b[3] = (10, 40, 10)
        png(self.p / "a.png", a, 2, 2)
        png(self.p / "b.png", b, 2, 2)
        code, _ = lauf(self.p / "a.png", self.p / "b.png", "--max-pixel", 1)
        self.assertEqual(code, 0)

    def test_toleranz(self):
        a = [(0, 0, 0)] * 4
        b = [(2, 0, 0)] * 4
        png(self.p / "a.png", a, 2, 2)
        png(self.p / "b.png", b, 2, 2)
        code, _ = lauf(self.p / "a.png", self.p / "b.png", "--toleranz", 2)
        self.assertEqual(code, 0)
        code, _ = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 1)

    def test_groesse_verschieden(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        png(self.p / "b.png", [(0, 0, 0)] * 2, 2, 1)
        code, out = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 1)
        self.assertIn("Groesse", out)

    def test_unlesbar(self):
        (self.p / "a.png").write_bytes(b"kein png")
        png(self.p / "b.png", [(0, 0, 0)] * 4, 2, 2)
        code, _ = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 2)

    def test_zeilenfilter_sub(self):
        # Filter 1 (Sub) ueber Rohdaten: gleiche Bilder, andere Kodierung, bleiben identisch.
        png(self.p / "a.png", [(5, 5, 5)] * 4, 2, 2)
        zeilen = b"".join(bytes([1, 5, 5, 5, 0, 0, 0]) for _ in range(2))

        def chunk(art, body):
            return struct.pack(">I", len(body)) + art + body + struct.pack(">I", zlib.crc32(art + body))

        (self.p / "b.png").write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 2, 2, 8, 2, 0, 0, 0))
                                       + chunk(b"IDAT", zlib.compress(zeilen)) + chunk(b"IEND", b""))
        code, out = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 0, out)
        self.assertIn("abweichende-pixel 0/4", out)

    def roh(self, name, roh_bytes, farbtyp=2, tiefe=8, interlace=0, breite=2, hoehe=2):
        def chunk(art, body):
            return struct.pack(">I", len(body)) + art + body + struct.pack(">I", zlib.crc32(art + body))

        (self.p / name).write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", breite, hoehe, tiefe, farbtyp, 0, 0, interlace))
                                    + chunk(b"IDAT", zlib.compress(roh_bytes)) + chunk(b"IEND", b""))

    def test_abgeschnittene_bilddaten_exit_2(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        self.roh("b.png", bytes([0, 1, 2, 3, 4, 5, 6]))  # nur eine Zeile statt zwei
        code, out = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 2, out)
        self.assertNotIn("Traceback", out)

    def test_zu_kurze_zeile_filter_sub_exit_2(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        self.roh("b.png", bytes([1, 1, 2]) + bytes([1, 1, 2]))
        code, _ = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 2)

    def test_abgeschnittener_zlib_strom_exit_2(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        daten = (self.p / "a.png").read_bytes()
        (self.p / "b.png").write_bytes(daten[:-20])
        code, _ = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 2)

    def test_interlace_exit_2(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        self.roh("b.png", bytes(14), interlace=1)
        self.assertEqual(lauf(self.p / "a.png", self.p / "b.png")[0], 2)

    def test_sechzehn_bit_exit_2(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        self.roh("b.png", bytes(26), tiefe=16)
        self.assertEqual(lauf(self.p / "a.png", self.p / "b.png")[0], 2)

    def test_palette_exit_2(self):
        png(self.p / "a.png", [(0, 0, 0)] * 4, 2, 2)
        self.roh("b.png", bytes(6), farbtyp=3)
        self.assertEqual(lauf(self.p / "a.png", self.p / "b.png")[0], 2)

    def test_rgba_alpha_ignoriert(self):
        png(self.p / "a.png", [(1, 2, 3, 255)] * 4, 2, 2, farbtyp=6)
        png(self.p / "b.png", [(1, 2, 3, 0)] * 4, 2, 2, farbtyp=6)
        self.assertEqual(lauf(self.p / "a.png", self.p / "b.png")[0], 0)

    def test_graustufen_gegen_farbe(self):
        png(self.p / "a.png", [(7,)] * 4, 2, 2, farbtyp=0)
        png(self.p / "b.png", [(7, 7, 7)] * 4, 2, 2)
        self.assertEqual(lauf(self.p / "a.png", self.p / "b.png")[0], 0)

    def test_graustufen_alpha(self):
        png(self.p / "a.png", [(7, 255)] * 4, 2, 2, farbtyp=4)
        png(self.p / "b.png", [(9, 0)] * 4, 2, 2, farbtyp=4)
        self.assertEqual(lauf(self.p / "a.png", self.p / "b.png")[0], 1)

    def test_filter_up_avg_paeth(self):
        # Bild 2x2 RGB, Zeile 0 Filter 0 (10,20,30,40,50,60); Zeile 1 mit Filter 2/3/4, jeweils erwartetes Ergebnis.
        z0 = bytes([0, 10, 20, 30, 40, 50, 60])
        erwartet = [(10, 20, 30), (40, 50, 60)]
        up = bytes([2, 1, 1, 1, 1, 1, 1])               # + Zeile darueber
        ziel_up = [(11, 21, 31), (41, 51, 61)]
        avg = bytes([3, 0, 0, 0, 0, 0, 0])              # Pixel0: (0+oben)/2=5,10,15
        ziel_avg = [(5, 10, 15), (22, 30, 37)]          # Pixel1: (links+oben)/2: (5+40)/2=22,(10+50)/2=30,(15+60)/2=37
        pae = bytes([4, 0, 0, 0, 0, 0, 0])              # Pixel0: Paeth(0,oben,0)=oben; Pixel1: Paeth(a,b,c) mit a=10,20,30
        ziel_pae = [(10, 20, 30), (40, 50, 60)]
        for filt, ziel in ((up, ziel_up), (avg, ziel_avg), (pae, ziel_pae)):
            self.roh("a.png", z0 + filt)
            png(self.p / "b.png", erwartet + ziel, 2, 2)
            # b hat in Zeile 0 dieselben Pixel; Zeile 1 Ziel (png() schreibt Filter 0)
            code, out = lauf(self.p / "a.png", self.p / "b.png", "--toleranz", 0)
            self.assertEqual(code, 0, out)

    def test_unbekannter_filtertyp(self):
        self.roh("a.png", bytes([0, 1, 2, 3, 4, 5, 6]) + bytes([5, 0, 0, 0, 0, 0, 0]))
        png(self.p / "b.png", [(1, 2, 3), (4, 5, 6)] * 2, 2, 2)
        code, out = lauf(self.p / "a.png", self.p / "b.png")
        self.assertEqual(code, 2, out)


if __name__ == "__main__":
    unittest.main()
