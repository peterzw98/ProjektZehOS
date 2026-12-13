import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest


PACKAGE_REPO = Path(__file__).resolve().parents[2] / 'deploy/package-repo'
UPDATER = PACKAGE_REPO / 'updater.sh'
INGEST = PACKAGE_REPO / 'ingest.sh'
PUBLISH = PACKAGE_REPO / 'publish.sh'
CERTS = PACKAGE_REPO / 'upload-certs.sh'
BIG = b'grosse Datei\n' * 10
MANIFEST = Path('app/1.0-r1/manifest')


@unittest.skipUnless(sys.platform.startswith('linux'), 'Paket-Updater läuft unter Linux')
class PackageRepoUpdaterTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.repo = Path(scratch.name) / 'source'
        self.repo.mkdir()
        self.root = Path(scratch.name) / 'served'
        self.current = self.root / 'current'
        self.git('init', '-q', '-b', 'packages')

    def git(self, *args):
        return subprocess.check_output(['git', '-C', str(self.repo), '-c', 'user.name=Test',
                                        '-c', 'user.email=test@example.invalid', *args], text=True).strip()

    def commit(self, **files):
        for name, content in files.items():
            (self.repo / name).write_text(content, encoding='utf-8')
        self.git('add', '.')
        self.git('commit', '-qm', 'Teststand')
        return self.git('rev-parse', 'HEAD')

    def update(self):
        return subprocess.run(['sh', str(UPDATER), '--once'], text=True, capture_output=True, timeout=15,
                              env={**os.environ, 'PACKAGES_ROOT': str(self.root),
                                   'PACKAGES_GIT_URL': self.repo.as_uri(), 'PACKAGES_BRANCH': 'packages'})

    def test_legacy_invalid_and_complete_v2(self):
        legacy = self.commit(catalog='Legacy')
        first = self.update()
        self.assertEqual(first.returncode, 0, first.stderr)
        self.assertEqual(self.current.readlink(), Path('releases') / legacy)

        for invalid in ({'catalog2': 'Katalog'}, {'catalog2.sig': ''}):
            with self.subTest(invalid=invalid):
                rejected = self.commit(**invalid)
                failure = self.update()
                self.assertNotEqual(failure.returncode, 0)
                self.assertIn('nichtleeres Dateipaar', failure.stderr)
                self.assertEqual(self.current.readlink(), Path('releases') / legacy)
                self.assertFalse((self.root / 'releases' / rejected).exists())
                self.assertFalse(list(self.root.glob('.publish.*')))

        complete = self.commit(**{'catalog2.sig': 'Signatur'})
        final = self.update()
        self.assertEqual(final.returncode, 0, final.stderr)
        self.assertEqual(self.current.readlink(), Path('releases') / complete)
        self.assertEqual((self.current / 'catalog2').read_text(), 'Katalog')
        self.assertEqual((self.current / 'catalog2.sig').read_text(), 'Signatur')
        self.assertEqual((self.root / 'releases' / legacy / 'catalog').read_text(), 'Legacy')

        orphan = self.root / '.publish.orphan'
        orphan.mkdir()
        (orphan / 'archive.tar').touch()
        self.git('rm', 'catalog2', 'catalog2.sig')
        downgrade = self.commit(catalog='Fallback')
        failure = self.update()
        self.assertNotEqual(failure.returncode, 0)
        self.assertIn('reinen v1-Stand', failure.stderr)
        self.assertEqual(self.current.readlink(), Path('releases') / complete)
        self.assertFalse((self.root / 'releases' / downgrade).exists())
        self.assertFalse(orphan.exists())


def sha(data):
    return hashlib.sha256(data).hexdigest()


