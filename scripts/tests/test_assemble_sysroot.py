import importlib.util
import os
from pathlib import Path
import sys
import tempfile
import unittest


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
SPEC = importlib.util.spec_from_file_location('assemble_sysroot', Path(sys.path[0]) / 'assemble-sysroot.py')
assemble = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(assemble)
PackageError = assemble.package2.PackageError


def manifest(package_id: str, links: dict[str, str] | None = None, exec_: list[str] | None = None) -> str:
    text = (f'id = "{package_id}"\nversion = "1.0.0"\nrelease = 1\nruntime = "linux-x64-v1"\nlicense = "MIT"\n'
            f'exec = {exec_ or []!r}\n'.replace("'", '"'))
    if links:
        text += '[link]\n' + ''.join(f'"{name}" = "{target}"\n' for name, target in links.items())
    return text


class AssembleSysrootTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.output = self.root / 'out' / 'sysroot'

    def build(self, package_id: str, files: dict[str, bytes], links=None, exec_=None) -> Path:
        directory = self.root / package_id
        for name, data in files.items():
            (directory / 'files' / name).parent.mkdir(parents=True, exist_ok=True)
            (directory / 'files' / name).write_bytes(data)
        (directory / 'files').mkdir(parents=True, exist_ok=True)
        (directory / 'manifest.toml').write_text(manifest(package_id, links, exec_), encoding='utf-8')
        return directory

    def assert_rejected(self, builds, pattern):
        with self.assertRaisesRegex(PackageError, pattern):
            assemble.assemble(self.output, builds)
        self.assertFalse(os.path.lexists(self.output))
        self.assertEqual([p.name for p in self.output.parent.iterdir()] if self.output.parent.exists() else [], [])

    def test_valid_builds_with_cross_package_link_chain(self):
        musl = self.build('musl', {'lib/ld-musl-x86_64.so.1': b'ld'}, {'lib/libc.musl-x86_64.so.1': 'ld-musl-x86_64.so.1'},
                          ['lib/ld-musl-x86_64.so.1'])
        tool = self.build('tool', {'usr/bin/tool': b'tool'}, {'usr/bin/libc': '../../lib/libc.musl-x86_64.so.1'})
        assemble.assemble(self.output, [musl, tool])
        self.assertEqual((self.output / 'usr/bin/libc').read_bytes(), b'ld')
        self.assertEqual(os.readlink(self.output / 'lib/libc.musl-x86_64.so.1'), 'ld-musl-x86_64.so.1')
        self.assertEqual((self.output / 'lib/ld-musl-x86_64.so.1').stat().st_mode & 0o777, 0o755)
        self.assertEqual((self.output / 'usr/bin/tool').stat().st_mode & 0o777, 0o644)

    def test_link_paths_and_targets_outside_are_rejected(self):
        cases = {
            'name-up': ({'../x': 'usr/lib/a'}, 'Ungueltiger Linkpfad'),
            'name-absolute': ({'/etc/x': 'a'}, 'Ungueltiger Linkpfad'),
            'target-up': ({'usr/lib/x': '../../../x'}, 'Linkziel'),
            'target-absolute': ({'usr/lib/x': '/etc/x'}, 'Linkziel'),
        }
        for label, (links, pattern) in cases.items():
            with self.subTest(label):
                build = self.build(f'p{label.replace("-", "")}', {'usr/lib/a': b'a'}, links)
                self.assert_rejected([build], pattern)

    def test_symlink_in_files_is_rejected(self):
        outside = self.root / 'geheim'
        outside.write_bytes(b'nicht ins Sysroot')
        build = self.build('evil', {'usr/lib/a': b'a'})
        os.symlink(outside, build / 'files' / 'usr' / 'lib' / 'b')
        self.assert_rejected([build], 'regulaere Dateien')

    def test_symlinked_directory_in_files_is_rejected(self):
        build = self.build('evildir', {'usr/lib/a': b'a'})
        os.symlink('/etc', build / 'files' / 'etc')
        self.assert_rejected([build], 'regulaere Dateien')

    def test_invalid_file_path_is_rejected(self):
        build = self.build('badpath', {'opt/x': b'x'})
        self.assert_rejected([build], 'Ungueltiger Paketpfad')

    def test_missing_link_target_is_rejected(self):
        build = self.build('dangling', {'usr/lib/a': b'a'}, {'usr/lib/b': 'fehlt'})
        self.assert_rejected([build], 'Linkziel fehlt')

    def test_file_below_link_of_other_package_is_rejected(self):
        first = self.build('first', {'usr/lib/a': b'a'}, {'usr/share': 'lib'})
        second = self.build('second', {'usr/share/x': b'x'})
        self.assert_rejected([first, second], 'Ordner eines anderen')

    def test_same_path_in_two_packages_is_rejected(self):
        first = self.build('first', {'usr/lib/a': b'a'})
        second = self.build('second', {'usr/lib/A': b'a'})
        self.assert_rejected([first, second], 'steht in first und second')

    def test_existing_output_is_kept(self):
        self.output.mkdir(parents=True)
        build = self.build('ok', {'usr/lib/a': b'a'})
        with self.assertRaisesRegex(PackageError, 'neu'):
            assemble.assemble(self.output, [build])

    def test_missing_files_directory_is_package_error(self):
        build = self.build('ok', {})
        (build / 'files').rmdir()
        self.assert_rejected([build], 'Bauausgabe ohne files/')

    def test_symlinked_build_messages_name_sysroot(self):
        real = self.build('real', {'usr/lib/a': b'a'})
        linked = self.root / 'linked'
        linked.symlink_to(real)
        self.assert_rejected([linked], 'Sysroot-Bauausgabe ist ein symbolischer Link')
        other = self.build('other', {'usr/lib/b': b'b'})
        (other / 'manifest.toml').rename(self.root / 'other-manifest.toml')
        (other / 'manifest.toml').symlink_to(self.root / 'other-manifest.toml')
        self.assert_rejected([other], 'Symbolischer Link in der Sysroot-Bauausgabe')

    def test_file_limit_applies_per_file(self):
        build = self.build('big', {'usr/lib/small': b'abc', 'usr/lib/big': b'abcd'})
        original = assemble.MAX_FILE_SIZE
        assemble.MAX_FILE_SIZE = 3
        self.addCleanup(setattr, assemble, 'MAX_FILE_SIZE', original)
        self.assert_rejected([build], 'Datei groesser als 1 GiB: .*big')
        # Zwei Dateien unter der Grenze sind zusammen groesser als sie und trotzdem erlaubt.
        ok = self.build('ok', {'usr/lib/one': b'abc', 'usr/lib/two': b'abc'})
        assemble.assemble(self.output, [ok])
        self.assertEqual((self.output / 'usr/lib/two').read_bytes(), b'abc')


if __name__ == '__main__':
    unittest.main()
