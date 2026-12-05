import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import MagicMock, patch

spec = importlib.util.spec_from_file_location("linux_home", Path(__file__).resolve().parents[1] / "test-linux-home.py")
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)


class ShutdownTests(unittest.TestCase):
    def run_probe(self, text_error=None, tap_error=None, exit_code=0):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            program = root / "program"
            program.touch()
            tools = MagicMock()
            guest = tools.Guest.return_value
            vm = tools.start_qemu.return_value
            guest.qmp.text.side_effect = text_error
            guest.qmp.tap.side_effect = tap_error
            vm.wait.return_value = exit_code
            vm.returncode = exit_code
            vm.poll.return_value = exit_code

            def check_disk(image, raw, user):
                raw.touch()

            with (patch.object(home, "ROOT", root), patch.object(home, "PROGRAM", program),
                  patch.object(home, "load", return_value=tools), patch.object(home, "package"),
                  patch.object(home, "start"), patch.object(home, "mtools_check", side_effect=check_disk) as check,
                  patch.object(home.subprocess, "run"), patch.object(home.time, "sleep"),
                  patch.object(home.sys, "argv", ["test-linux-home.py", "--iso", "test.iso", "--key", "test.key"])):
                if text_error:
                    with self.assertRaises(ConnectionError):
                        home.main()
                    vm.wait.assert_not_called()
                    check.assert_not_called()
                    return
                result = home.main()
                self.assertEqual(result, 0 if exit_code == 0 else 1)
                self.assertEqual(check.call_count, 1 if exit_code == 0 else 0)

    def test_disconnect_while_typing_fails(self):
        self.run_probe(text_error=ConnectionResetError())

    def test_disconnect_after_enter_allows_clean_exit(self):
        self.run_probe(tap_error=ConnectionResetError())

    def test_abnormal_qemu_exit_fails(self):
        self.run_probe(tap_error=ConnectionResetError(), exit_code=1)


if __name__ == "__main__":
    unittest.main()
