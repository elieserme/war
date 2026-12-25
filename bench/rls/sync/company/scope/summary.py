"""Compare direct tenant bindings with the previous sync binary."""
from collections import Counter, defaultdict
from itertools import product
import json
from math import ceil
from pathlib import Path
import sys


def p95(values):
    return round(sorted(values)[ceil(len(values) * .95) - 1], 1)


root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
groups = defaultdict(list)
for run in range(2):
    rows = [json.loads(line) for line in (root / f'run-{run}.jsonl').read_text().splitlines()]
    assert len(rows) == 24
    for i, r in enumerate(rows):
        assert not r['indexed'] and r['reverse'] == bool(run)
        order = (3 - i % 4) if run else i % 4
        assert r['cores'] == 1 + order // 2 and r['candidate'] == bool(order % 2)
        reads, puts, deletes = (len(r[k]) for k in ('reads', 'updates', 'deletes'))
        assert r['elapsed'] >= r['windowMs'] == 6000
        assert reads == r['questions'][0] == r['db']['questionPage'][0]
        r['count'] = reads + puts + deletes
        assert puts + deletes == r['count'] * r['writePercent'] // 100
        assert puts - deletes in (0, 1)
        key = r['cores'], r['clients'], r['writePercent'], r['candidate']
        assert len(groups[key]) == run
        groups[key].append(r)


def describe(items):
    n = sum(r['count'] for r in items)
    reads = sum(len(r['reads']) for r in items)
    elapsed = sum(r['elapsed'] for r in items)
    return (round(n * 1000 / elapsed),
            *(p95([v for r in items for v in r[k]]) for k in ('reads', 'updates', 'deletes')),
            *(round(sum(r[k] for r in items) / n, 3) for k in ('apiMs', 'pgMs')),
            *(round(sum(r['questions'][i] for r in items) / reads, 3) for i in (1, 2, 3)))


print('cores clients write% candidate req/s GET95 PUT95 DELETE95 API_ms/op PG_ms/op plan_ms exec_ms blocks GET95_by_run')
for key in product((1, 2), (8, 32), (5, 20, 40), (False, True)):
    items = groups[key]
    assert len(items) == 2
    print(*map(int, key), *describe(items), *(p95(r['reads']) for r in items))

for candidate in (False, True):
    rows = [r for k, group in groups.items() if k[-1] == candidate for r in group]
    waits = Counter()
    for row in rows:
        waits.update(row['waits'])
    print('candidate', candidate, *describe(rows))
    print('GET PUT DELETE', *(sum(len(r[k]) for r in rows) for k in ('reads', 'updates', 'deletes')))
    print('active backends', dict(waits))
