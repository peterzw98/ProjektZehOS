"""Schalterkombinationen der ProjektZeh.csproj: ZehOSLinuxRun ohne Wasm ist ein Fehler (Review #862, Befund 25); Vorgabe seit #932 an.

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
    return msbuild("-t:ZehOSCheckLinuxRunNeedsWasm", *props)


def linux_run(*props, prop="ZehOSLinuxRun"):
    r = msbuild(f"-getProperty:{prop}", *props)
    assert r.returncode == 0, r.stdout + r.stderr
    return r.stdout.strip()


@unittest.skipUnless(shutil.which("dotnet"), "dotnet fehlt")
class LinuxRunNeedsWasm(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Das Projekt braucht das Cosmos.Sdk aus dem lokalen Feed (deploy/cosmos/feed). Wo es fehlt, etwa im Job der CI, der die
        # Python-Tests ohne Cosmos-Bau faehrt, scheitert schon die Auswertung mit MSB4236; das sagt nichts ueber die Schalter.
        # Nur dieser Fehler ueberspringt: Jede andere gescheiterte Auswertung soll die Tests rot machen, nicht still verschwinden.
        probe = msbuild("-getProperty:ZehOSWasm")
        if probe.returncode != 0 and "MSB4236" in probe.stdout + probe.stderr:
            raise unittest.SkipTest("ProjektZeh.csproj nicht auswertbar (Cosmos.Sdk fehlt)")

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

    def test_default_on_and_off_with_wasm(self):
        # #932: Standardbau mit Linux-Lauf; ohne Wasm (Recovery, Sicherheits-Recovery, Installer, ZehOSWasm=false) aus, ohne Fehler.
        self.assertEqual(linux_run(), "true")
        self.assertEqual(linux_run("-p:ZehOSLinuxRun=false"), "false")
        for extra in ("-p:ZehOSWasm=false", "-p:ZehOSRecovery=true", "-p:ZehOSSecurityRecovery=true", "-p:ZehOSInstaller=true"):
            self.assertEqual(linux_run(extra), "false", extra)
            self.assertEqual(check(extra).returncode, 0, extra)

    def test_mirror_only_when_linux_run_explicit(self):
        # #932: LINUXRUN OUT nur in Pruefbauten (ZehOSLinuxRun=true oder Probe ausdruecklich), nicht im Standard-/Releasebau.
        mirror = lambda *p: linux_run(*p, prop="ZehOSLinuxRunMirror")
        self.assertEqual(mirror(), "")
        self.assertEqual(mirror("-p:ZehOSLinuxRun=true"), "true")
        self.assertEqual(mirror("-p:ZehOSLinuxRunProbe=true"), "true")
        self.assertEqual(mirror("-p:ZehOSLinuxRun=true", "-p:ZehOSLinuxRunMirror=false"), "false")
        self.assertNotIn("ZEHOS_LINUX_RUN_MIRROR", linux_run(prop="DefineConstants"))
        self.assertIn("ZEHOS_LINUX_RUN_MIRROR", linux_run("-p:ZehOSLinuxRun=true", prop="DefineConstants"))
        self.assertIn("ZEHOS_LINUX_RUN_MIRROR", linux_run("-p:ZehOSLinuxRunMirror=true", prop="DefineConstants"))


if __name__ == "__main__":
    unittest.main()
