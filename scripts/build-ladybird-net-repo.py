#!/usr/bin/env python3
"""N6-F: baut aus einem signierten Ladybird-Testrepo (N6-B/E1) ein neu signiertes Netz-Testrepo.

Gegenueber der Quelle aendern sich nur zwei Pakete: ca-certificates bekommt zusaetzlich die Test-CA, und ladybird-libs
liefert eine Startseite, die den Host-Testserver ansteuert (Menuestart ohne Argumente). Alle anderen Pakete werden
unveraendert (gleiche Dateien, gleiches Manifest) mit dem Testschluessel neu signiert. Nur fuer lokale Gastproben.
"""

import argparse
from pathlib import Path
import subprocess
import sys
import tempfile

import package2

ROOT = Path(__file__).resolve().parents[1]
START_PAGE = Path("usr/lib/ladybird/share/Lagom/ladybird/zehos-start.html")
BUNDLE = Path("etc/ssl/certs/ca-certificates.crt")


def toml_value(value) -> str:
    if isinstance(value, (list, tuple)):
        return "[" + ", ".join(toml_value(v) for v in value) + "]"
    if isinstance(value, int):
        return str(value)
    return '"' + str(value).replace("\\", "\\\\").replace('"', '\\"') + '"'


def spec_text(manifest) -> str:
    fields = {"id": manifest.id, "version": manifest.version, "release": manifest.release,
              "runtime": "linux-x64-v1", "license": manifest.license}
    for key, value in (("name", manifest.name), ("entry", manifest.entry), ("memory-mib", manifest.memory_mib),
                       ("min-kernel", manifest.min_kernel)):
        if value is not None:
            fields[key] = value
    for key, value in (("capability", manifest.capabilities), ("depends", manifest.depends),
                       ("provides", manifest.provides),
                       ("exec", [path for path, _, _, executable in manifest.files if executable])):
        if value:
            fields[key] = value
    text = "".join(f"{key} = {toml_value(value)}\n" for key, value in fields.items())
    if manifest.links:
        text += "\n[link]\n" + "".join(f"{toml_value(p)} = {toml_value(t)}\n" for p, t in manifest.links.items())
    return text


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True, help="Quell-Testrepo (N6-B/E1)")
    parser.add_argument("--key", type=Path, required=True, help="private.pem des Testschluessels")
    parser.add_argument("--ca", type=Path, required=True, help="Test-CA als PEM (wird dem Bundle angehaengt)")
    parser.add_argument("--start-page", type=Path, required=True, help="Ersatz fuer zehos-start.html")
    parser.add_argument("--repo", type=Path, required=True, help="neues Zielverzeichnis")
    args = parser.parse_args()
    if args.repo.exists():
        parser.error("--repo muss neu sein")
    args.repo.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".net-repo-", dir=args.repo.parent) as scratch:
        scratch = Path(scratch)
        repo = scratch / "repo"
        repo.mkdir()
        for package in sorted(p for p in args.source.iterdir() if p.is_dir()):
            (version,) = [v for v in package.iterdir() if v.is_dir()]
            manifest = package2.parse_manifest((version / "manifest").read_bytes())
            files = {path: version / "files" / path for path, _, _, _ in manifest.files}
            if manifest.id == "ca-certificates":
                bundle = scratch / "bundle.crt"
                bundle.write_bytes(files[BUNDLE.as_posix()].read_bytes().rstrip(b"\n") + b"\n"
                                   + args.ca.read_bytes())
                files[BUNDLE.as_posix()] = bundle
            elif manifest.id == "ladybird-libs":
                files[START_PAGE.as_posix()] = args.start_page
            spec = scratch / f"{manifest.id}.toml"
            spec.write_text(spec_text(manifest), encoding="utf-8")
            subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "package", "--key", str(args.key),
                            "--repo", str(repo), "--spec", str(spec),
                            *(f"{source}={dest}" for dest, source in sorted(files.items()))], check=True)
        subprocess.run([sys.executable, str(ROOT / "scripts/package2.py"), "catalog", "--key", str(args.key),
                        "--repo", str(repo), "--generation", "1"], check=True)
        package2.rename_no_replace(repo, args.repo)
    return 0


if __name__ == "__main__":
    sys.exit(main())
