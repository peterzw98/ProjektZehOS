import hashlib
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest import mock

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('desktop_storage_guest', SCRIPTS / 'test-desktop-storage-guest.py')
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)

LINE = 'FRAMETIMES Anteile (ms, median/p95/max) app=- desktop=2.1/3.0/9.0 n=5 schleife={} n={}'


class ParseLoopTests(unittest.TestCase):
    def test_reads_median_p95_max_and_count(self):
        self.assertEqual(guest.parse_loop(LINE.format('10.1/12.0/90.5', 800)), (10.1, 12.0, 90.5, 800))

    def test_missing_loop_is_an_error(self):
        with self.assertRaises(ValueError):
            guest.parse_loop('FRAMETIMES Anteile (ms, median/p95/max) app=- schleife=-')


class LimitTests(unittest.TestCase):
    def problems(self, p95, maximum, count=800):
        return guest.loop_problems(LINE.format(f'10.0/{p95}/{maximum}', count))

    def test_limits_are_inclusive(self):
        self.assertEqual(self.problems('25.0', '150.0'), [])

    def test_p95_and_max_violations_are_named(self):
        self.assertEqual(len(self.problems('25.1', '150.0')), 1)
        self.assertEqual(len(self.problems('12.0', '150.1')), 1)
        self.assertEqual(len(self.problems('900.0', '12000.0')), 2)

    def test_too_few_rounds_fail(self):
        # Steht die Schleife (master, cp 12 s), gibt es kaum Runden; das darf nicht als "alles kurz" gelten.
        self.assertTrue(self.problems('1.0', '2.0', count=3))

    def test_missing_measurement_fails(self):
        self.assertTrue(guest.loop_problems('FRAMETIMES Anteile app=-'))


class SerialTests(unittest.TestCase):
    def test_last_line_after_mark_survives_split_prefix(self):
        serial = 'x FRAMETIMES alt\nFOO[1 ms] FRAMETIMES neu\nnoch\n'
        self.assertEqual(guest.last_frametimes(serial), 'FRAMETIMES neu')
        self.assertIsNone(guest.last_frametimes(serial, len(serial)))


class FakeQmp:
    """Datenplatte, deren Schreibzaehler je Abfrage der naechste Wert ist; der letzte bleibt stehen."""

    def __init__(self, *mebibytes):
        self.values, self.sent = [value * guest.MIB for value in mebibytes], []

    def command(self, name, arguments=None):
        value = self.values.pop(0) if len(self.values) > 1 else self.values[0]
        return {'return': [{'device': 'cd0', 'stats': {'wr_bytes': 0}}, {'device': 'appdisk', 'stats': {'wr_bytes': value}}]}

    def text(self, value):
        self.sent.append(value)

    def tap(self, *keys):
        self.sent.append('+'.join(keys))

    def line(self, value):
        self.sent += [value, 'ret']


class ListingTests(unittest.TestCase):
    def test_names_match_whole_in_both_columns(self):
        listing = 'D000     TXT         8 2026-12-07   6:41  d000.txt\nK1~1         67108864 1980-00-00   0:00  k1\nK3           1 2026-12-07\n'
        self.assertEqual([guest.listed(listing, name) for name in ('d000.txt', 'k1', 'k3', 'k2', 'k')], [True, True, True, False, False])


class EvidenceTests(unittest.TestCase):
    """Kein Schritt darf bestehen, wenn cp im entscheidenden Moment nicht lief."""

    def setUp(self):
        clock = iter(range(100000))
        fake = mock.Mock(monotonic=lambda: next(clock), sleep=lambda seconds: None)
        patcher = mock.patch.object(guest, 'time', fake)
        patcher.start()
        self.addCleanup(patcher.stop)

    def run_with(self, *mebibytes):
        run = object.__new__(guest.StorageRun)
        run.guest = mock.Mock(qmp=FakeQmp(*mebibytes))
        return run

    def test_copy_that_never_writes_fails(self):
        with self.assertRaisesRegex(AssertionError, 'laeuft nicht'):
            self.run_with(5).start_copy('kopie')

    def test_running_copy_returns_the_counter_before_it(self):
        self.assertEqual(self.run_with(5, 5, 7).start_copy('kopie'), 5 * guest.MIB)

    def test_line_is_not_sent_once_the_copy_may_have_ended(self):
        run = self.run_with(guest.BIG_MIB)
        with self.assertRaisesRegex(AssertionError, 'fertig'):
            run.line_while_copying('shutdown', 0)
        self.assertEqual(run.guest.qmp.sent, ['shutdown'])
        run = self.run_with(guest.BIG_MIB - 1)
        run.line_while_copying('shutdown', 0)
        self.assertEqual(run.guest.qmp.sent, ['shutdown', 'ret'])

    def test_copy_that_ran_to_the_end_was_not_cancelled(self):
        self.run_with(10, 20).require_stopped(0)
        with self.assertRaisesRegex(AssertionError, 'trotz Abbruch'):
            self.run_with(10, guest.BIG_MIB).require_stopped(0)


