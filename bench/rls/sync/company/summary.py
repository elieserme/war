"""Aggregate raw HTTP samples from the counterbalanced runs."""
import json
import sys
from itertools import product
from math import ceil
from pathlib import Path

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
series = {}
windows = set()
runs = range(4)
for run in runs:
    for line in (root / f'run-{run}.jsonl').read_text().splitlines():
        row = json.loads(line)
        assert row['reverse'] == bool(run % 2)
        windows.add(row.get('windowMs'))
        if 'windowMs' in row:
            assert row['elapsed'] >= row['windowMs'] == 6000
            assert min(row['pgMs'], row['apiMs']) > 0
            assert row['updates'] and row['deletes']
        else:
            assert len(row['updates']) == len(row['deletes']) == 96
        assert len(row['reads']) == row['db']['questionPage'][0]
        percent = row.get('writePercent')
        if percent is not None:
            puts, deletes = len(row['updates']), len(row['deletes'])
            sent = len(row['reads']) + puts + deletes
            assert puts + deletes == sent * percent // 100
            assert puts - deletes in (0, 1)
        key = row['clients'], percent, row['indexed'], run
        assert key not in series
        series[key] = row


def p95(values):
    return round(sorted(values)[ceil(len(values) * .95) - 1], 1)


mixed = any(k[1] is not None for k in series)
mixes = (5, 20, 40) if mixed else (None,)
assert len(windows) == 1 and len(series) == 16 * len(mixes)
fixed = windows.pop() is not None
extra = 'PUTs DELETEs PG_CPU% API_CPU%' if fixed else ''
prefix = 'write% req/s PG_quota% PG_ms/op API_ms/op' if mixed else ''
print(prefix, 'clients index GETs GET/s GET95 PUT95 DELETE95 SQL_ms blocks WAL_B/write', extra, 'GET95_by_run')
for clients, percent, indexed in product((8, 32), mixes, (False, True)):
    group = [series[clients, percent, indexed, i] for i in runs]
    n = sum(len(r['reads']) for r in group)
    elapsed = sum(r['elapsed'] for r in group)
    rate = n * 1000 / elapsed
    updates, deletes = (sum(len(r[k]) for r in group) for k in ('updates', 'deletes'))
    metrics = []
    if fixed:
        metrics = [updates, deletes]
        metrics.extend(round(100 * sum(r[k] for r in group) / elapsed, 1) for k in ('pgMs', 'apiMs'))
    statements = [r['db']['questionPage'] for r in group]
    if mixed:
        operations = n + updates + deletes
        print(percent, round(operations * 1000 / elapsed),
              round(100 * sum(r['pgMs'] for r in group) / (3 * elapsed), 1),
              *(round(sum(r[k] for r in group) / operations, 2) for k in ('pgMs', 'apiMs')), end=' ')
    print(clients, int(indexed), n, round(rate),
          *(p95([v for r in group for v in r[k]]) for k in ('reads', 'updates', 'deletes')),
          round(sum(s[3] for s in statements) / n, 3),
          round(sum(s[5] for s in statements) / n, 1),
          round(sum(r['wal'] for r in group) / (updates + deletes)), *metrics,
          *(p95(r['reads']) for r in group))
