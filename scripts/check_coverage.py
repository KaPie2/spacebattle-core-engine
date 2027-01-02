"""Check one Coverlet run using the integer totals in its Cobertura report."""

import argparse
import os
from pathlib import Path
import xml.etree.ElementTree as ET


def check_coverage(directory):
    reports = list(directory.rglob('coverage.cobertura.xml'))
    if len(reports) != 1:
        raise ValueError(f'Expected exactly one Cobertura report, found {len(reports)}.')

    root = ET.parse(reports[0]).getroot()
    if root.tag != 'coverage':
        raise ValueError('Expected a Cobertura coverage element.')

    results = []
    for metric in ('lines', 'branches'):
        values = [root.get(f'{metric}-{key}', '') for key in ('covered', 'valid')]
        if not all(value.isascii() and value.isdecimal() for value in values):
            raise ValueError(f'Missing or invalid counters for {metric}.')
        covered, total = map(int, values)
        if total == 0 or covered > total:
            raise ValueError(f'Inconsistent counters for {metric}.')
        # Round for display only. Exactly 90% fails.
        passed = 10 * covered > 9 * total
        results.append((passed, f'{metric} {covered}/{total} ({covered / total:.2%})'))

    return all(passed for passed, _ in results), ', '.join(label for _, label in results)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path, help='Fresh results directory for a single test run')
    args = parser.parse_args()
    try:
        passed, details = check_coverage(args.directory)
    except (OSError, ET.ParseError, ValueError, LookupError) as error:
        print(f'Coverage report error: {error}')
        passed, details = False, 'Invalid or missing coverage report. See the CI log.'

    status = 'PASSED' if passed else 'FAILED'
    summary = f'{status} - {details}. Both metrics must exceed 90%.'
    print(summary)
    if output := os.environ.get('GITHUB_OUTPUT'):
        with open(output, 'a', encoding='utf-8') as stream:
            print(f'summary={summary}', file=stream)
    return 0 if passed else 1


if __name__ == '__main__':
    raise SystemExit(main())
