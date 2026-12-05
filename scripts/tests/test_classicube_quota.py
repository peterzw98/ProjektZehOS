"""Prueft die Hostseite von test-classicube-desktop.py --quota: Groesse der Fuelldateien und die Belegung des
App-Speichers auf einer vvfat-Platte wie im Gasttest (FAT16-Leser plus mcopy)."""
import importlib.util
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("classicube_desktop", ROOT / "scripts/test-classicube-desktop.py")
desktop = importlib.util.module_from_spec(spec)
spec.loader.exec_module(desktop)
MiB = 1024 * 1024


class QuotaLimitTests(unittest.TestCase):
    def test_limits_match_app_save_store(self):
        # Die Grenzen sind im Skript abgeschrieben; aendert AppSaveStore sie, soll dieser Test scheitern statt die Gastprobe.
        source = (ROOT / "ProjektZeh/Storage/AppSave/AppSaveStore.cs").read_text(encoding="utf-8")
        self.assertIn("TotalBytes = 64L * 1024 * 1024", source)
        self.assertIn("FileBytes = 16 * 1024 * 1024", source)
        self.assertIn("DirectoryBytes = 32 * 1024", source)
        self.assertEqual((desktop.QUOTA_BYTES, desktop.QUOTA_FILE_BYTES, desktop.QUOTA_DIRECTORY_BYTES),
                         (64 * MiB, 16 * MiB, 32 * 1024))


class QuotaFillerTests(unittest.TestCase):
    def test_fillers_leave_rest_and_respect_file_limit(self):
        for used in (0, 1, 40 * 1024, 16 * MiB, 64 * MiB - desktop.QUOTA_REST - 1):
            sizes = desktop.quota_fillers(used)
            self.assertEqual(used + sum(sizes), desktop.QUOTA_BYTES - desktop.QUOTA_REST, used)
            self.assertTrue(all(0 < size <= desktop.QUOTA_FILE_BYTES for size in sizes), sizes)

    def test_exact_multiple_has_no_empty_file(self):
        self.assertEqual(desktop.quota_fillers(desktop.QUOTA_BYTES - 2 * desktop.QUOTA_FILE_BYTES, 0),
                         [desktop.QUOTA_FILE_BYTES] * 2)

    def test_full_quota_is_rejected(self):
        with self.assertRaises(ValueError):
            desktop.quota_fillers(desktop.QUOTA_BYTES - desktop.QUOTA_REST)


@unittest.skipUnless(shutil.which("qemu-img") and shutil.which("mcopy"), "qemu-img und mtools noetig")
class QuotaDiskTests(unittest.TestCase):
    def test_usage_and_injection_on_vvfat_disk(self):
        with tempfile.TemporaryDirectory() as temp:
            work = Path(temp)
            folder = work / "seed/.zehos-apps/classicube/a1b2c3"
            (folder / "maps").mkdir(parents=True)
            (folder / "texpacks").mkdir()
            (folder / "options.txt").write_bytes(b"viewdist=32\n")
            (folder / ".zehos-backup").write_bytes(b"x" * 5000)
            raw = work / "data.raw"
            subprocess.run(["qemu-img", "convert", "-f", "vvfat", "-O", "raw", f"fat:{work / 'seed'}", str(raw)],
                           check=True, stdout=subprocess.DEVNULL)
            free, _, read = desktop.fat16(raw)
            path = ".zehos-apps/classicube/a1b2c3"
            used, count = read.usage(path)
            # Zwei Ordner zu je 32 KiB plus options.txt; die .zehos-Sicherung zaehlt nicht.
            self.assertEqual((used, count), (2 * 32 * 1024 + 12, 3))
            sizes = desktop.quota_fillers(used)
            desktop.inject(raw, path, sizes, work)
            after, _, read = desktop.fat16(raw)
            self.assertEqual(read.usage(path), (desktop.QUOTA_BYTES - desktop.QUOTA_REST, 3 + len(sizes)))
            self.assertEqual(len(read(f"{path}/quota-0.bin")), desktop.QUOTA_FILE_BYTES)
            self.assertGreater(after, 64 * MiB)
            self.assertLess(after, free - sum(sizes) + 1)


if __name__ == "__main__":
    unittest.main()
