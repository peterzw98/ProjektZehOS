import contextlib
from datetime import datetime, timedelta, timezone
import importlib.util
import io
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().parents[1] / 'check-tls-roots-age.py'
spec = importlib.util.spec_from_file_location('check_tls_roots_age', SCRIPT)
checker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checker)

DATE = datetime(2026, 9, 25, 3, 12, 1, tzinfo=timezone.utc)


def bundle(date_text='Fri Sep 25 03:12:01 2026 GMT', newline='\n'):
    lines = ['##', '## Bundle of CA Root Certificates', '##',
             f'## Certificate data from Mozilla as of: {date_text}', '##', '']
    return newline.join(lines).encode('ascii')


class TlsRootsAgeTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.directory = Path(directory.name)
        self.path = self.directory / 'cacert.pem'
        self.path.write_bytes(bundle())
        # In der CI zeigt die Variable auf die echte Laufzusammenfassung; Testbefunde gehoeren dort nicht hin.
        environment = patch.dict(os.environ)
        environment.start()
        self.addCleanup(environment.stop)
        os.environ.pop('GITHUB_STEP_SUMMARY', None)

    def run_main(self, now, *extra):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = checker.main(['--bundle', str(self.path), '--now', now.isoformat(), *extra])
        return code, output.getvalue()

    def assert_finding(self, now, state, text):
        """Prueft Zustand, Annotationsstufe und Exitcode je --fail-on."""
        self.assertEqual(state, checker.check(self.path, now, checker.MAX_DAYS)[0])
        for mode, failed in (('never', False), ('invalid', state == 'invalid'), ('any', True)):
            with self.subTest(mode=mode):
                code, output = self.run_main(now, '--fail-on', mode)
                self.assertEqual(int(failed), code)
                self.assertTrue(output.startswith('::error ' if failed else '::warning '), output)
                self.assertIn('title=TLS-Wurzelbundle::', output)
                self.assertIn(text, output)

    def test_fresh_bundle_passes_without_annotation(self):
        code, output = self.run_main(DATE + timedelta(days=10), '--fail-on', 'any')
        self.assertEqual(0, code)
        self.assertNotIn('::', output)
        self.assertIn('10 Tage alt', output)

    def test_limit_counts_whole_days(self):
        self.assertEqual('ok', checker.check(self.path, DATE + timedelta(days=121, seconds=-1), 120)[0])
        self.assertEqual('old', checker.check(self.path, DATE + timedelta(days=121), 120)[0])

    def test_old_bundle_warns_and_fails_only_with_any(self):
        self.assert_finding(DATE + timedelta(days=121), 'old', '121 Tage alt')

    def test_default_mode_only_warns(self):
        code, output = self.run_main(DATE + timedelta(days=500))
        self.assertEqual(0, code)
        self.assertTrue(output.startswith('::warning file=cacert.pem,line=4,'), output)

    def test_max_days_is_adjustable(self):
        code, output = self.run_main(DATE + timedelta(days=10), '--max-days', '5', '--fail-on', 'any')
        self.assertEqual(1, code)
        self.assertIn('Grenze 5 Tage', output)

    def test_date_in_the_future(self):
        self.assert_finding(DATE - timedelta(seconds=1), 'invalid', 'in der Zukunft')
        self.assertEqual('ok', checker.check(self.path, DATE, 120)[0])

    def test_missing_date_line(self):
        for data in (b'', b'## Bundle of CA Root Certificates\n',
                     b'## Certificate data from Mozilla as of: Fri Sep 25 03:12:01 2026 GMT',
                     b'#' * 4096 + b'\n' + bundle()):
            with self.subTest(data=data[:60]):
                self.path.write_bytes(data)
                self.assert_finding(DATE, 'invalid', 'fehlt')

    def test_unreadable_date(self):
        for text in ('', 'gestern', 'Fri Sep 25 03:12:01 2026', 'Fri Sep 25 03:12:01 2026 CET',
                     'Fri Foo 25 03:12:01 2026 GMT', 'Fri SepOct 25 03:12:01 2026 GMT', 'Fri Sep xx 03:12:01 2026 GMT',
                     'Fri Sep -5 03:12:01 2026 GMT', 'Fri Feb 30 03:12:01 2026 GMT', 'Fri Sep 25 03:12 2026 GMT',
                     'Fri Sep 25 24:00:00 2026 GMT', '2026-09-25',
                     'Fri Sep 25 03:12:01 99999999999999999999 GMT'):
            with self.subTest(text=text):
                self.path.write_bytes(bundle(text))
                self.assert_finding(DATE + timedelta(days=1), 'invalid', 'unlesbar')

    def test_missing_file(self):
        self.path.unlink()
        self.assert_finding(DATE, 'invalid', 'nicht gelesen')

    def test_padded_day_and_crlf(self):
        self.path.write_bytes(bundle('Tue Jan  5 04:12:01 2027 GMT', '\r\n'))
        self.assertEqual((datetime(2027, 1, 5, 4, 12, 1, tzinfo=timezone.utc), 4),
                         checker.parse_bundle_date(self.path.read_bytes()))

    def test_now_without_zone_is_utc(self):
        self.assertEqual(DATE, checker.parse_now('2026-09-25T03:12:01'))

    def test_step_summary(self):
        summary = self.directory / 'summary.md'
        os.environ['GITHUB_STEP_SUMMARY'] = str(summary)
        self.run_main(DATE + timedelta(days=200))
        self.assertIn('TLS-Wurzelbundle (old)', summary.read_text(encoding='utf-8'))

    def test_shipped_bundle_has_a_readable_date(self):
        # Ohne festes Datum und ohne Alterspruefung: Weder ein neues Bundle noch Zeitablauf darf die Tests brechen.
        date, line = checker.parse_bundle_date((checker.ROOT / checker.BUNDLE).read_bytes())
        self.assertGreater(date.year, 2025)
        self.assertGreater(line, 0)

    def test_command_line_annotates_repository_path(self):
        # Als Prozess wie im Workflow, mit dem eingecheckten Bundle und einer Konsole ohne UTF-8.
        done = subprocess.run([sys.executable, str(SCRIPT), '--now', '2099-01-01'], capture_output=True,
                              encoding='utf-8', env=dict(os.environ, PYTHONIOENCODING='cp1252'))
        self.assertEqual(0, done.returncode, done.stderr)
        self.assertTrue(done.stdout.startswith(f'::warning file={checker.BUNDLE},line=4,'), done.stdout)

    def test_wrong_usage_exits_with_2(self):
        for arguments in (['--fail-on', 'immer'], ['--now', 'morgen']):
            with self.subTest(arguments=arguments), contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as raised:
                    checker.main(arguments)
                self.assertEqual(2, raised.exception.code)


if __name__ == '__main__':
    unittest.main()
