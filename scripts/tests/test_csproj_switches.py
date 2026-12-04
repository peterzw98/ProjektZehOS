"""Schalterkombinationen der ProjektZeh.csproj: ZehOSLinuxRun ohne Wasm ist ein Fehler (Review #862, Befund 25).

Ruft nur das Pruefziel auf (dotnet msbuild -t:...), ohne Kernelbau und ohne Netz; ohne dotnet wird uebersprungen.
"""
import shutil
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CSPROJ = ROOT / "ProjektZeh/ProjektZeh.csproj"


def check(*props):
    done = subprocess.run(["dotnet", "msbuild", str(CSPROJ), "-nodeReuse:false", "-t:ZehOSCheckLinuxRunNeedsWasm", *props],
                          capture_output=True, text=True, cwd=ROOT)
    # Ohne den lokalen Cosmos-Feed (deploy/cosmos/feed, etwa im Lint-Job der CI) laesst sich das Projekt nicht auswerten:
    # MSB4236 meldet das fehlende SDK. Das ist kein Befund ueber die Schalter.
    if "MSB4236" in done.stdout + done.stderr:
        raise unittest.SkipTest("Cosmos.Sdk nicht aufloesbar (lokaler Feed fehlt)")
    return done


@unittest.skipUnless(shutil.which("dotnet"), "dotnet fehlt")
class LinuxRunNeedsWasm(unittest.TestCase):
    def test_without_wasm_fails(self):
        for extra in ("-p:ZehOSWasm=false", "-p:ZehOSRecovery=true", "-p:ZehOSInstaller=true"):
            r = check("-p:ZehOSLinuxRun=true", extra)
            self.assertNotEqual(r.returncode, 0, extra)
            self.assertIn("braucht ZehOSWasm=true", r.stdout + r.stderr, extra)

    def test_probe_implies_linux_run(self):
        self.assertNotEqual(check("-p:ZehOSLinuxRunProbe=true", "-p:ZehOSWasm=false").returncode, 0)

    def test_with_wasm_passes(self):
        self.assertEqual(check("-p:ZehOSLinuxRun=true", "-p:ZehOSWasm=true").returncode, 0)
        self.assertEqual(check().returncode, 0)


if __name__ == "__main__":
    unittest.main()
