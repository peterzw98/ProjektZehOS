"""#1029: Testserver und Mitschrift von test-ladybird-hostlast-guest.py (ohne QEMU)."""
import runpy
import time
import unittest
import urllib.request
from pathlib import Path


SCRIPT = Path(__file__).resolve().parents[1] / "test-ladybird-hostlast-guest.py"


class HostlastGuestTests(unittest.TestCase):
    def setUp(self):
        self.module = runpy.run_path(str(SCRIPT))

    def test_server_schreibt_pfade_mit_zeit(self):
        requests = self.module["Requests"]()
        server = self.module["serve"](requests)
        try:
            start = time.monotonic()
            port = server.server_address[1]
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/seiten/hostlast/probe-001.html", timeout=10) as reply:
                body = reply.read().decode()
            self.assertIn("/seiten/hostlast/probe-001.html", body)
            seen = requests.since(start)
            self.assertEqual([path for _, path in seen], ["/seiten/hostlast/probe-001.html"])
            self.assertEqual(requests.since(time.monotonic() + 1), [])
        finally:
            server.shutdown()
            server.server_close()

    def test_measure_braucht_platte(self):
        with self.assertRaises(SystemExit):
            import sys
            argv = sys.argv
            sys.argv = [str(SCRIPT), "measure", "--iso", "x.iso", "--work", "/nonexistent/i1029"]
            try:
                self.module["main"]()
            finally:
                sys.argv = argv


if __name__ == "__main__":
    unittest.main()