@unittest.skipUnless(sys.platform.startswith('linux'), 'Paket-Updater läuft unter Linux')
class PackageRepoBlobTests(unittest.TestCase):
    """Große Dateien: fehlen sie im Branch, ergänzt der Updater sie aus blobs/<sha256> (Paket P1)."""

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.tmp = Path(scratch.name)
        self.repo = self.tmp / 'source'
        self.repo.mkdir()
        self.root = self.tmp / 'served'
        self.current = self.root / 'current'
        self.blobs = self.root / 'blobs'
        self.blobs.mkdir(parents=True)
        subprocess.check_call(['git', '-C', str(self.repo), 'init', '-q', '-b', 'packages'])

    def commit(self, files):
        for name, content in files.items():
            path = self.repo / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content if isinstance(content, bytes) else content.encode())
        subprocess.check_call(['git', '-C', str(self.repo), 'add', '.'])
        subprocess.check_call(['git', '-C', str(self.repo), '-c', 'user.name=T', '-c', 'user.email=t@e.invalid',
                               'commit', '-qm', 'Stand'])
        return subprocess.check_output(['git', '-C', str(self.repo), 'rev-parse', 'HEAD'], text=True).strip()

    def manifest(self, data=BIG, path='usr/bin/gross', kind='exec', size=None):
        return f'zehos-package 2\nid=app\n{kind}={sha(data)} {len(data) if size is None else size} {path}\nend\n'

    def blob(self, data=BIG):
        (self.blobs / sha(data)).write_bytes(data)

    def update(self):
        return subprocess.run(['sh', str(UPDATER), '--once'], text=True, capture_output=True, timeout=30,
                              env={**os.environ, 'PACKAGES_ROOT': str(self.root),
                                   'PACKAGES_GIT_URL': self.repo.as_uri(), 'PACKAGES_BRANCH': 'packages'})

    def test_missing_file_is_linked_from_blobs(self):
        self.blob()
        commit = self.commit({str(MANIFEST): self.manifest()})
        result = self.update()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.current.readlink(), Path('releases') / commit)
        self.assertEqual((self.current / 'app/1.0-r1/files/usr/bin/gross').read_bytes(), BIG)

    def test_missing_blob_keeps_previous_release(self):
        old = self.commit({'catalog': 'alt'})
        self.assertEqual(self.update().returncode, 0)
        new = self.commit({str(MANIFEST): self.manifest()})
        result = self.update()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Blob fehlt', result.stderr)
        self.assertEqual(self.current.readlink(), Path('releases') / old)
        self.assertEqual([p.name for p in (self.root / 'releases').iterdir()], [old])
        self.assertFalse((self.root / 'releases' / new).exists())
        self.assertFalse(list(self.root.glob('.publish.*')))

    def test_wrong_size_blob_is_refused(self):
        old = self.commit({'catalog': 'alt'})
        self.assertEqual(self.update().returncode, 0)
        self.blob()
        self.commit({str(MANIFEST): self.manifest(size=len(BIG) + 1)})
        result = self.update()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('statt', result.stderr)
        self.assertEqual(self.current.readlink(), Path('releases') / old)
        self.assertEqual([p.name for p in (self.root / 'releases').iterdir()], [old])

    def test_file_in_branch_wins(self):
        self.blob()
        self.commit({str(MANIFEST): self.manifest(), 'app/1.0-r1/files/usr/bin/gross': b'aus dem Branch'})
        self.assertEqual(self.update().returncode, 0)
        self.assertEqual((self.current / 'app/1.0-r1/files/usr/bin/gross').read_bytes(), b'aus dem Branch')

    def test_sources_blobs_list(self):
        data = b'Quellarchiv\n' * 5
        self.blob(data)
        self.commit({'sources/app-1.0-r1/BLOBS': f'{sha(data)} {len(data)} src/app.tar\n'})
        result = self.update()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.current / 'sources/app-1.0-r1/src/app.tar').read_bytes(), data)

    def test_manifest_path_cannot_leave_release(self):
        self.blob()
        for bad in ('../../../escape', '/abs', 'a/../../b'):
            with self.subTest(path=bad):
                self.commit({str(MANIFEST): self.manifest(path=bad)})
                result = self.update()
                self.assertNotEqual(result.returncode, 0)
                self.assertIn('Ungueltiger Pfad', result.stderr)
                self.assertFalse((self.root / 'escape').exists())
        self.assertFalse(self.current.exists())

    def test_existing_behaviour_unchanged(self):
        commit = self.commit({'catalog': 'x', 'app/1.0-r1/manifest': self.manifest(),
                              'app/1.0-r1/files/usr/bin/gross': BIG})
        self.assertEqual(self.update().returncode, 0)
        self.assertEqual(self.current.readlink(), Path('releases') / commit)
        self.assertEqual((self.current / 'app/1.0-r1/files/usr/bin/gross').read_bytes(), BIG)
        self.assertEqual(sorted(p.name for p in self.current.iterdir()), ['app', 'catalog'])


