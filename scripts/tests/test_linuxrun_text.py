"""Prueft linuxrun_text aus test-classicube-native-guest.py: Hexstuecke einzeln, eine fremde Zeile mitten im Stueck
verwirft nicht das ganze Protokoll (N5-K, classicube smp4 KVM)."""
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("classicube_guest", ROOT / "scripts/test-classicube-native-guest.py")
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)


class LinuxRunTextTests(unittest.TestCase):
    def test_pieces_join(self):
        line = b"ZEHOS_MEM peak VmRSS=123 kB VmSize=456 kB\n"
        serial = "".join(f"LINUXRUN OUT {line[i:i + 16].hex().upper()}\n" for i in range(0, len(line), 16))
        self.assertEqual(guest.linuxrun_text(serial), line.decode())

    def test_interleaved_piece_keeps_rest(self):
        serial = ("LINUXRUN OUT 41424[net] socket 3\n"   # fremde Zeile nach 2,5 Bytes Hex: "4142" bleibt, "3" faellt weg
                  "LINUXRUN OUT 4" "[net] x\n"
                  "LINUXRUN OUT 0A5A\n")
        self.assertEqual(guest.linuxrun_text(serial), "AB\nZ")


if __name__ == "__main__":
    unittest.main()
