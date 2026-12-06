"""#945: Auswertung der Tab-Probe (weißer Seitenbereich, Fehlermarken im seriellen Protokoll)."""
from pathlib import Path
import runpy
import unittest


SCRIPTS = Path(__file__).resolve().parents[1]


def screen(width: int, height: int, colour: bytes) -> list[bytearray]:
    return [bytearray(colour * width) for _ in range(height)]


class LadybirdTabsGuestTests(unittest.TestCase):
    def setUp(self):
        self.probe = runpy.run_path(str(SCRIPTS / "test-ladybird-tabs-guest.py"))

    def test_leerer_seitenbereich_ist_weiss(self):
        rows = screen(900, 700, b"\xff\xff\xff")
        rows[300][100:103] = b"\x00\x00\x00"  # Mauszeiger
        self.assertTrue(self.probe["page_is_white"](900, rows, 3))

    def test_seite_mit_inhalt_ist_nicht_weiss(self):
        rows = screen(900, 700, b"\xff\xff\xff")
        for y in range(250, 260):
            for x in range(100, 140):
                rows[y][x * 3:x * 3 + 3] = bytes((x, y % 256, 7))
        self.assertFalse(self.probe["page_is_white"](900, rows, 3))

    def test_einfarbig_grau_ist_nicht_weiss(self):
        self.assertFalse(self.probe["page_is_white"](900, screen(900, 700, b"\xee\xee\xee"), 3))

    def test_marken_aus_hexzeilen(self):
        crash = "\x1b[31;1mCRASH\x1b[0m: Received signal SIGABRT (6)\n".encode().hex().upper()
        log = ("[libSystemNative] Thread 452 refused: the thread registry is full\n"
               f"LINUXRUN OUT {crash}\nLINUXRUN OUT 41\nLINUXRUN OUT 4\n")
        text = self.probe["serial_text"](log)
        self.assertIn("Received signal SIGABRT", text)
        self.assertEqual({"thread_abgewiesen": 1, "absturz": 1}, self.probe["failures"](text))

    def test_ohne_fehler_keine_marken(self):
        self.assertEqual({"thread_abgewiesen": 0, "absturz": 0}, self.probe["failures"]("LINUXRUN BEGIN x\nLINUXRUN END exit 0\n"))


if __name__ == "__main__":
    unittest.main()
