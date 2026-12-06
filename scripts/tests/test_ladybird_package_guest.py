import importlib.util
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import MagicMock, Mock, patch

SCRIPT = Path(__file__).resolve().parents[1] / "test-ladybird-package-guest.py"
spec = importlib.util.spec_from_file_location("ladybird_package_guest", SCRIPT)
package_guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package_guest)

COMMAND = "install --from /data/testrepo ladybird"
MAIN = ("ladybird",)
EXPECTED = package_guest.PACKAGES + ("libzehos",)
ALTE_AUSGABE = "PKG zuvor 1.0 installiert (nativ).\n"
TEILZEILE = (
    "PKG ladybird 0.0.0-r1 installiert (nativ, mit ca-certificates 2026.10.20-r1, fonts-dejavu 2.37.0-r1, "
    "icu-data 78.3.0-r1, ladybird-libs 0.0.0-r1, musl 1"
)
GANZE_ZEILE = (
    TEILZEILE + ".2.6-r3, openssl 3.5.9-r2, libcurl 8.23.0-r1, "
    "libcxx 15.2.0-r5, libzehos 1.0.0-r1).\n"
)


class PackageGuestTests(unittest.TestCase):
    def gast(self, *ausgaben):
        serial = Mock()
        serial.read_text.side_effect = [ALTE_AUSGABE + ausgabe for ausgabe in ausgaben]
        work = MagicMock()
        work.__truediv__.return_value = serial
        gast = SimpleNamespace(mark=lambda: len(ALTE_AUSGABE), pkg=Mock(), work=work)
        return gast, serial

    def test_wartet_nach_dem_praefix_auf_den_zeilenabschluss(self):
        gast, serial = self.gast(TEILZEILE, GANZE_ZEILE)
        with patch.object(package_guest.time, "sleep"):
            package_guest.check_packages(gast, COMMAND, MAIN, EXPECTED)
        gast.pkg.assert_called_once_with(COMMAND, "ladybird ")
        self.assertEqual(serial.read_text.call_count, 2)

    def test_vollstaendige_falsche_liste_wird_abgelehnt(self):
        gast, _ = self.gast(GANZE_ZEILE.replace("libzehos 1.0.0-r1", "anderes 1.0.0-r1"))
        with self.assertRaisesRegex(RuntimeError, "Unerwartete Pakete"):
            package_guest.check_packages(gast, COMMAND, MAIN, EXPECTED)

    def test_entfernt_ordinal_sortiert_ohne_abhaengigkeiten(self):
        gast, _ = self.gast("PKG ca-certificates, musl entfernt (nativ).\n")
        package_guest.check_packages(gast, "remove --unused", ("musl", "ca-certificates"), ("musl", "ca-certificates"), "entfernt")
        gast.pkg.assert_called_once_with("remove --unused", "ca-certificates, ")

    def test_installiert_ohne_abhaengigkeiten_ist_exakt(self):
        gast, _ = self.gast("PKG ladybird 0.0.0-r1 installiert (nativ).\n")
        with self.assertRaisesRegex(RuntimeError, "Unerwartete Pakete"):
            package_guest.check_packages(gast, COMMAND, MAIN, EXPECTED)

    def test_unvollstaendige_zeile_fuehrt_zum_timeout(self):
        gast, _ = self.gast(TEILZEILE)
        with patch.object(package_guest.time, "monotonic", side_effect=[0, 15]):
            with self.assertRaisesRegex(RuntimeError, "Keine vollständige Paketzeile"):
                package_guest.check_packages(gast, COMMAND, MAIN, EXPECTED)
