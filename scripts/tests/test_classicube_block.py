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
        # Der Zeiger steht nach dem Blick zum Boden bei x=592; die QMP-Tablet-Koordinaten enden am Bildrand (1920).
        x = 33 + 399 + 160
        for pixels in desktop.BLOCK_TURNS:
            x += pixels
            self.assertTrue(0 <= x < 1920, x)


if __name__ == "__main__":
    unittest.main()
