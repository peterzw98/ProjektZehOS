"""Prueft den Abbruch von aussen (Roadmap 12.4-I2-A) an den Hostaufrufen der WAMR-Bindung (benoetigt gcc, x86-64).

Die Pruefpunkte liegen vor und nach jedem Hostaufruf (begin_call/end_call in zehos_host_wamr.c); ein gesetzter Merker
beendet den Lauf mit der Ausnahme "aborted by host", zehos_wasm_run_aot meldet dann Status 9. Die Aufrufe kommen wie aus
AOT-Code ueber scripts/tests/wamr-call-host.c. Entfallen sind mit wasm3 (N5-K) die Pruefpunkte je Wasm-Aufruf und je
Schleifendurchlauf: AOT-Code ohne Hostaufruf beendet der Kernel ueber den Patch aot-loop-exit (Gastprobe AotLoop), den
Abbruch in der Startfunktion prueft test_wamr_abort_native.py.
"""
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import wamr_call  # noqa: E402

ROOT = wamr_call.ROOT
CONTINUE, TRAP, EXITED, ABORTED = 0, 1, 2, 3


@unittest.skipUnless(wamr_call.AVAILABLE, "gcc auf x86-64 Linux noetig")
class NativeAbortTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        work = ROOT / ".tools" / "wasm-abort-native"
        work.mkdir(parents=True, exist_ok=True)
        cls.temp = tempfile.TemporaryDirectory(dir=work, ignore_cleanup_errors=True)
        cls.lib = wamr_call.build_library(cls.temp.name, "WAMR_CALL_ABORT_HOST")

    @classmethod
    def tearDownClass(cls):
        cls.temp.cleanup()

    def setUp(self):
        self.lib.abort_test_reset(0)
        self.lib.poll_test_reset(-1)
        self.assertEqual(1, self.lib.wamr_test_begin(65536))

    def tearDown(self):
        self.lib.wamr_test_end()
        self.lib.wamr_test_set_abort(0)

    def call(self, module, name, *args):
        return wamr_call.call(self.lib, module, name, *args)

    def test_abort_after_host_call(self):
        # should_exit setzt den Merker beim dritten Aufruf, wie die Hauptschleife waehrend eines Hostaufrufs.
        self.lib.abort_test_reset(3)
        for _ in range(2):
            self.assertEqual(self.call("zehos_v1", "should_exit")[0], CONTINUE)
        status, _, message = self.call("zehos_v1", "should_exit")
        self.assertEqual(status, ABORTED, message)
        self.assertIn("aborted by host", message)
        self.assertEqual(self.lib.abort_test_calls(), 3)

    def test_abort_before_host_call_skips_host(self):
        # "Taube" App, die nie should_exit fragt: der naechste Hostaufruf endet vor dem Rueckruf.
        self.assertEqual(self.call("zehos_v1", "sleep_ms", 10)[0], CONTINUE)
        self.assertEqual(self.lib.poll_test_sleeps(), 1)
        self.lib.wamr_test_set_abort(1)
        status, _, message = self.call("zehos_v1", "sleep_ms", 10)
        self.assertEqual(status, ABORTED, message)
        self.assertEqual(self.lib.poll_test_sleeps(), 1, "Kernfunktion darf nach dem Merker nicht laufen")

    def test_abort_before_proc_exit_wins(self):
        self.lib.wamr_test_set_abort(1)
        self.assertEqual(self.call("wasi_snapshot_preview1", "proc_exit", 7)[0], ABORTED)
        self.lib.wamr_test_set_abort(0)
        self.assertEqual(self.lib.wamr_test_begin(65536), 1)
        self.assertEqual(self.call("wasi_snapshot_preview1", "proc_exit", 7)[0], EXITED)
        self.assertEqual(self.lib.wamr_test_exit_code(), 7)

    def test_flag_cleared_at_start(self):
        # Der Merker eines abgebrochenen Laufs trifft den naechsten nicht: wamr_test_begin loescht ihn wie zehos_wasm_run_aot.
        self.lib.abort_test_reset(1)
        self.assertEqual(self.call("zehos_v1", "should_exit")[0], ABORTED)
        self.lib.wamr_test_end()
        self.lib.abort_test_reset(0)
        self.assertEqual(self.lib.wamr_test_begin(65536), 1)
        self.assertEqual(self.call("zehos_v1", "should_exit"), (CONTINUE, 0, ""))

    def test_ordinary_trap_stays_trap(self):
        status, _, message = self.call("wasi_snapshot_preview1", "random_get", 65530, 16)
        self.assertEqual(status, TRAP, message)
        self.assertNotIn("aborted", message)


if __name__ == "__main__":
    unittest.main()
