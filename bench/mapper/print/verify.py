"""Check Native AOT interceptors and summarize paired print measurements."""
import json
from math import ceil
from pathlib import Path
from statistics import median
import sys

work = Path(sys.argv[1])
versions = ('before', 'after')
for i, version in enumerate(versions):
    root = work / version / 'src/Decisao.Core.Api'
    generated, = (root / 'obj').rglob('Dapper.CodeAnalysis.DapperInterceptorGenerator/*.cs')
    code = generated.read_text()
    sites = [line for line in code.splitlines() if 'CompilerServices.InterceptsLocationAttribute(' in line]
    assert sum('/PrintParties.cs' in line for line in sites) == 4 * i
    if version == 'after':
        for name in ('Company', 'Store', 'Partner', 'Template'):
            assert 'ContractsEndpoints.Print' + name + '(' in code
            signature = f'GetCancellationToken(global::Decisao.Core.Api.Features.Contracts.ContractsEndpoints.{name}Key args)'
            assert signature in code
            assert 'return args.CancellationToken;' in code.split(signature, 1)[1].split('}', 1)[0]
    files = [p for p in root.rglob('*.cs') if not set(p.relative_to(root).parts) & {'bin', 'obj'}]
    print(version, len(files), sum(p.read_text().count('ExecuteReaderAsync(') for p in files),
          len(sites), (work / version / 'out/Decisao.Core.Api').stat().st_size)

runs = sys.argv[2:]
assert runs
data = [json.loads(line) for path in runs for line in Path(path).read_text().splitlines()]
assert len(data) == 64 * len(runs)
for case, saved in [('sale', 3), ('anonymous', 2), ('service', 3), ('purchase', 0)]:
    calls = []
    pairs = []
    for version in versions:
        rows = [r for r in data if r['name'] == case and r['version'] == version]
        assert [r['trial'] for r in rows] == list(range(1, 9)) * len(runs)
        count, = {r['calls'] for r in rows}
        calls.append(count)
        assert all(len(r['times']) == 30 and r['bytes'] > 0 for r in rows)
        times = sorted(t for r in rows for t in r['times'])
        pairs.append([median(r['times']) for r in rows])
        print(case, version, count, median(r['bytes'] for r in rows), round(median(times), 3),
              times[ceil(len(times)*.95)-1], round(1000*len(times)/sum(times), 2))
    assert calls[0] - calls[1] == saved
    print('lower p50 in', sum(y < x for x, y in zip(*pairs)), 'pairs')
