"""Combine matched HTTP requests, including both binary orders."""
from collections import defaultdict
from itertools import product
from math import ceil
from pathlib import Path
import json
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
groups = defaultdict(list)
for run in range(4):
    rows = [json.loads(line) for line in (root / f'run-{run}.jsonl').read_text().splitlines()]
    assert len(rows) == 8
    for i, row in enumerate(rows):
        assert row['reverse'] == bool(run % 2) and row['candidate'] == bool((i + run) % 2)
        assert len(row['samples']) == row['db'][0] == 512
        assert row['db'][4] == 512 * (250 if row['name'] == 'sales' else 1)
        key = row['name'], row['clients'], row['candidate']
        assert len(groups[key]) == run
        groups[key].append(row)


def p95(values):
    return round(sorted(values)[ceil(.95 * len(values)) - 1], 2)


print('route clients candidate req/s HTTP_p95 plan_ms exec_ms blocks HTTP_p95_by_run')
for key in product(('sales', 'trash'), (8, 32), (False, True)):
    group = groups[key]
    assert len(group) == 4
    times = [v for r in group for v in r['samples']]
    print(*key, round(1000 * len(times) / sum(r['elapsed'] for r in group)), p95(times),
          *(round(sum(r['db'][i] for r in group) / len(times), 4) for i in (1, 2, 3)),
          *(p95(r['samples']) for r in group))
