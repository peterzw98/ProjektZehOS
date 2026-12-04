import importlib.util
from pathlib import Path
import runpy
import tempfile
import unittest


SCRIPTS = Path(__file__).resolve().parents[1]
SCRIPT = SCRIPTS / "test-ladybird-window-guest.py"

WHITE = (255, 255, 255)
DESKTOP = (40, 44, 52)
TITLE = (24, 48, 96)
TEXT = (27, 31, 36)


class Screen:
    """Bildschirmfoto im Speicher mit derselben Schnittstelle wie Picture (at, row, width, height)."""

    def __init__(self, width: int, height: int):
        self.width, self.height = width, height
        self.pixels = [[DESKTOP] * width for _ in range(height)]

    def fill(self, x: int, y: int, width: int, height: int, colour) -> None:
        for row in range(y, y + height):
            self.pixels[row][x:x + width] = [colour] * width

    def at(self, x: int, y: int) -> tuple:
        return self.pixels[y][x]

    def row(self, y: int, x0: int, x1: int) -> bytes:
        return b"".join(bytes(pixel) for pixel in self.pixels[y][x0:x1])


class LadybirdWindowGuestTests(unittest.TestCase):
    def setUp(self):
        spec = importlib.util.spec_from_file_location("ladybird_window_guest", SCRIPT)
        self.guest = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.guest)
        self.chrome = self.guest.Chrome("P1")

    def window(self, x: int, y: int, *, loading: bool = False, toolbar: bool = True) -> Screen:
        """Fenster im hellen Thema: Titel, Werkzeugleiste (weiß, oben ganz weiß), Seite mit weißer erster Zeile."""
        screen = Screen(1024, 700)
        width, height = self.guest.FRAME_SIZE
        screen.fill(x - 1, y - 24, width + 2, height + 25, TITLE)
        screen.fill(x, y, width, height, WHITE)
        if toolbar:
            screen.fill(x + 8, y + 6, 32, 32, (228, 232, 237))
            screen.fill(x, y + 43, width, 1, self.guest.LINE)
            if loading:
                screen.fill(x, y + 42, width, 2, self.guest.ACCENT)
        screen.fill(x + 8, y + 60, 300, 12, TEXT)
        return screen

    def test_page_origin_lies_below_the_toolbar(self):
        self.assertEqual(self.guest.content_origin(self.window(100, 100), b"\xff\xff\xff", self.chrome), (100, 144))

    def test_loading_bar_still_marks_the_toolbar(self):
        screen = self.window(100, 100, loading=True)
        self.assertEqual(self.guest.content_origin(screen, b"\xff\xff\xff", self.chrome), (100, 144))

    def test_white_window_without_toolbar_is_no_page(self):
        screen = self.window(100, 100, toolbar=False)
        self.assertIsNone(self.guest.content_origin(screen, b"\xff\xff\xff", self.chrome))

    def test_raster_follows_plan(self):
        self.assertEqual(self.chrome.page_size(), (798, 475))
        self.assertEqual(self.chrome.window((100, 144)), (100, 100))
        self.assertEqual(self.chrome.page_size(self.guest.GROWN_SIZE), (958, 571))
        p2 = self.guest.Chrome("P2")
        self.assertEqual((p2.toolbar, p2.page, p2.page_size()), (40, 84, (798, 435)))
        self.assertEqual(self.guest.Chrome("P3").page_size(), (798, 403))

    def test_bar_image_and_reference_crop(self):
        png = runpy.run_path(str(SCRIPTS / "png-compare.py"))
        with tempfile.TemporaryDirectory() as temporary:
            scratch = Path(temporary)
            bar = self.guest.bar_image(self.window(100, 100), (100, 144), self.chrome, scratch / "leiste.png")
            width, height, rows, bpp, _ = png["dekodiere"](bar)
            self.assertEqual((width, height), (798, 44))
            self.assertEqual(tuple(rows[43][:3]), self.guest.LINE)
            self.assertEqual(png["vergleiche"](bar, bar)[3], 0)

            tall = scratch / "linux.png"
            self.guest.save_rgb_png(tall, (bytes([y % 256, 0, 0]) * 798 for y in range(600)), (798, 600))
            page = self.guest.visible_reference(tall, scratch, png["dekodiere"], self.chrome.page_size())
            width, height, rows, _, _ = png["dekodiere"](page)
            self.assertEqual((width, height, rows[474][0]), (798, 475, 474 % 256))

    def test_pages_cover_the_k5_set(self):
        self.assertEqual(self.guest.PAGES, ("static", "css", "js", "img"))
        builder = (SCRIPTS / "build-ladybird-test-repo.py").read_text(encoding="utf-8")
        pages = SCRIPTS.parent / "experiments/Ladybird.Probe/pages"
        for page in self.guest.PAGES:
            name = self.guest.PAGE_URL.format(page).rsplit("/", 1)[1]
            self.assertTrue((pages / name).is_file(), name)
            if page != "static":
                self.assertIn(f'"{name}"', builder)
        self.assertIn('"probe.png"', builder)
        self.assertIn('"LICENSE-DejaVu.txt"', builder)


    def test_serial_payload_skips_interleaved_lines(self):
        log = "LINUXRUN OUT 4142\nSMP: cpu 2 online\nLINUXRUN OUT 43SMP: x\nLINUXRUN OUT 414\r\nLINUXRUN OUT 4445\r\n"
        self.assertEqual(self.guest.serial_payload(log), b"ABDE")
        self.assertEqual(self.guest.frame_dimensions(""), [])


if __name__ == "__main__":
    unittest.main()
