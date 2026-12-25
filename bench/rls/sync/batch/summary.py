"""Combine matched runs without averaging percentiles."""
from collections import defaultdict
from itertools import product
from math import ceil
from pathlib import Path
import json
import sys


def p95(values):
    return sorted(values)[ceil(len(values) * .95) - 1] if values else 0


root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
groups = defaultdict(list)
for reverse in range(2):
    for line in (root / f'run-{reverse}.jsonl').read_text().splitlines():
        row = json.loads(line)
        assert row['reverse'] == bool(reverse)
        key = tuple(row[k] for k in ('clients', 'concurrent', 'indexed', 'batched'))
        expected = {192: 64, 960: 256}[len(row['reads'])]
        assert len(row['writes']) == expected * row['concurrent']
        groups[key].append(row)

print('clients writes index batch GET/s GET_p95 POST_p95 question_ms blocks overlap GET_p95_by_run')
for key in product((8, 32), (False, True), (False, True), (False, True)):
    pair = groups[key]
    assert [r['reverse'] for r in pair] == [False, True]
    assert len(pair[0]["reads"]) == len(pair[1]["reads"])
    reads = [v for r in pair for v in r['reads']]
    writes = [v for r in pair for v in r['writes']]
    rate = len(reads) * 1000 / sum(r['readMs'] for r in pair)
    sql = [r['db']['questionPage'] for r in pair]
    print(*map(int, key), round(rate), round(p95(reads), 1), round(p95(writes), 1),
          round(sum(s[3] for s in sql) / len(reads), 3),
          round(sum(s[5] for s in sql) / len(reads)), sum(r['overlap'] for r in pair),
          *(round(p95(r['reads']), 1) for r in pair))
