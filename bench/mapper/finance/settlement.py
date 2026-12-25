"""Verify paired settlement blocks and separate PostgreSQL timings from HTTP."""
import json
from math import ceil
from pathlib import Path
from statistics import median
import argparse

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('root', nargs='?', type=Path, default=Path(__file__).parent)
options = parser.add_mutually_exclusive_group()
options.add_argument('--audit', action='store_true')
options.add_argument('--revision', action='store_true')
args = parser.parse_args()
modes = ('audit-shared', 'audit-limited') if args.audit else ('shared', 'limited', 'control', 'control-limited')
if args.revision:
    modes = ('previous-limited', 'batch-limited', 'previous-shared', 'batch-shared')
for mode in modes:
    blocks = [[], []]
    for reverse in (0, 1):
        path = args.root / f'{mode}-{reverse}.jsonl'
        rows = [json.loads(line) for line in path.read_text().splitlines()]
        assert len(rows) == 24, path
        for i, row in enumerate(rows):
            trial = i // 2 + 1
            index = (i % 2) ^ (trial % 2) ^ reverse ^ 1
            assert row['trial'] == trial and row['index'] == index
            times, db = row['times'], row['db']
            assert len(times) == 10 and min(times) > 0
            assert db['locks'] == 10 and db['calls'] >= db['locks']
            assert db['exec'] >= db['lockExec'] > 0 and db['plan'] >= db['lockPlan'] >= 0
            if args.audit:
                assert db['calls'] == (200 if index == 0 else 180)
                assert db['titleRead'] > 0 and db['auditWrite'] > 0
            if args.revision:
                assert db['calls'] == (180 if index == 0 else 170)
                assert db['auditWrite'] > 0
            blocks[index].append(row)
    for index, data in enumerate(blocks):
        times = sorted(t for b in data for t in b['times'])
        print(mode, index, 'n', len(times), 'p50', round(median(times), 3),
              'p95', times[ceil(.95 * len(times)) - 1],
              'calls', sorted(set(b['db']['calls'] / 10 for b in data)))
        groups = [('plan', 'exec'), ('lockPlan', 'lockExec')]
        if args.audit or args.revision:
            groups.extend([('titleRead',), ('auditWrite',)])
        for keys in groups:
            costs = [sum(b['db'][k] for k in keys) / 10 for b in data]
            print('+'.join(keys), round(median(costs), 4))
    ratios = [median(y['times']) / median(x['times']) for x, y in zip(*blocks)]
    print('lower', sum(r < 1 for r in ratios), 'of', len(ratios),
          'paired change', round(100 * (median(ratios) - 1), 2), '%')
    print('per round (%)', [round(100 * (median(ratios[i:i+12]) - 1), 2) for i in (0, 12)])
