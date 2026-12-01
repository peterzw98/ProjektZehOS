#!/usr/bin/env python3
"""Setzt aus Bauausgaben von build-native-package.py ein Sysroot-Verzeichnis zusammen (N3-D). Nur lokal, signiert nichts."""

import argparse
import os
from pathlib import Path
import shutil
import sys

import package2


def assemble(output: Path, builds: list[Path]) -> None:
    if os.path.lexists(output):
        raise package2.PackageError('Ausgabe muss neu sein.')
    seen: dict[str, str] = {}
    plan = []
    for build in builds:
        spec = package2.load_spec(build / 'manifest.toml')
        files = build / 'files'
        entries = [(path.relative_to(files).as_posix(), path) for path in sorted(files.rglob('*')) if path.is_file()]
        links = list(spec.get('link', {}).items())
        # Wie die Aktivierung im Gast: kein Pfad in zwei Paketen (ohne Gross-/Kleinschreibung, FAT32).
        for target in [name for name, _ in entries] + [name for name, _ in links]:
            other = seen.setdefault(target.lower(), spec['id'])
            if other != spec['id']:
                raise package2.PackageError(f'{target} steht in {other} und {spec["id"]}.')
        plan.append((entries, links))
    output.mkdir(parents=True)
    for entries, links in plan:
        for name, source in entries:
            (output / name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, output / name)
        for name, target in links:
            # Linkziele sind relativ wie im Manifest; so bleibt das Sysroot verschiebbar.
            (output / name).parent.mkdir(parents=True, exist_ok=True)
            os.symlink(target, output / name)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('builds', nargs='+', type=Path, help='Bauausgaben mit files/ und manifest.toml')
    parser.add_argument('-o', '--output', type=Path, required=True)
    args = parser.parse_args()
    try:
        assemble(args.output, args.builds)
    except (package2.PackageError, OSError, ValueError) as error:
        print(f'Fehler: {error}', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
