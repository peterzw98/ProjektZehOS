import importlib.util
from pathlib import Path
import unittest
from unittest import mock

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('load', SCRIPTS / 'measure-ring3-load.py')
load = importlib.util.module_from_spec(spec)
spec.loader.exec_module(load)

LOG = ('LOAD_PROBE info cpus=1 tsc_hz=1000\n'
       'LOAD_PROBE result int repeat=0 ticks=1000 check=0xAB\n'
       'LOAD_PROBE result int repeat=1 ticks=3000 check=0xAB\n'
       'LOAD_PROBE result int repeat=2 ticks=2000 check=0xAB\n'
       'LOAD_PROBE done\n')


def run(side, smp=1, int_ticks=1000, irq_ticks=1000, check='AB', accel='kvm'):
    return {'side': side, 'smp': smp, 'accel': accel, 'tsc_hz': 1000,
            'loads': {'int': {'ticks': [int_ticks], 'checks': [check]}, 'irq': {'ticks': [irq_ticks], 'checks': ['1']}}}


class ParseTests(unittest.TestCase):
    def test_repeats_are_collected(self):
        self.assertEqual(load.parse_log(LOG)['int']['ticks'], [1000, 3000, 2000])

    def test_incomplete_run_is_rejected(self):
        for log in (LOG.replace('LOAD_PROBE done', 'LOAD_PROBE FAIL OutOfMemoryException: x'), 'LOAD_PROBE done\n'):
            with self.assertRaises(ValueError):
                load.parse_log(log)

    def test_missing_repeat_is_rejected(self):
        with self.assertRaises(ValueError):
            load.parse_log(LOG.replace('LOAD_PROBE done', 'LOAD_PROBE result fp repeat=0 ticks=1 check=0x1\nLOAD_PROBE done'))

    def test_sides_alternate(self):
        self.assertEqual([load.order(pair)[0] for pair in (1, 2, 3)], ['base', 'patched', 'base'])


class SummaryTests(unittest.TestCase):
    def test_loss_within_limit(self):
        lines, holds = load.summarize([run('base', int_ticks=960), run('patched', int_ticks=1000)])
        self.assertTrue(holds)
        self.assertIn('+4.00 %', lines[2])

    def test_loss_above_limit_breaks_the_rule(self):
        self.assertFalse(load.summarize([run('base', int_ticks=940), run('patched', int_ticks=1000)])[1])

    def test_diagnostic_does_not_count(self):
        lines, holds = load.summarize([run('base', irq_ticks=500), run('patched', irq_ticks=1000)])
        self.assertTrue(holds)
        self.assertIn('irq (Diagnose)', lines[3])

    def test_accelerators_are_not_mixed(self):
        # Gemeinsam gemittelt laege der Verlust unter der Grenze; je Beschleuniger verletzt TCG die Regel.
        runs = [run('base', int_ticks=1000), run('patched', int_ticks=1000),
                run('base', int_ticks=1000), run('patched', int_ticks=1000),
                run('base', int_ticks=9000, accel='tcg'), run('patched', int_ticks=10000, accel='tcg')]
        lines, holds = load.summarize(runs)
        self.assertFalse(holds)
        rows = [line for line in lines if '| int |' in line]
        self.assertEqual(len(rows), 2)
        self.assertTrue(rows[0].startswith('| kvm | 1 |') and '| 2/2 |' in rows[0] and '+0.00 %' in rows[0])
        self.assertTrue(rows[1].startswith('| tcg | 1 |') and '| 1/1 |' in rows[1] and '+10.00 %' in rows[1])

    def test_different_work_is_reported(self):
        self.assertEqual(load.checks_differ([run('base'), run('patched', check='CD')]), ['int mit 1 CPUs: 2 Pruefwerte'])


class QuietTests(unittest.TestCase):
    def test_other_guest_aborts(self):
        with mock.patch.object(load, 'other_guests', return_value=['12 qemu-system-x86_64']):
            with self.assertRaises(RuntimeError):
                load.require_quiet(10)

    def test_busy_host_aborts_after_retries(self):
        with mock.patch.object(load, 'other_guests', return_value=[]), mock.patch.object(load, 'host_busy', return_value=50.0):
            with self.assertRaises(RuntimeError):
                load.require_quiet(10)


if __name__ == '__main__':
    unittest.main()
