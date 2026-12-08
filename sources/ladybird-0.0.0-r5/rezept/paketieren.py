#!/usr/bin/env python3
"""Legt ladybird 0.0.0-r5 und ladybird-libs 0.0.0-r4 als <ausgabe>/<id>/{manifest.toml,files/} ab (unsigniert).

Nutzt die Regeln aus scripts/build-ladybird-test-repo.py (Programme, strip, Seiten, memory-mib), aber ohne dessen Testseiten:
zehos-start.html, die Datei, die das Frontend beim Start laedt, ist hier die echte Startseite (zehos-seiten/start.html).
"""
import argparse
import os
from pathlib import Path
import runpy
import shutil
import sys
import tempfile

DEPENDS = ["ladybird-libs>=0.0.0-r4", "icu-data>=78.3.0-r1", "fonts-dejavu>=2.37.0-r1", "musl>=1.2.6-r3", "libcxx>=15.2.0-r5",
           "libcurl>=8.23.0-r1", "openssl>=3.5.9-r2", "ca-certificates>=2026.10.20-r1", "libzehos>=1.1.0-r1"]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zehos", type=Path, required=True, help="ZehOS-Baum am Bau-Kopf (scripts/, pkgs/)")
    parser.add_argument("--bin", type=Path, required=True, help="Ordner mit den 13 ungestrippten Programmen")
    parser.add_argument("--source", type=Path, required=True, help="Ladybird-Quelle (LICENSE, Base/res)")
    parser.add_argument("--vcpkg-share", type=Path, required=True, help="vcpkg_installed/x64-linux/share (copyright je Port, pdfjs)")
    parser.add_argument("output", type=Path, help="Neuer Ordner")
    args = parser.parse_args()
    sys.path.insert(0, str(args.zehos / "scripts"))
    sys.dont_write_bytecode = True
    tool = runpy.run_path(str(args.zehos / "scripts/build-ladybird-test-repo.py"))
    app = tool["APP"]
    lagom = f"{app}/share/Lagom"
    args.output.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as scratch:
        temporary = Path(scratch)
        entry = f"{app}/bin/ladybird-zehos"
        programs = {f"{app}/bin/{name}": args.bin / name for name in (*tool["PROGRAMS"], "ladybird-zehos")}
        programs = tool["strip_programs"](programs, temporary / "stripped", None)
        tool["check_size_limit"](programs)
        spec = tool["manifest"](temporary, "ladybird", "0.0.0", "BSD-2-Clause", {
            "entry": entry, "capability": ["net", "files"], "memory-mib": tool["MEMORY_MIB"], "exec": list(programs),
            "depends": DEPENDS, "name": "Ladybird"}, {"usr/bin/ladybird": "../lib/ladybird/bin/ladybird-zehos"}, release=5)
        write(args.output / "ladybird", spec, {**programs, "usr/share/licenses/ladybird/LICENSE": args.source / "LICENSE"})

        files = tool["files_below"](args.source / "Base/res", lagom)
        files.update(tool["zehos_pages"](args.zehos / "pkgs/ladybird/zehos-seiten", temporary))
        files[f"{lagom}/ladybird/zehos-start.html"] = files[f"{lagom}/ladybird/about-pages/newtab.html"]
        pdfjs = f"{lagom}/ladybird/pdfjs"
        files[f"{pdfjs}/web/pdfjs-ladybird-transport.mjs"] = files.pop(f"{pdfjs}/pdfjs-ladybird-transport.mjs")
        for part in ("build", "web"):
            files.update(tool["files_below"](args.vcpkg_share / "pdfjs" / part, f"{pdfjs}/{part}"))
        licenses = {f"usr/share/licenses/ladybird-libs/{path.parent.name}/copyright": path
                    for path in sorted(args.vcpkg_share.glob("*/copyright"))}
        assert licenses, "keine copyright-Dateien"
        spec = tool["manifest"](temporary, "ladybird-libs", "0.0.0", "BSD-2-Clause", {}, release=4)
        write(args.output / "ladybird-libs", spec, {**files, **licenses})


def write(package: Path, spec: Path, files: dict[str, Path]) -> None:
    package.mkdir()
    shutil.copyfile(spec, package / "manifest.toml")
    for destination, source in sorted(files.items()):
        target = package / "files" / destination
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, target)
        os.chmod(target, 0o644)
    print(f"{package.name}: {len(files)} Dateien, {sum(f.stat().st_size for f in files.values())} Byte")


if __name__ == "__main__":
    main()
