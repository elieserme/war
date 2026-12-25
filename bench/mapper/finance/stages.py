"""Summarize Native AOT settlement stages and the slowest 5% of HTTP requests."""
from math import ceil, isfinite
from pathlib import Path
from statistics import median
import json
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
stages = ('auth input begin operationLock replay items installmentLock titleBefore validation '
          'accountLock ledger installmentWrite titleRefresh titleAfter snapshots titleAudit '
          'response operationSave notify commit').split()
audit = ('titleBefore', 'titleAfter', 'snapshots', 'titleAudit')


def p95(values):
    return sorted(values)[ceil(len(values) * .95) - 1]


for mode in ('limited', 'shared'):
    for index, version in enumerate(('before', 'after')):
        rows = []
        db = []
        print(mode, version)
        for reverse in (0, 1):
            path = root / f'stages-{mode}-{reverse}.jsonl'
            blocks = [json.loads(line) for line in path.read_text().splitlines()]
            assert len(blocks) == 24, path
            for i, block in enumerate(blocks):
                trial = i // 2 + 1
                assert block['trial'] == trial
                assert block['index'] == ((i % 2) ^ (trial % 2) ^ reverse ^ 1)
                if block['index'] != index:
                    continue
                profile = block['profile']
                assert profile['stages'] == stages
                assert len(block['times']) == len(profile['samples']) == 10
                assert block['db']['calls'] == 200 and block['db']['locks'] == 10
                db.append(block['db'])
                for duration, sample in zip(block['times'], profile['samples']):
                    assert len(sample) == len(stages)
                    assert all(isfinite(v) and v >= 0 for v in sample)
                    assert sum(sample) <= duration and isfinite(duration)
                    row = dict(zip(stages, sample))
                    row['outside'] = duration - sum(sample)
                    row['auditTotal'] = sum(row[k] for k in audit)
                    row['http'] = duration
                    rows.append(row)
            print('round', reverse, 'p50', median(r['http'] for r in rows[-120:]))
        assert len(rows) == 240
        slow = sorted(rows, key=lambda r: r['http'])[-12:]
        print('stage p50_ms p95_ms share_pct slow_share_pct')
        for key in rows[0]:
            times = [r[key] for r in rows]
            shares = [100 * sum(r[key] for r in group) / sum(r['http'] for r in group)
                      for group in (rows, slow)]
            print(key, round(median(times), 3), round(p95(times), 3), *(round(v, 2) for v in shares))
        for key in ('titleRead', 'auditWrite', 'refresh'):
            print('SQL', key, round(median(block[key] / 10 for block in db), 3))
