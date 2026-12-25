"""Validate the raw samples and render the comparisons."""
import json
from pathlib import Path
from statistics import geometric_mean, median
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
apps = ('native', 'dapper', 'pooled', 'direct', 'shared')
routes = ['products', 'product', 'categories', 'search']


def rows(name):
    return [json.loads(line) for line in (root / (name + '.jsonl')).read_text().splitlines()]


def fmt(value, places=1):
    return f'{value:.{places}f}'.replace('.', ',')


def table(header):
    print('\n| ' + ' | '.join(header) + ' |')
    print('|---|' + '---:|' * (len(header) - 1))


def line(*items):
    print('| ' + ' | '.join(map(str, items)) + ' |')


reads = rows('reads')
assert len(reads) == 100
assert all(r['requests'] > 0 and r['statuses'] == {'200': r['requests']} for r in reads)
print('## Leituras\n')
print(sum(r['requests'] for r in reads), 'respostas HTTP 200. Medianas de cinco janelas por rota e variante.')
for field, label in [('req_per_sec', 'Req/s'), ('p95_ms', 'p95 em ms'),
                     ('cpu_seconds_per_1000_req', 'CPU da API em segundos por mil requisições')]:
    table([label, *apps])
    for route in routes:
        line(route, *(fmt(median(r[field] for r in reads if r['app'] == app and r['endpoint'] == route),
                          1 if field == 'req_per_sec' else 3) for app in apps))

print('\n## Variação da vazão por par\n')
print('Mediana das razões dentro da rodada. O agregado inclui as três rotas alteradas. Busca é um controle.')
table(['Variante / referência', *routes, 'Média geométrica', 'Vitórias em 15'])
for a, b in [('dapper', 'native'), ('pooled', 'dapper'), ('direct', 'pooled'),
             ('shared', 'direct'), ('shared', 'dapper')]:
    ratios = []
    wins = 0
    for route in routes:
        def series(app):
            group = [r for r in reads if r['app'] == app and r['endpoint'] == route]
            assert [r['trial'] for r in group] == list(range(5))
            return [r['req_per_sec'] for r in group]
        values = [x / y for x, y in zip(series(a), series(b))]
        ratios.append(median(values))
        if route != 'search':
            wins += sum(v > 1 for v in values)
    line(a + ' / ' + b, *(fmt((r - 1) * 100) + '%' for r in [*ratios, geometric_mean(ratios[:3])]), wins)

print('\n## SQL e memória\n')
print('Microssegundos médios por requisição, incluindo planejamento e execução SQL. HTTP inclui cliente Python e leitura do JSON.')
profiles = rows('profile')
assert len(profiles) == 15
table(['Variante', 'Rota', 'Chamadas SQL', 'Vínculo', 'SQL total', 'HTTP'])
for r in profiles:
    assert r['samples'] == 100 and r['sql']['access']['calls'] == 100
    times = {k: v['plan_us'] + v['exec_us'] for k, v in r['sql'].items()}
    line(r['app'], r['endpoint'], fmt(sum(v['calls'] for v in r['sql'].values()) / 100),
         fmt(times['access']), fmt(sum(times.values())), fmt(r['http_us']))
table(['Pico RSS em MiB', *apps])
line('Leituras', *(fmt(max(r['rss_peak_mb'] for r in reads if r['app'] == app)) for app in apps))

print('\n## Vendas com um item\n')
writes = rows('writes')
assert len(writes) == 12
table(['Variante', 'Vendas/s', 'p50 ms', 'p95 ms'])
for app in apps[:3]:
    group = [r for r in writes if r['app'] == app]
    assert [r['round'] for r in group] == list(range(1, 5))
    assert all(r['sales_after'] == 110 + 50*r['round'] and r['statuses'] == {'201': 50}
               and len(r['ms']) == 50 for r in group)
    line(app, *(fmt(median(r[field] for r in group), 2) for field in ['req_per_sec', 'p50_ms', 'p95_ms']))
