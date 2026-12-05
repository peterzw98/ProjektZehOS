import importlib.util
from pathlib import Path
import subprocess
import unittest
from unittest.mock import MagicMock

spec = importlib.util.spec_from_file_location("linux_home", Path(__file__).resolve().parents[1] / "test-linux-home.py")
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)


class ShutdownTests(unittest.TestCase):
    def setUp(self):
        self.guest = MagicMock()
        self.vm = MagicMock()
        self.vm.wait.return_value = 0

    def test_disconnect_while_typing_fails(self):
        self.guest.qmp.text.side_effect = ConnectionResetError()
        with self.assertRaises(ConnectionError):
            home.shutdown(self.guest, self.vm)
        self.vm.wait.assert_not_called()

    def test_disconnect_after_enter_allows_clean_exit(self):
        self.guest.qmp.tap.side_effect = ConnectionResetError()
        home.shutdown(self.guest, self.vm)
        self.vm.wait.assert_called_once_with(120)

    def test_abnormal_qemu_exit_fails(self):
        self.vm.wait.return_value = self.vm.returncode = 1
        with self.assertRaisesRegex(RuntimeError, "Exitcode 1"):
            home.shutdown(self.guest, self.vm)

    def test_timeout_fails(self):
        self.vm.wait.side_effect = subprocess.TimeoutExpired("qemu", 120)
        with self.assertRaisesRegex(RuntimeError, "schaltet nicht aus"):
            home.shutdown(self.guest, self.vm)


if __name__ == "__main__":
    unittest.main()
