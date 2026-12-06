"""Schalterkombinationen der ProjektZeh.csproj: ZehOSLinuxRun ohne Paketdienst ist ein Fehler (Review #862, Befund 25; seit N5-K Stufe 2 ZehOSPackages statt ZehOSWasm).

Ruft nur das Pruefziel auf (dotnet msbuild -t:...), ohne Kernelbau und ohne Netz; ohne dotnet wird uebersprungen.
"""
import shutil
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CSPROJ = ROOT / "ProjektZeh/ProjektZeh.csproj"


def msbuild(*arguments):
    return subprocess.run(["dotnet", "msbuild", str(CSPROJ), "-nodeReuse:false", *arguments], capture_output=True, text=True, cwd=ROOT)


def check(*props):
    return msbuild("-t:ZehOSCheckLinuxRunNeedsPackages", *props)


@unittest.skipUnless(shutil.which("dotnet"), "dotnet fehlt")
class LinuxRunNeedsPackages(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Das Projekt braucht das Cosmos.Sdk aus dem lokalen Feed (deploy/cosmos/feed). Wo es fehlt, etwa im Job der CI, der die
        # Python-Tests ohne Cosmos-Bau faehrt, scheitert schon die Auswertung mit MSB4236; das sagt nichts ueber die Schalter.
        # Nur dieser Fehler ueberspringt: Jede andere gescheiterte Auswertung soll die Tests rot machen, nicht still verschwinden.
        probe = msbuild("-getProperty:ZehOSPackages")
        if probe.returncode != 0 and "MSB4236" in probe.stdout + probe.stderr:
            raise unittest.SkipTest("ProjektZeh.csproj nicht auswertbar (Cosmos.Sdk fehlt)")

    def test_without_packages_fails(self):
        for extra in ("-p:ZehOSPackages=false", "-p:ZehOSRecovery=true", "-p:ZehOSInstaller=true"):
            r = check("-p:ZehOSLinuxRun=true", extra)
            self.assertNotEqual(r.returncode, 0, extra)
            self.assertIn("braucht ZehOSPackages=true", r.stdout + r.stderr, extra)

    def test_probe_implies_linux_run(self):
        self.assertNotEqual(check("-p:ZehOSLinuxRunProbe=true", "-p:ZehOSPackages=false").returncode, 0)

    def test_with_packages_passes(self):
        self.assertEqual(check("-p:ZehOSLinuxRun=true", "-p:ZehOSPackages=true").returncode, 0)
        self.assertEqual(check().returncode, 0)


if __name__ == "__main__":
    unittest.main()
