"""Validate complete, counterbalanced series and render comparison tables."""
from collections import defaultdict
import json
from pathlib import Path
from statistics import geometric_mean, median
import sys

from measure import CASES

LABELS = ['Produtos', 'Busca por `pro`', 'Detalhe do produto', 'Categorias', 'Parceiros', 'Caixas',
          'Gráfico de vendas', 'Ordens de serviço', 'Vendas', 'Títulos', 'Resumo do painel',
          'Catálogo de relatórios', 'Login', 'Venda concluída']


def fmt(value, decimals=2):
    return f'{value:,.{decimals}f}'.translate(str.maketrans(',.', '.,'))


def compare(folder, reference):
    def read(name):
        return list(map(json.loads, (folder / (name + '.jsonl')).read_text().splitlines()))

    series = defaultdict(lambda: defaultdict(list))
    sides = [reference, 'core']
    for app in sides:
        rows = read(app)
        assert [r['endpoint'] for r in rows] == CASES.split(',') * 4
        for r in rows:
            assert r['requests'] > 0 and r['statuses'] == {'200': r['requests']}
            series[r['endpoint']][app].append(r)
        print(app, 'HTTP 200', sum(r['requests'] for r in rows),
              'RSS MiB', fmt(max(r['rss_peak_mb'] for r in rows), 1))

    writes = read('writes')
    assert len(writes) == 8
    for i, r in enumerate(writes):
        assert r['round'] == i // 2 + 1 and r['app'] == sides[(i + i // 2) % 2]
        assert r['requests'] == len(r['ms']) == 50 and r['statuses'] == {'201': 50}
        assert r['sales_after'] == 110 + 50 * r['round']
        series['write'][r['app']].append(r)

    pairs = []
    for i, (endpoint, label) in enumerate(zip([*CASES.split(','), 'write'], LABELS)):
        a, b = (series[endpoint][app] for app in sides)

        def both(key, digits=2):
            return ' / '.join(fmt(median(r[key] for r in group), digits) for group in (a, b))

        # Always put Go first in the historical comparison. Show current / previous in the control.
        top, bottom = (a, b) if reference == 'go' else (b, a)
        ratios = [x['req_per_sec'] / y['req_per_sec'] for x, y in zip(top, bottom)]
        if i < 8:
            pairs.append(ratios)
        print('|', label, '|', both('req_per_sec', 1).replace(' / ', ' | '), '|',
              fmt(median(ratios)) + '×', '|', both('p50_ms'), '|', both('p95_ms'), '|',
              both('cpu_seconds_per_1000_req', 3) if endpoint != 'write' else '—', '|',
              both('bytes_per_req', 0) if endpoint != 'write' else '—', '|')
    print('geomean', geometric_mean(map(median, pairs)), 'wins', sum(x > 1 for p in pairs for x in p))
    print('rounds', [round(geometric_mean(column), 3) for column in zip(*pairs)])
    print('write ratios', [round(x, 3) for x in ratios])


if __name__ == '__main__':
    root = Path(sys.argv[1])
    compare(root, 'go')
    if (root / 'control').exists():
        compare(root / 'control', 'previous')