@unittest.skipUnless(sys.platform.startswith('linux'), 'Skripte laufen unter Linux')
class PackageRepoIngestTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.incoming = self.root / 'incoming'
        self.incoming.mkdir()

    def ingest(self, **env):
        return subprocess.run(['sh', str(INGEST), '--once'], text=True, capture_output=True, timeout=30,
                              env={**os.environ, 'PACKAGES_ROOT': str(self.root), 'INCOMING_DIR': str(self.incoming),
                                   'INGEST_MIN_AGE_SECONDS': '0', **env})

    def blobs(self):
        return sorted(p.name for p in (self.root / 'blobs').iterdir() if not p.name.startswith('.'))

    def test_ingest_moves_valid_blob(self):
        (self.incoming / sha(BIG)).write_bytes(BIG)
        result = self.ingest()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.root / 'blobs' / sha(BIG)).read_bytes(), BIG)
        self.assertEqual(list(self.incoming.iterdir()), [])
        self.assertEqual(list((self.root / 'blobs').glob('.ingest*')), [])

    def test_ingest_refuses_wrong_name_or_hash(self):
        (self.incoming / sha(b'anderer Inhalt')).write_bytes(BIG)
        (self.incoming / 'kein-hash').write_bytes(BIG)
        (self.incoming / sha(BIG).upper()).write_bytes(BIG)
        self.assertEqual(self.ingest().returncode, 0)
        self.assertEqual(self.blobs(), [])
        self.assertEqual(list(self.incoming.iterdir()), [])

    def test_ingest_refuses_oversize(self):
        (self.incoming / sha(BIG)).write_bytes(BIG)
        self.assertEqual(self.ingest(UPLOAD_MAX_BYTES=str(len(BIG) - 1)).returncode, 0)
        self.assertEqual(self.blobs(), [])
        self.assertEqual(list(self.incoming.iterdir()), [])

    def test_ingest_never_overwrites_blob(self):
        (self.root / 'blobs').mkdir()
        existing = self.root / 'blobs' / sha(BIG)
        existing.write_bytes(b'bestehend')
        os.utime(existing, (1_000_000, 1_000_000))
        (self.incoming / sha(BIG)).write_bytes(BIG)
        self.ingest()
        self.assertEqual(existing.read_bytes(), b'bestehend')
        self.assertEqual(existing.stat().st_mtime, 1_000_000)
        self.assertEqual(list(self.incoming.iterdir()), [])

    def test_ingest_cleans_stale_incoming(self):
        old, young = self.incoming / 'alt', self.incoming / sha(BIG)
        old.write_bytes(b'x')
        young.write_bytes(BIG)
        # Die jüngere Datei ist noch nicht "ruhig" genug und bleibt liegen.
        self.assertEqual(self.ingest(INGEST_MIN_AGE_SECONDS='3600').returncode, 0)
        self.assertTrue(old.exists())
        # Alter zählt nach ctime: Ein Zukunfts-mtime (nginx-dav übernimmt den Date-Header) schützt nicht vor dem Löschen.
        os.utime(old, (4_102_444_800, 4_102_444_800))
        time.sleep(1.2)
        self.assertEqual(self.ingest(INGEST_STALE_SECONDS='0', INGEST_MIN_AGE_SECONDS='3600').returncode, 0)
        self.assertFalse(old.exists())
        self.assertFalse(young.exists())
        self.assertEqual(self.blobs(), [])

    def test_ingest_accepts_future_mtime(self):
        (self.incoming / sha(BIG)).write_bytes(BIG)
        os.utime(self.incoming / sha(BIG), (4_102_444_800, 4_102_444_800))
        self.assertEqual(self.ingest().returncode, 0)
        self.assertEqual(self.blobs(), [sha(BIG)])


