"""Validate HTTP samples and summarize API stages."""
import json
from pathlib import Path
from statistics import median
import sys

base = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent


def rows(file):
    return [json.loads(l) for l in (base / file).read_text().splitlines()]


def fmt(x):
    return f'{x:.2f}'.replace('.', ',')


def table(header):
    print('\n| ' + ' | '.join(header) + ' |')
    print('|---|' + '---:|' * (len(header) - 1))


def line(label, *values):
    print('| ' + label + ' | ' + ' | '.join(map(fmt, values)) + ' |')


apps = ['go', 'core']
sales = rows('sales.jsonl')
assert len(sales) == 400
names = ['Autorização', 'Corpo, validação inicial e permissão', 'Abertura da transação',
         'Validate', 'Insert', 'AfterCreate', 'Commit', 'Releitura e apresentação']
print('## Venda de um item\n\nMedianas em ms. Os percentuais usam a soma dos tempos das etapas internas.')
table(['Etapa', 'Go', 'Core', '% Go', '% Core'])
groups = [[r for r in sales if r['app'] == app] for app in apps]
for group in groups:
    assert [r['trial'] for r in group] == [i for i in range(4) for _ in range(50)]
    assert all(len(r['steps']) == 8 and 0 < sum(r['steps']) < r['http_us'] for r in group)
for i, name in enumerate(names):
    line(name, *(median(r['steps'][i] for r in g) / 1000 for g in groups),
         *(100 * sum(r['steps'][i] for r in g) / sum(sum(r['steps']) for r in g) for g in groups))
line('Validate + Insert + AfterCreate', *(median(sum(r['steps'][3:6]) for r in g) / 1000 for g in groups),
     *(100 * sum(sum(r['steps'][3:6]) for r in g) / sum(sum(r['steps']) for r in g) for g in groups))
print()
for app, group in zip(apps, groups):
    print(f"- {app} com p50 HTTP de {fmt(median(r['http_us'] for r in group)/1000)} ms e p95 de "
          f"{fmt(sorted(r['http_us'] for r in group)[189]/1000)} ms.")

reads = rows('reads.jsonl')
assert len(reads) == 64
assert all(r['requests'] > 0 and r['statuses'] == {'200': r['requests']} for r in reads)
print('\n## Leituras\n')
print(sum(r['requests'] for r in reads), 'respostas HTTP 200. CPU em segundos por mil respostas.')
table(['Cenário', 'Req/s Go', 'Req/s Core', 'Go ÷ Core', 'p95 Go ms', 'p95 Core ms', 'CPU Go', 'CPU Core'])


def series(app, route):
    result = [r for r in reads if r['app'] == app and r['endpoint'] == route]
    assert [r['trial'] for r in result] == list(range(4))
    return result


for route in ['static', 'jwt', 'access', 'raw', 'mapped', 'full', 'product', 'fresh', 'uncached']:
    other = {'fresh': 'access', 'uncached': 'full'}.get(route, route)
    a, b = series('go', route), series('core', other)
    assert {r['bytes_per_req'] for r in a} == {r['bytes_per_req'] for r in b}
    def medians(field):
        return [median(r[field] for r in g) for g in [a, b]]
    line(route, *medians('req_per_sec'), median(x['req_per_sec']/y['req_per_sec'] for x,y in zip(a,b)),
         *medians('p95_ms'), *medians('cpu_seconds_per_1000_req'))
