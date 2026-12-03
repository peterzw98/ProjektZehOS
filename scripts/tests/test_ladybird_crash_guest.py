from pathlib import Path
import runpy
import tempfile
import unittest

from test_ladybird_window_guest import Screen, TITLE, WHITE


SCRIPTS = Path(__file__).resolve().parents[1]


class FakeGuest:
    def __init__(self, work: Path, screen):
        self.work, self.screen = work, screen

    def shot(self, name):
        return self.screen


class LadybirdCrashGuestTests(unittest.TestCase):
    """K8 auf dem Torkopf: Die Crash-Probe muss Leiste P1 und die Seitengröße der Fensterprobe nutzen."""

    def setUp(self):
        self.crash = runpy.run_path(str(SCRIPTS / "test-ladybird-crash-guest.py"))
        self.window = runpy.run_path(str(SCRIPTS / "test-ladybird-window-guest.py"))
        self.window["chrome"] = self.window["Chrome"]("P1")
        self.png = runpy.run_path(str(SCRIPTS / "png-compare.py"))

    def screen(self, x: int, y: int) -> Screen:
        screen = Screen(1024, 700)
        width, height = self.window["FRAME_SIZE"]
        screen.fill(x - 1, y - 24, width + 2, height + 25, TITLE)
        screen.fill(x, y, width, height, WHITE)
        screen.fill(x, y + 43, width, 1, self.window["LINE"])
        return screen

    def test_page_below_toolbar_and_page_sized_content(self):
        with tempfile.TemporaryDirectory() as temporary:
            work = Path(temporary)
            guest = FakeGuest(work, self.screen(100, 100))
            helpers = {"Picture": lambda picture: picture}
            frame, origin = self.crash["find_window"](guest, helpers, self.window, self.window["chrome"],
                                                      b"\xff\xff\xff", "fenster", 1)
            self.assertEqual(origin, (100, 144))
            self.assertEqual(self.window["chrome"].window(origin), (100, 100))
            content = self.crash["save_content"](guest, self.window, frame, origin, "inhalt")
            width, height, _, _, _ = self.png["dekodiere"](content)
            self.assertEqual((width, height), (798, 475))

    def test_old_viewport_reference_is_cropped_to_page(self):
        with tempfile.TemporaryDirectory() as temporary:
            work = Path(temporary)
            reference = work / "linux.png"
            self.window["save_rgb_png"](reference, (b"\xff\xff\xff" * 798 for _ in range(519)))
            cropped = self.window["visible_reference"](reference, work, self.png["dekodiere"],
                                                       self.window["chrome"].page_size())
            self.assertEqual(self.png["dekodiere"](cropped)[:2], (798, 475))


if __name__ == "__main__":
    unittest.main()