@unittest.skipUnless(sys.platform.startswith('linux') and shutil.which('openssl'), 'braucht Linux und openssl')
class PackageRepoUploadClientTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.tmp = Path(scratch.name)
        (self.tmp / 'pw').write_text('pw\n')
        self.env = {**os.environ, 'UPLOAD_CA_DIR': str(self.tmp / 'ca'), 'UPLOAD_CA_PASSFILE': str(self.tmp / 'pw'),
                    'UPLOAD_CLIENT_PASSFILE': str(self.tmp / 'pw')}

    def certs(self, *args):
        return subprocess.run(['sh', str(CERTS), *args], text=True, capture_output=True, timeout=60, env=self.env)

    def issue(self, name, *args):
        if not (self.tmp / 'ca/ca.crt').exists():
            self.assertEqual(self.certs('ca-init').returncode, 0)
        result = self.certs('issue', name, *args)
        self.assertEqual(result.returncode, 0, result.stderr)
        return Path(result.stdout.split(': ')[1].split(',')[0])

    def serial(self, crt):
        return subprocess.check_output(['openssl', 'x509', '-in', str(crt), '-noout', '-serial'], text=True).split('=')[1].strip()

    def test_certs_expire_and_limit_days(self):
        self.assertEqual(self.certs('ca-init').returncode, 0)
        refused = self.certs('issue', 'alice', '--days', '91')
        self.assertNotEqual(refused.returncode, 0)
        self.assertIn('1 bis 90', refused.stderr)
        crt = self.issue('alice', '--days', '90')
        self.assertEqual(subprocess.run(['openssl', 'x509', '-in', str(crt), '-noout', '-checkend', str(89 * 86400)],
                                        capture_output=True).returncode, 0)
        self.assertNotEqual(subprocess.run(['openssl', 'x509', '-in', str(crt), '-noout', '-checkend', str(91 * 86400)],
                                           capture_output=True).returncode, 0)
        self.assertEqual(self.certs('revoke', 'alice').returncode, 0)
        crl = subprocess.check_output(['openssl', 'crl', '-in', str(self.tmp / 'ca/ca.crl'), '-noout', '-text'], text=True)
        self.assertIn(self.serial(crt), crl)

    def test_certs_refuse_missing_dir_inside_git_repo(self):
        repo = self.tmp / 'repo'
        subprocess.run(['git', 'init', '-q', str(repo)], check=True)
        self.env['UPLOAD_CA_DIR'] = str(repo / 'neu' / 'ca')
        result = self.certs('ca-init')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('Git-Arbeitsverzeichnis', result.stderr)
        self.assertFalse((repo / 'neu').exists())

    def test_certs_list_shows_expiry(self):
        crt = self.issue('bob', '--days', '30')
        listing = self.certs('list').stdout
        self.assertIn('bob', listing)
        self.assertIn(self.serial(crt), listing)
        self.assertIn('Ablauf=', listing)
        self.assertRegex(listing, r'Restlaufzeit=(29|30)d')

    def publish(self, repo, *args):
        return subprocess.run(['sh', str(PUBLISH), str(repo), 'https://127.0.0.1:1', *args], text=True,
                              capture_output=True, timeout=60)

    def make_repo(self):
        repo = self.tmp / 'repo'
        (repo / 'app/1.0-r1/files/usr/bin').mkdir(parents=True)
        (repo / 'app/1.0-r1/manifest').write_text('klein')
        (repo / 'app/1.0-r1/files/usr/bin/gross').write_bytes(b'x' * 2000)
        (repo / 'app/1.0-r1/files/usr/bin/klein').write_bytes(b'x' * 10)
        (repo / 'sources/app-1.0-r1').mkdir(parents=True)
        (repo / 'sources/app-1.0-r1/app.tar').write_bytes(b'y' * 3000)
        (repo / 'app/1.0-r1/big-ausserhalb-files').write_bytes(b'z' * 5000)
        return repo

    def test_publish_dry_run_lists_files(self):
        repo = self.make_repo()
        result = self.publish(repo, '--dry-run', '--min-bytes', '1000')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(sorted(result.stdout.split()), ['app/1.0-r1/files/usr/bin/gross', 'sources/app-1.0-r1/app.tar'])
        self.assertFalse((repo / '.uploaded').exists())
        self.assertEqual(self.publish(repo, '--dry-run', '--min-bytes', '100000').stdout, '')
        self.assertNotEqual(self.publish(repo, '--dry-run').returncode, 2)
        http = subprocess.run(['sh', str(PUBLISH), str(repo), 'http://127.0.0.1:1', '--dry-run'], capture_output=True, text=True)
        self.assertEqual(http.returncode, 2)

    def test_publish_warns_before_expiry(self):
        repo = self.make_repo()
        crt = self.issue('carol', '--days', '10')
        warned = self.publish(repo, '--dry-run', '--min-bytes', '1000', '--cert', str(crt))
        self.assertEqual(warned.returncode, 0, warned.stderr)
        self.assertIn('weniger als 14 Tagen', warned.stderr)
        # Abgelaufen: mit dem CA-Ordner direkt ausgestellt; publish.sh bricht ab, bevor es verbindet.
        expired = self.tmp / 'expired.crt'
        key, csr = self.tmp / 'e.key', self.tmp / 'e.csr'
        subprocess.check_call(['openssl', 'genpkey', '-algorithm', 'EC', '-pkeyopt', 'ec_paramgen_curve:P-256', '-out', str(key)])
        subprocess.check_call(['openssl', 'req', '-new', '-key', str(key), '-subj', '/CN=old', '-out', str(csr)])
        subprocess.run(['openssl', 'ca', '-batch', '-config', str(self.tmp / 'ca/openssl.cnf'), '-extensions', 'v3_client',
                        '-startdate', '20200101000000Z', '-enddate', '20200102000000Z', '-notext', '-passin',
                        f'file:{self.tmp / "pw"}', '-in', str(csr), '-out', str(expired)],
                       env={**self.env, 'CA_DIR': str(self.tmp / 'ca')}, capture_output=True, check=True)
        result = self.publish(repo, '--cert', str(expired), '--key', str(key), '--cacert', str(self.tmp / 'ca/ca.crt'))
        self.assertEqual(result.returncode, 1)
        self.assertIn('abgelaufen', result.stderr)
        self.assertIn('Peter oder Lars', result.stderr)


if __name__ == '__main__':
    unittest.main()
