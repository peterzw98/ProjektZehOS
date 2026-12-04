#!/usr/bin/env python3
"""Setzt aus Bauausgaben von build-native-package.py ein Sysroot-Verzeichnis zusammen (N3-D). Nur lokal, signiert nichts."""

import argparse
import os
from pathlib import Path
import stat
import sys
import tempfile

import package2

# Obergrenze je Datei (1 GiB, Wert von package2.MAX_CONTENT). Die Summe je Paket prueft package2.Manifest mit MAX_CONTENT;
# das Sysroot aus mehreren Paketen darf insgesamt groesser sein.
MAX_FILE_SIZE = package2.MAX_CONTENT


def no_symlink(base: Path, *parts: str) -> Path:
    """Wie package2.refuse_symlinks, aber mit Meldungen fuer Bauausgaben des Sysroots statt fuer ein Repository."""
    path = base
    if os.path.islink(path):
        raise package2.PackageError(f'Sysroot-Bauausgabe ist ein symbolischer Link: {package2.quote(path)}')
    for part in parts:
        path = path / part
        if os.path.islink(path):
            raise package2.PackageError(f'Symbolischer Link in der Sysroot-Bauausgabe: {package2.quote(path)}')
    return path


def read_build(build: Path) -> tuple[dict, list[tuple[str, Path, str, bool]]]:
    """Liest eine Bauausgabe und prueft sie wie ein Paket: Pfade und Links nach package2.Manifest, nur regulaere Dateien."""
    # open_regular in load_spec lehnt eine verlinkte manifest.toml ab; files/ selbst darf auch kein Link sein.
    spec = package2.load_spec(no_symlink(build, 'manifest.toml'))
    files = no_symlink(build, 'files')
    try:
        files_mode = files.lstat().st_mode
    except FileNotFoundError:
        raise package2.PackageError(f'Bauausgabe ohne files/: {package2.quote(build)}') from None
    if not stat.S_ISDIR(files_mode):
        raise package2.PackageError(f'{package2.quote(files)} ist kein Verzeichnis.')
    executable = set(spec.get('exec', []))
    entries = []
    directories = [files]
    while directories:
        # lstat statt rglob/is_file: ein Symlink in files/ wuerde sonst verfolgt und fremde Dateien ins Sysroot holen.
        for item in sorted(directories.pop().iterdir()):
            mode = item.lstat().st_mode
            if stat.S_ISDIR(mode):
                directories.append(item)
            elif stat.S_ISREG(mode):
                entries.append((item.relative_to(files).as_posix(), item))
            else:
                raise package2.PackageError(f'Nur regulaere Dateien in files/ erlaubt: {package2.quote(item)}')
    hashed = []
    for name, source in entries:
        size, digest = package2.hash_file(source)
        if size > MAX_FILE_SIZE:
            raise package2.PackageError(f'Datei groesser als 1 GiB: {package2.quote(source)}')
        hashed.append((name, size, digest, name in executable))
    if executable - {name for name, _ in entries}:
        raise package2.PackageError(f'Eine exec-Datei fehlt in der Bauausgabe von {spec["id"]}.')
    # Manifest prueft jeden Datei- und Linkpfad (valid_path: relativ unter usr/, lib/, etc/, ohne . und ..) und die Linkziele.
    package2.Manifest(spec, hashed)
    return spec, [(name, source, digest, executable) for (name, source), (_, _, digest, executable) in zip(entries, hashed)]


def inside(path: Path, root: Path) -> bool:
    return path == root or path.is_relative_to(root)


def assemble(output: Path, builds: list[Path]) -> None:
    output = output.parent.resolve() / output.name
    if os.path.lexists(output):
        raise package2.PackageError('Ausgabe muss neu sein.')
    seen: dict[str, str] = {}
    plan = []
    all_files: list[str] = []
    all_links: dict[str, str] = {}
    for build in builds:
        spec, entries = read_build(build)
        links = dict(spec.get('link', {}))
        # Wie die Aktivierung im Gast: kein Pfad in zwei Paketen (ohne Gross-/Kleinschreibung, FAT32).
        for target in [name for name, _, _, _ in entries] + list(links):
            other = seen.setdefault(target.lower(), spec['id'])
            if other != spec['id']:
                raise package2.PackageError(f'{target} steht in {other} und {spec["id"]}.')
        all_files += [name for name, _, _, _ in entries]
        all_links.update(links)
        plan.append((entries, links))
    # Paketuebergreifend wie im Gast: keine Datei unter einem Link eines anderen Pakets, keine Linkkreise.
    package2.check_paths(all_files, all_links)

    output.parent.mkdir(parents=True, exist_ok=True)
    # Erst in einem Nachbarordner aufbauen und am Ende umbenennen: ein Fehler hinterlaesst kein halbes Sysroot.
    with tempfile.TemporaryDirectory(prefix='.sysroot-', dir=output.parent) as scratch:
        root = Path(scratch) / 'sysroot'
        root.mkdir()
        real_root = root.resolve()
        for entries, _ in plan:
            for name, source, digest, executable in entries:
                destination = root / name
                destination.parent.mkdir(parents=True, exist_ok=True)
                if not inside(destination.parent.resolve(), real_root):
                    raise package2.PackageError(f'Ziel liegt ausserhalb des Sysroots: {package2.quote(name)}')
                # copy_hashed oeffnet die Quelle ohne Symlink-Folgen und schreibt nur neu (xb); der Hash erkennt eine
                # zwischen Pruefung und Kopie getauschte Datei.
                # Budget je Datei; greift hier nur, wenn die Datei seit der Pruefung in read_build gewachsen ist.
                _, copied = package2.copy_hashed(source, destination, MAX_FILE_SIZE)
                if copied != digest:
                    raise package2.PackageError(f'Datei hat sich waehrend des Zusammensetzens geaendert: {package2.quote(source)}')
                # Das Sysroot liest nur der Benutzer, der es zusammensetzt und mit --user "$(id -u):$(id -g)" einbindet; daher
                # kein Lesezugriff fuer Gruppe und andere (CodeQL py/overly-permissive-file), Gruppe ebenfalls nicht.
                os.chmod(destination, 0o700 if executable else 0o600)
        for _, links in plan:
            for name, target in links.items():
                # Linkziele sind relativ wie im Manifest; so bleibt das Sysroot verschiebbar.
                link = root / name
                link.parent.mkdir(parents=True, exist_ok=True)
                if not inside(link.parent.resolve(), real_root):
                    raise package2.PackageError(f'Link liegt ausserhalb des Sysroots: {package2.quote(name)}')
                os.symlink(target, link)
        # Erst wenn alle Links stehen: jedes Ziel (auch ueber Ketten und Pakete hinweg) muss im Sysroot existieren.
        for name in all_links:
            try:
                resolved = (root / name).resolve(strict=True)
            except (OSError, RuntimeError):
                raise package2.PackageError(f'Linkziel fehlt im Sysroot: {package2.quote(name)} -> '
                                            f'{package2.quote(all_links[name])}') from None
            if not inside(resolved, real_root):
                raise package2.PackageError(f'Linkziel liegt ausserhalb des Sysroots: {package2.quote(name)}')
        package2.rename_no_replace(root, output)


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
