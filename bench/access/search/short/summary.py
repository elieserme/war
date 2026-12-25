"""Check the SQL and HTTP windows and summarize their median timings."""
from pathlib import Path
from statistics import median
import json
import sys

root = Path(sys.argv[1])
plans = list(map(json.loads, (root / 'plans.jsonl').read_text().splitlines()))
assert len(plans) == 54
variants = ['original', 'inline', 'joined']
for term in ('P1', 'pr', '77'):
    for order in ('id', 'sku'):
        rows = [r for r in plans if (r['term'], r['order']) == (term, order)]
        assert [(r['trial'], r['variant']) for r in rows] == [
            (i, variants[(i + j) % 3]) for i in range(3) for j in range(3)]
        assert all(r['nodes'][0][2] == (1 if term == 'P1' else 20) for r in rows)
        print('SQL', term, order, *(median(r['ms'] for r in rows if r['variant'] == v) for v in variants))

http = list(map(json.loads, (root / 'http.jsonl').read_text().splitlines()))
assert len(http) == 160
print('HTTP 200', sum(len(r['times']) for r in http))
for size, repeat in [(100, 12), (1000, 8), (10000, 3), (100000, 1)]:
    for term, sort in [('P1', ''), ('P1', 'sku'), ('pr', ''), ('SKU000077', ''), ('pro', '')]:
        rows = [r for r in http if (r['size'], r['term'], r['sort']) == (size, term, sort)]
        assert [(r['trial'], r['version']) for r in rows] == [
            (i, v) for i in range(4) for v in ['before', 'after'][::(-1)**i]]
        assert all(len(r['times']) == repeat and min(r['times']) > 0 for r in rows)
        before, after = ([median(r['times']) for r in rows if r['version'] == v] for v in ['before', 'after'])
        print(size, term, sort or 'id', round(median(before), 3), round(median(after), 3),
              round(median(before) / median(after), 2), sum(b < a for a, b in zip(before, after)))
