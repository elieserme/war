"""Validate isolated Core runs and compare latency in paired rounds."""
import json
from pathlib import Path
from statistics import median
from math import ceil
import argparse

parser = argparse.ArgumentParser()
parser.add_argument('root', nargs='?', type=Path, default=Path(__file__).parent)
parser.add_argument('--pilot', action='store_true')
args = parser.parse_args()
root = args.root
expected = 200 if args.pilot else 404
modes = ('plain', 'context', 'policy', 'batch', 'implicit')
times = {m: [] for m in modes}
blocks = {m: [] for m in modes}
files = sorted(root.glob('scoped-*.jsonl' if args.pilot else 'run-*.jsonl'))
assert files
for path in files:
    inventory, http, checks, *rows = map(json.loads, path.read_text().splitlines())
    assert inventory['inventory']['policiesEnabled'] == 0
    assert http['http'] == dict(ownBefore=200, otherBefore=404, ownAfter=expected, create=201, readAfterCreate=expected)
    assert checks['isolation'] == 'passed' and checks['unboundInsert'] == '42501'
    assert len(rows) == 75
    for i, row in enumerate(rows):
        trial, offset = divmod(i, len(modes))
        mode = modes[(trial + 1 + offset) % len(modes)]
        assert row['round'] == trial + 1 and row['mode'] == mode
        values = row['samples']
        assert len(values) == 100 and min(values) > 0
        times[mode].extend(values)
        blocks[mode].append(median(values))
for mode, samples in times.items():
    relative = [y / x for x, y in zip(blocks['plain'], blocks[mode])]
    print(mode, len(samples), 'p50', round(median(samples), 4),
          'p95', sorted(samples)[ceil(len(samples)*.95)-1], 'paired %', round(100*(median(relative)-1), 1))
