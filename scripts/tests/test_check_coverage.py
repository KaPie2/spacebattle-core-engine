import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from scripts import check_coverage


class CoverageTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.report = self.root / 'run' / 'coverage.cobertura.xml'
        self.report.parent.mkdir()

    def write_report(self, lines=91, branches=91, total=100):
        self.report.write_text(
            f'<coverage line-rate="1" branch-rate="1" lines-covered="{lines}" '
            f'lines-valid="{total}" branches-covered="{branches}" branches-valid="{total}"/>',
            encoding='utf-8')

    def assert_gate(self, passed):
        output = self.root / 'outputs'
        output.write_text('', encoding='utf-8')
        result = subprocess.run(
            [sys.executable, '-X', 'utf8', check_coverage.__file__, str(self.root)],
            capture_output=True, encoding='utf-8',
            env={**os.environ, 'GITHUB_OUTPUT': str(output)})
        self.assertEqual(0 if passed else 1, result.returncode, result.stderr)
        summary = result.stdout.splitlines()[-1]
        self.assertTrue(summary.startswith('PASSED' if passed else 'FAILED'), summary)
        self.assertEqual(f'summary={summary}\n', output.read_text(encoding='utf-8'))
        return summary

    def test_strict_threshold_for_each_metric_even_when_display_rounds_to_90(self):
        for lines, branches, passed in [
            (90001, 90001, True), (90000, 90001, False), (90001, 90000, False),
            (89999, 90001, False), (90001, 89999, False), (100000, 100000, True),
        ]:
            with self.subTest(lines=lines, branches=branches):
                self.write_report(lines, branches, 100000)
                summary = self.assert_gate(passed)
                self.assertIn(f'lines {lines}/100000', summary)
                self.assertIn(f'branches {branches}/100000', summary)

    def test_missing_empty_malformed_and_ambiguous_reports_fail(self):
        self.assert_gate(False)
        for xml in ('', '<coverage', '<other/>', '<coverage lines-covered="1" lines-valid="1"/>'):
            with self.subTest(xml=xml):
                self.report.write_text(xml, encoding='utf-8')
                self.assert_gate(False)
        self.write_report()
        (self.root / self.report.name).write_bytes(self.report.read_bytes())
        self.assert_gate(False)

    def test_invalid_counters_fail(self):
        for covered, total in [(0, 0), (101, 100), (-1, 100), ('99.5', 100), ('x', 100)]:
            with self.subTest(covered=covered, total=total):
                self.write_report(total, covered, total)
                self.assertIn('Invalid', self.assert_gate(False))
