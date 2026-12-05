"""Prueft, dass pkgs/netsurf dieselben Quellen, Patches und Seiten traegt wie die Wasm-Fassung und libzehos (ein Rezept sieht nur sich selbst)."""
from pathlib import Path
import tomllib
import unittest

ROOT = Path(__file__).resolve().parents[2]
RECIPE = ROOT / "pkgs/netsurf"
WASM = ROOT / "experiments/NetSurf.Wasi"
# Patches der Wasm-Fassung, die auch das native Paket braucht; die HTTP-Patches entfallen mit dem curl-Fetcher,
# netsurf-zehos-mixed-content.patch gibt es nativ in eigener Fassung (Sperre in fetch_start statt im HTTP-Fetcher);
# netsurf-zehos-https-warnung.patch bringt die Warnseiten des Wasm-HTTP-Fetchers in den curl-Fetcher (#836).
SHARED_PATCHES = ["libnsfb-zehos-surface", "netsurf-fbtk-text", "netsurf-js-toggle", "netsurf-pointer-cancel",
                  "netsurf-testament-reproducible", "netsurf-zehos-js-limits", "netsurf-zehos-js-navigation",
                  "netsurf-zehos-js-schemes", "netsurf-zehos-resize-redraw", "netsurf-zehos-secure-cookie",
                  "netsurf-zehos-stop-status"]


class NetsurfRecipeTests(unittest.TestCase):
    def test_copies_match_sources(self):
        pairs = [("zehos.h", ROOT / "pkgs/libzehos/zehos.h"), ("libzehos.c", ROOT / "pkgs/libzehos/libzehos.c"),
                 ("COPYING", ROOT / "pkgs/libzehos/COPYING"), ("MPL-2.0.txt", WASM / "licenses/MPL-2.0.txt")]
        pairs += [(f"{name}.html", WASM / "pages" / f"{name}.html") for name in ("index", "ziel", "formular", "lang")]
        pairs += [(f"patches/{name}.patch", WASM / "patches" / f"{name}.patch") for name in SHARED_PATCHES]
        pairs.append(("warned_targets.h", WASM / "frontend/warned_targets.h"))
        for name, original in pairs:
            # Zeilenenden ignorieren: die Quellen sind text=auto (Windows-Checkout CRLF), pkgs/** immer LF.
            self.assertEqual((RECIPE / name).read_bytes(), original.read_bytes().replace(b"\r\n", b"\n"), name)

    def test_patch_set_is_complete(self):
        names = sorted(path.stem for path in (RECIPE / "patches").glob("*.patch"))
        self.assertEqual(names, sorted(SHARED_PATCHES + ["netsurf-zehos-mixed-content", "netsurf-zehos-https-warnung"]))

    def test_local_list_and_sources(self):
        recipe = tomllib.loads((RECIPE / "package.toml").read_text())
        for name in recipe["local"]:
            self.assertTrue((RECIPE / name).is_file(), name)
        # Alle Dateien ausser dem Rezeptgeruest muessen im Rezept stehen, sonst sieht sie der Bau nicht.
        present = {path.name for path in RECIPE.iterdir() if path.is_file()} - {"package.toml", "manifest.toml", "build.sh", "README.md", "Containerfile"}
        self.assertEqual(present, set(recipe["local"]))
        netsurf = next(source for source in recipe["source"] if source["name"] == "netsurf-all-3.11.tar.gz")
        wasm = (WASM / "build.py").read_text()
        self.assertIn(netsurf["sha256"], wasm)
        libcurl = tomllib.loads((ROOT / "pkgs/libcurl/package.toml").read_text())
        for source in libcurl["source"]:
            self.assertIn(source, recipe["source"], source["name"])

    def test_manifest_licenses_and_dependencies(self):
        manifest = tomllib.loads((RECIPE / "manifest.toml").read_text())
        self.assertEqual(manifest["id"], "netsurf")
        self.assertEqual(manifest["capability"], ["net"])
        for dependency in ("libcurl", "ca-certificates", "musl"):
            self.assertTrue(any(entry.startswith(dependency + ">=") for entry in manifest["depends"]), dependency)
        self.assertIn("GPL-2.0-only", manifest["license"])
        # GPL-2.0-only und OpenSSL (Apache-2.0) vertragen sich nicht (#821): kein OpenSSL in Paket und Rezept.
        self.assertFalse(any(entry.startswith("openssl") for entry in manifest["depends"]))
        self.assertIn("NETSURF_USE_OPENSSL := NO", (RECIPE / "Makefile.config").read_text())
        self.assertNotIn("--with-openssl=", (RECIPE / "build.sh").read_text())
        self.assertFalse(any("openssl" in source["name"] for source in tomllib.loads((RECIPE / "package.toml").read_text())["source"]))
        # libzehos steht unter LGPL-2.1-or-later (mit GPL-2.0-only vertraeglich) und ist in das Programm eingebunden.
        self.assertEqual(tomllib.loads((ROOT / "pkgs/libzehos/manifest.toml").read_text())["license"], "LGPL-2.1-or-later")


if __name__ == "__main__":
    unittest.main()
