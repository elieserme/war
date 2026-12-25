"""Validate and summarize the paired catalog measurements."""
import json
from pathlib import Path
from statistics import median
import sys

root = Path(sys.argv[1])
apps = ('previous', 'core')
routes = ['products', 'search', 'product', 'categories']
series = []
for app in apps:
    rows = list(map(json.loads, (root / (app + '.jsonl')).read_text().splitlines()))
    assert [row['endpoint'] for row in rows] == routes * 4
    assert all(row['requests'] > 0 and row['statuses'] == {'200': row['requests']}
               and row['seconds'] >= 6 for row in rows)
    print(app, 'HTTP 200', sum(row['requests'] for row in rows))
    series.append(rows)
for i, route in enumerate(routes):
    a, b = (group[i::4] for group in series)
    ratios = [y['req_per_sec'] / x['req_per_sec'] for x, y in zip(a, b)]
    print(route, 'current/previous', [round(r, 3) for r in ratios], round(median(ratios), 4))
    for key in ('req_per_sec', 'p95_ms', 'cpu_seconds_per_1000_req', 'bytes_per_req'):
        print(key, *(round(median(r[key] for r in group), 3) for group in (a, b)))

if (root / 'profile.jsonl').exists():
    profile = list(map(json.loads, (root / 'profile.jsonl').read_text().splitlines()))
    routes.insert(2, 'sku')
    assert [(r['round'], r['app'], r['endpoint']) for r in profile] == [
        (i + 1, app, route) for i in range(4) for app in apps[::(-1)**i] for route in routes]
    for route in routes:
        for app in apps:
            group = [r for r in profile if r['app'] == app and r['endpoint'] == route]
            for r in group:
                assert r['samples'] == 200
                assert all(s['calls'] == r['samples'] for s in r['sql'].values())
                for key in ('plan_us', 'exec_us'):
                    r[key] = sum(s[key] for s in r['sql'].values())
            print(route, app, {k: round(median(r[k] for r in group), 2)
                              for k in group[0] if k.endswith('_us')})
            print({key: tuple(round(median(r['sql'][key][col] for r in group), 2)
                              for col in ('plans', 'plan_us', 'exec_us')) for key in group[0]['sql']})
