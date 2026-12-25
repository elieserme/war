"""Check the balanced runs and summarize request and PostgreSQL metrics."""
import json
from pathlib import Path
from statistics import median
import sys

versions = ['baseline', 'auto', 'batch-custom', 'batch-auto']
rows = list(map(json.loads, Path(sys.argv[1]).read_text().splitlines()))
assert len(rows) == 192
print('requests', sum(len(r['times']) for r in rows))
for size in (100, 1000, 10000, 100000):
    for term in ('pro', 'SKU000077', 'P1'):
        subset = [r for r in rows if r['size'] == size and r['term'] == term]
        assert [(r['trial'], r['strategy']) for r in subset] == [
            (trial, versions[(trial + offset) % 4]) for trial in range(4) for offset in (0, 1, 3, 2)]
        for r in subset:
            n = len(r['times'])
            assert n == r['pages'] and min(r['times']) > 0
            assert r['counts'] == (n if term == 'pro' or r['strategy'].startswith('batch') else 0)
            r['http'] = median(r['times'])
            r['count_ms'] = (r['planning'] + r['execution']) / n
        print(size, term)
        control = [r['http'] for r in subset if r['strategy'] == 'baseline']
        for version in versions:
            group = [r for r in subset if r['strategy'] == version]
            ratios = [r['http'] / base for r, base in zip(group, control)]
            print(version, 'HTTP %.3f count %.3f diff %+.1f%% wins %d plans %d/%d page %d/%d' % (
                median(r['http'] for r in group), median(r['count_ms'] for r in group),
                100 * (median(ratios) - 1), sum(v < 1 for v in ratios),
                *(sum(r[k] for r in group) for k in ('plans', 'counts', 'pagePlans', 'pages'))))

if len(sys.argv) > 2:
    load = list(map(json.loads, Path(sys.argv[2]).read_text().splitlines()))
    assert [(r['trial'], r['strategy']) for r in load] == [
        (trial, versions[(trial + offset) % 4]) for trial in range(4) for offset in (0, 1, 3, 2)]
    assert all(r['requests'] > 0 and r['statuses'] == {'200': r['requests']}
               and r['seconds'] >= 6 and r['endpoint'] == 'search' for r in load)
    print('HTTP 200', sum(r['requests'] for r in load))
    control = [r['req_per_sec'] for r in load if r['strategy'] == 'baseline']
    for version in versions:
        group = [r for r in load if r['strategy'] == version]
        ratios = [r['req_per_sec'] / base for r, base in zip(group, control)]
        print(version, 'req/s %.1f p95 %.2f CPU %.3f diff %+.1f%% wins %d' % (
            *(median(r[k] for r in group) for k in ('req_per_sec', 'p95_ms', 'cpu_seconds_per_1000_req')),
            100 * (median(ratios) - 1), sum(v > 1 for v in ratios)))
