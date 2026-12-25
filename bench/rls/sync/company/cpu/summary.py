"""Compare CPU affinities in adjacent windows for each mix."""
from collections import defaultdict
from math import ceil
from pathlib import Path
import json
import sys


def p95(samples):
    return round(sorted(samples)[ceil(.95 * len(samples)) - 1], 1)


root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
groups = defaultdict(list)
for run in range(3):
    rows = [json.loads(line) for line in (root / f'run-{run}.jsonl').read_text().splitlines()]
    assert len(rows) == 24
    for i, r in enumerate(rows):
        assert r['cores'] == 2 ** ((i + run) % 3)
        assert r['reverse'] == bool(run % 2)
        assert r['elapsed'] >= r['windowMs'] == 6000
        assert r['apiMs'] > 0 and r['pgMs'] > 0
        assert len(r['trace']) == 10 and min(r['trace']) > 0
        assert r['trace'][2] >= r['trace'][3]
        reads, puts, deletes = (len(r[k]) for k in ('reads', 'updates', 'deletes'))
        assert reads == r['db']['questionPage'][0]
        r['count'] = reads + puts + deletes
        assert puts + deletes == r['count'] * r['writePercent'] // 100
        assert puts - deletes in (0, 1)
        key = r['indexed'], r['clients'], r['writePercent'], r['cores']
        assert len(groups[key]) == run
        groups[key].append(r)

print('index clients write% cores req/s GET95 PUT95 DELETE95 API_CPU PG_CPU GET95_by_run')
for (indexed, clients, percent, cores), group in sorted(groups.items()):
    assert len(group) == 3
    elapsed = sum(r['elapsed'] for r in group)
    print(int(indexed), clients, percent, cores,
          round(1000 * sum(r['count'] for r in group) / elapsed),
          *(p95([t for r in group for t in r[k]]) for k in ('reads', 'updates', 'deletes')),
          *(round(sum(r[k] for r in group) / elapsed, 2) for k in ('apiMs', 'pgMs')),
          *(p95(r['reads']) for r in group))

print('index cores GETs auth positions present projection wrap json projection_B wrap_B json_B handler')
for indexed in (False, True):
    for cores in (1, 2, 4):
        group = [r for key, items in groups.items() if key[0] == indexed and key[3] == cores for r in items]
        n = sum(len(r['reads']) for r in group)
        print(int(indexed), cores, n,
              *(round(sum(r['trace'][i] for r in group) / n, 3) for i in range(10)))
print('GET PUT DELETE', *(sum(len(r[k]) for g in groups.values() for r in g)
                          for k in ('reads', 'updates', 'deletes')))
