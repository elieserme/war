"""Aggregate the paired sales, reads and catalog measurements."""
import json
from pathlib import Path
from statistics import median
import sys

path = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).with_name("results.jsonl")
rows = [json.loads(line) for line in path.read_text().splitlines()]
assert len(rows) == 2 * (4 + 5 + 11 * 4)
print('| Operação | Medida | Native AOT | JIT | Variação | p95 AOT (ms) | p95 JIT (ms) |')
print('|---|---|---:|---:|---:|---:|---:|')
for case in dict.fromkeys(row['case'] for row in rows):
    groups = [[row for row in rows if row['case'] == case and row['api'] == app] for app in ('native', 'jit')]
    write = case.startswith(('post-', 'brand-'))
    for group in groups:
        assert len(group) == (1 if write else 4)
        if write:
            assert group[0]['n'] == (20 if case.startswith('post-') else 50)
        else:
            assert {r['trial'] for r in group} == {1, 2, 3, 4}
    field = 'p50' if write else 'rps'
    unit = 'p50 ms' if write else 'req/s'
    a, b = (median(r[field] for r in group) for group in groups)
    pa, pb = (median(r['p95'] for r in group) for group in groups)
    print(f'| {case} | {unit} | {a:.2f} | {b:.2f} | {100 * (b/a - 1):+.1f}% | {pa:.2f} | {pb:.2f} |'.replace('.', ','))