class CheckDiskTests(unittest.TestCase):
    DATA = b'inhalt'
    HOME = f'home/{guest.tools.TEST_USER}'

    def check(self, step, names=(), free=200, written=0, folder='', broken=()):
        """Platte mit diesen Dateien im Home; free und written in MiB."""
        files = {'gross': self.DATA, **{f'{self.HOME}/{name}': b'beleg\n' if name == 'beleg' else self.DATA for name in names}}
        files.update({name: b'kaputt' for name in broken})
        # So legt der Gast Namen ab: Kurzname vorn, Kleinschreibung als langer Name am Ende.
        listing = ''.join(f'{name.upper()[:6]}~1      67108864 1980-00-00   0:00  {name}\n' for name in names)
        listing += f'        2 files   {free * guest.MIB:>13,} bytes\n'.replace(',', ' ') + f'{free * guest.MIB:>28,} bytes free\n'.replace(',', ' ')
        with mock.patch.multiple(guest, fsck=lambda disk: None, disk_bytes=lambda disk, name: files.get(name),
                                 disk_files=lambda disk, name='': listing if name == self.HOME else folder):
            guest.check_disk(Path('platte'), step, hashlib.sha256(self.DATA).digest(), written * guest.MIB)

    def fails(self, message, *args, **kwargs):
        with self.assertRaisesRegex(AssertionError, message):
            self.check(*args, **kwargs)

    def test_source_and_copies_must_match(self):
        copies = [f'kopie{index}' for index in range(1, guest.MEASURED_COPIES + 1)]
        self.check(1, ['vorlauf', *copies])
        self.check(6, ['kopie'])
        self.fails('fehlt', 1, ['vorlauf', *copies[1:]])
        self.fails('kopie fehlt', 6)
        self.fails('gross fehlt', 8, broken=['gross'])

    def test_folder_must_really_have_been_open(self):
        self.check(2, folder='d000     txt         8 2026-12-07\nBELEG~1      <DIR>     1980-00-00   0:00  beleg\n')
        self.fails('nicht geladen', 2, folder='d000     txt         8 2026-12-07\n')

    def test_cancelled_target_and_temporary_files_fail(self):
        self.check(3, ['beleg'])
        self.check(7, ['zehos-desktop.conf'])  # Desktopeinstellungen des Kontos, keine Temporaerdatei
        for step in (3, 7, 8):
            self.fails('abgebrochenes Ziel', step, ['beleg', 'kopie'])
        for step, names in ((3, ['beleg']), (4, ['beleg', 'k1']), (8, [])):
            self.fails('abgebrochenes Ziel', step, names + ['.zehos-12ab.tmp'])

    def test_terminal_must_write_afterwards(self):
        self.fails('keine Datei mehr', 3)
        self.fails('keine Datei mehr', 4, ['k1'], free=10, written=200)

    def test_disk_must_really_have_been_full(self):
        names = ['beleg', *(f'k{index}' for index in range(1, 7))]
        self.check(4, names, free=56, written=6 * 64 + 56)
        self.fails('nie voll', 4, names, free=56, written=6 * 64 + 5)  # cp scheiterte, ohne den Rest zu beschreiben
        self.fails('nie voll', 4, names, free=64, written=900)
        self.fails('nie voll', 4, ['beleg'], free=10, written=900)


class SeedTests(unittest.TestCase):
    def test_seed_digest_matches_file(self):
        with tempfile.TemporaryDirectory() as tmp:
            with mock.patch.multiple(guest, BIG_MIB=1, MANY_FILES=3):
                digest = guest.seed(Path(tmp))
            self.assertEqual(digest, hashlib.sha256((Path(tmp) / 'gross').read_bytes()).digest())
            self.assertEqual(len(list((Path(tmp) / 'viele').iterdir())), 3)


if __name__ == '__main__':
    unittest.main()
