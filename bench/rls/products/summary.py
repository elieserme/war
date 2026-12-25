"""Validate paired HTTP windows and render the medians for the D66 report."""
from itertools import product
import json
from pathlib import Path
from statistics import median
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
routes = {'brand': 'Marca', 'unit': 'Unidade', 'tree': 'Árvore', 'search': 'Produtos por categoria',
          'stock': 'Saldos por categoria', 'report': 'Lista de preços CSV'}
total = 0
for name in ('before', 'compare', 'product', 'balance', 'isolated', 'after'):
    rows = list(map(json.loads, (root / f'{name}.jsonl').read_text().splitlines()))
    cases = list(routes)
    if name in ('product', 'isolated'):
        cases = cases[3:]
    if name == 'compare':
        cases = ['brand']
    if name == 'balance':
        cases = ['stock']
    key = 'version' if name in ('compare', 'balance') else 'enabled'
    modes = ['previous', 'current'] if key == 'version' else [False, True]
    expected = set(product(cases, [8, 32], range(1, 5), modes))
    assert len(rows) == len(expected)
    for row in rows:
        expected.remove((row['route'], row['clients'], row['round'], row[key]))
        assert row['rps'] > 0 and row['p95'] > 0
        assert row['count'] == (2048 if row['route'] == 'brand' else 512)
        if row['route'] == 'brand' or name == 'balance':
            assert row['db']['calls'] == 2 * row['count']
        total += row['count']

    print(f'\n### [{name}.jsonl]({name}.jsonl)\n')
    print('| Rota | Clientes | Req/s | p95 (ms) | Execução SQL (µs) | Blocos em cache |')
    print('|---|---:|---:|---:|---:|---:|')
    for route, clients in product(cases, [8, 32]):
        group = [dict(row, **row.get('db', {})) for row in rows
                 if row['route'] == route and row['clients'] == clients]

        def pair(field):
            if field not in group[0]:
                return '—'
            values = [median(row[field] for row in group if row[key] == mode) for mode in modes]
            return ' / '.join(f'{v:.2f}'.rstrip('0').rstrip('.').replace('.', ',') for v in values)

        print(f"| {routes[route]} | {clients} | {pair('rps')} | {pair('p95')} | {pair('execUs')} | {pair('hits')} |")
print(f'\nTotal de leituras medidas nos seis ensaios = {total:,}.'.replace(',', '.'))
