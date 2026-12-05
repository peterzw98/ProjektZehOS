"""Prueft die Wiederholung beim Blocksetzen in test-classicube-desktop.py: begrenzte Versuche, Blickwechsel nur
zwischen Versuchen und Erfolg nur bei geaenderter Ansicht."""
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("classicube_desktop", ROOT / "scripts/test-classicube-desktop.py")
desktop = importlib.util.module_from_spec(spec)
spec.loader.exec_module(desktop)


class PlaceBlockTests(unittest.TestCase):
    def run_with(self, results):
        calls, turns = [], []

        def place(attempt):
            calls.append(attempt)
            return results[attempt - 1]

        try:
            return desktop.place_block(place, turns.append), calls, turns
        except AssertionError as error:
            return error, calls, turns

    def test_first_attempt_needs_no_turn(self):
        self.assertEqual(self.run_with(["bild"]), (("bild", 1), [1], []))

    def test_later_attempt_turns_before_each_retry(self):
        result, calls, turns = self.run_with([None, None, "bild"])
        self.assertEqual(result, ("bild", 3))
        self.assertEqual(calls, [1, 2, 3])
        self.assertEqual(turns, list(desktop.BLOCK_TURNS))

    def test_unchanged_view_fails_after_bound(self):
        # Bleibt die Ansicht unveraendert (None), darf kein Versuch als Erfolg gelten und es gibt genau drei Versuche.
        result, calls, turns = self.run_with([None] * 10)
        self.assertIsInstance(result, AssertionError)
        self.assertIn("Rechtsklick setzt keinen Block", str(result))
        self.assertEqual(calls, [1, 2, 3])
        self.assertEqual(len(turns), 2)

    def test_turns_stay_on_screen(self):
        # Die QMP-Tablet-Koordinaten enden am Bildrand; dahinter fiele die Drehung kleiner aus.
        x = desktop.BLOCK_POINTER_X
        for pixels in desktop.BLOCK_TURNS:
            x += pixels
            self.assertTrue(0 <= x < desktop.SCREEN_WIDTH, x)


class SettledTests(unittest.TestCase):
    def run_with(self, pictures):
        frames = iter(pictures)
        taken = []

        def snap():
            taken.append(next(frames))
            return taken[-1]

        try:
            return desktop.settled(snap, lambda first, second: first != second, "nach dem Test"), taken
        except AssertionError as error:
            return error, taken

    def test_returns_first_picture_matching_its_predecessor(self):
        # Spaet ankommende Drehbilder (b, c) duerfen nicht das Vergleichsbild werden.
        self.assertEqual(self.run_with(["a", "b", "c", "c", "d"]), ("c", ["a", "b", "c", "c"]))

    def test_never_settling_view_fails_after_bound(self):
        # Standardgrenze: fuenf Vergleiche (sechs Bilder, rund 18 s bei 3 s Abstand), dann ein klarer Fehler.
        result, taken = self.run_with([str(i) for i in range(100)])
        self.assertIsInstance(result, AssertionError)
        self.assertIn("nach dem Test in 6 Bildern nicht zur Ruhe", str(result))
        self.assertEqual(len(taken), 6)


if __name__ == "__main__":
    unittest.main()
