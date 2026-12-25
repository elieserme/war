"""Check the measured blocks and report medians across rounds."""
import json
from math import ceil
from pathlib import Path
from statistics import median, mean
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
def summarize_http(filename, repeat):
    rows = list(map(json.loads, (root/filename).read_text().splitlines()))
    assert len(rows) == (12 if repeat else 48)
    pools = [20, 40] if repeat else [10, 20, 32, 40]
    sequence = [0,1] if repeat else [0,1,3,2]
    for i, row in enumerate(rows):
        trial, pos = divmod(i, 2 if repeat else 12)
        assert row['round'] == trial
        assert row['clients'] == (64 if repeat else ([64,32,8] if trial % 2 else [8,32,64])[pos//4])
        assert row['pool'] == pools[(sequence[pos%len(pools)]+trial)%len(pools)]
        assert row['calls'] == row['db'][0] == row['db'][4] > 0
        assert row['elapsed'] >= (8000 if repeat else 3000) and row['pg'] > 0 and row['api'] > 0
        assert 0 < row['p50'] <= row['p95'] <= row['p99']
        for key in ['calls', 'api', 'pg', 'client']:
            row[key] *= 1000/row['elapsed']
    print(filename, 'HTTP calls', sum(r['db'][0] for r in rows))
    print('clients pool req/s p50 p95 p99 API-cores PG-cores client-cores min-rps max-rps')
    for clients in sorted({r['clients'] for r in rows}):
        for pool in pools:
            block = [r for r in rows if r['pool'] == pool and r['clients'] == clients]
            speeds = [r['calls'] for r in block]
            print(clients, pool, *(round(median(r[k] for r in block), 3)
                  for k in ['calls','p50','p95','p99','api','pg','client']), round(min(speeds)), round(max(speeds)))
    if repeat:
        for i in range(6):
            small, large = sorted(rows[2*i:2*i+2], key=lambda r: r['pool'])
            print('pair', i+1, 'change % (req/s, p95)', *(round(100*(large[k]/small[k]-1), 2) for k in ['calls','p95']))


summarize_http('pool.jsonl', False)
summarize_http('repeat.jsonl', True)


def walk(plan):
    yield plan
    for child in plan.get('Plans', []):
        yield from walk(child)

probes = list(map(json.loads, (root/'queries.jsonl').read_text().splitlines()))
assert len(probes) == 40
for i, r in enumerate(probes[:36]):
    trial, pos = divmod(i, 6)
    assert r['round'] == trial and r['clients'] == [1,8,32][(trial+pos//2)%3]
    assert r['access'] == (trial%2 == pos%2)
    assert len(r['times']) == 384 and all(p >= 0 and q > 0 for p,q in r['times'])
    assert r['execution'] > 0 and r['planning'] >= 0
print('clients query pool-p50 pool-p95 first-p50 first-p95 first-mean plans plan-mean exec-mean (us)')
for clients in [1,8,32]:
    for access in [False, True]:
        selected = [r for r in probes[:36] if r['clients']==clients and r['access']==access]
        pool, first = zip(*(sample for r in selected for sample in r['times']))
        assert len(first) == 2304
        print(clients, 'membership' if access else 'ping',
              *(round(v, 2) for s in [pool,first] for v in (median(s),sorted(s)[ceil(.95*len(s))-1])),
              round(mean(first),2), sum(r['plans'] for r in selected),
              *(round(sum(r[k] for r in selected)*1000/len(first),2) for k in ['planning','execution']))
for i, r in enumerate(probes[36:]):
    assert r['scaled'] == (i>=2) and r['mode'] == ['force_generic_plan','force_custom_plan'][i%2]
    assert r['plan']['Actual Rows'] == 1 and r['counts'][0] == (3004 if r['scaled'] else 4)
    print(r['mode'], r['counts'], 'hits', r['plan']['Shared Hit Blocks'], 'reads', r['plan']['Shared Read Blocks'])
    for n in walk(r['plan']):
        if 'Relation Name' in n or 'Index Name' in n:
            print(' ', n.get('Relation Name',''), n['Node Type'], n.get('Index Name',''), n['Actual Rows'], 'x', n['Actual Loops'])
