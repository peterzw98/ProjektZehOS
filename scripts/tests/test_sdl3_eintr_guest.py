"""Die SDL-EINTR-Gastprobe darf nur die vollstaendige Ereignisfolge annehmen."""
import importlib.util
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
spec = importlib.util.spec_from_file_location("eintr_guest", ROOT / "scripts/test-sdl3-eintr-guest.py")
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)


class EintrGuestTests(unittest.TestCase):
    def test_requires_signal_between_present_and_return(self):
        guest.check_output("\n".join(guest.MARKS))
        for output in ("\n".join(guest.MARKS[:-1]), "\n".join((guest.MARKS[0], guest.MARKS[2], guest.MARKS[1], guest.MARKS[3])),
                       "\n".join(guest.MARKS) + "\neintr signal-fehler",
                       "\n".join(guest.MARKS) + "\neintr fehler Fehlertext",
                       "\n".join(guest.MARKS) + "\neintr fenster-aktiv"):
            with self.subTest(output=output), self.assertRaises(RuntimeError):
                guest.check_output(output)


if __name__ == "__main__":
    unittest.main()
