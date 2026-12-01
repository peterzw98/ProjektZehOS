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

    def test_ein_pixel_genuegt(self):
        a = [(10, 10, 10)] * 4
        b = list(a)
        b[3] = (10, 40, 10)
        code, out = self.paar(a, b)
        self.assertEqual(code, 0)
        self.assertIn("G=30", out)
        self.assertIn("abweichende-pixel 1/4", out)

    def test_zwei_pixel_scheitern(self):
        a = [(0, 0, 0)] * 4
        b = [(5, 0, 0), (0, 0, 7), (0, 0, 0), (0, 0, 0)]
        code, out = self.paar(a, b)
        self.assertEqual(code, 1)
        self.assertIn("R=5 G=0 B=7 abweichende-pixel 2/4", out)

    def test_toleranz(self):
        a = [(0, 0, 0)] * 4
        b = [(2, 0, 0)] * 4
        png(self.p / "a.png", a, 2, 2)
        png(self.p / "b.png", b, 2, 2)
        code, _ = lauf(self.p / "a.png", self.p / "b.png", "--toleranz", 2)
        self.assertEqual(code, 0)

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


if __name__ == "__main__":
    unittest.main()
