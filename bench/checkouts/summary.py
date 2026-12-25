"""Check the paired results and print the HTTP comparison."""
import json
from pathlib import Path
from statistics import median
import sys

roots = list(map(Path, sys.argv[1:])) or sorted(Path(__file__).parent.glob('run[0-9]*'))
if not roots or not __debug__:
    raise SystemExit('Supply a results directory and enable Python assertions')
rows = []
for root in roots:
    before = (root / 'before.txt').read_text()
    assert before == (root / 'after.txt').read_text()
    assert before.splitlines()[:6] == [
        '389|3890.00|389', '389|1556.00', '1|611.0000', '389|3890.00', '4|4', '389|389']
    assert {'SalesOrder|create|389', 'SalesOrder|update|389', 'SalesOrderItem|create|389',
            'SalesOrderPayment|create|389', 'StockMovement|create|390',
            'FinancialTransaction|create|389'} <= set(before.splitlines()[6:])
    assert sorted((root / 'start-order.txt').read_text().splitlines()) == ['after', 'before']
    run = [json.loads(line) for line in (root / 'results.jsonl').read_text().splitlines()]
    assert len(run) == 40
    rows.extend(run)
print('| Operação | Clientes | Req/s antes | Req/s depois | Variação | Pares com ganho | p50 ms antes / depois | p95 ms antes / depois | CPU ms/req antes / depois |')
print('|---|---:|---:|---:|---:|---:|---:|---:|---:|')
for case, workers, count in [('/health/live', 4, 1600), ('/v1/auth/me', 4, 600),
                             ('/v1/products?size=20', 4, 600), ('sale', 1, 30), ('sale', 4, 60)]:
    group = [r for r in rows if r['case'] == case and r['workers'] == workers]
    assert all(r['count'] == count and 0 < r['p50'] <= r['p95'] and r['rps'] > 0 for r in group)
    apps = ['before', 'after']
    assert [(r['trial'], r['app']) for r in group] == [
        (i, name) for i in range(1, 5) for name in apps[::(-1)**i]] * len(roots)
    for r in group:
        r['cpu_ms'] = 1000 * r['cpu'] / count
    a, b = [[r for r in group if r['app'] == app] for app in apps]
    ratios = [y['rps'] / x['rps'] for x, y in zip(a, b)]
    delta = median(ratios) - 1
    wins = sum(ratio > 1 for ratio in ratios)

    def pair(field):
        return ' / '.join(f"{median(r[field] for r in series):.2f}" for series in (a, b))

    rates = pair('rps').replace(' / ', ' | ')
    print(f"| {case} | {workers} | {rates} | {delta:+.1%} | {wins}/{len(ratios)} | {pair('p50')} | {pair('p95')} | {pair('cpu_ms')} |".replace('.', ','))
