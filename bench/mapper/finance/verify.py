"""Check the generated finance mapping and summarize paired measurements."""
import json
from math import ceil
from pathlib import Path
from statistics import median
import sys

api = Path(sys.argv[1]) / 'src/Decisao.Core.Api'
generated, = (api / 'obj').rglob('Dapper.CodeAnalysis.DapperInterceptorGenerator/*.cs')
code = generated.read_text()
sites = [line for line in code.splitlines() if 'CompilerServices.InterceptsLocationAttribute(' in line]
for name, count in [('Installments', 0), ('Settlements', 0), ('ReverseTransaction', 1), ('SettlementPosting', 1)]:
    assert sum('/Finance/' + name + '.cs' in line for line in sites) == count, name
for name in ('ReversalSource', 'SettlementSource'):
    assert 'FinanceEndpoints.' + name + '(' in code
assert 'GetCancellationToken(global::Decisao.Core.Api.Features.Finance.FinanceEndpoints.FinanceKey args)' in code
assert 'return args.CancellationToken;' in code.split('GetCancellationToken(global::Decisao.Core.Api.Features.Finance.FinanceEndpoints.FinanceKey args)')[1].split('}', 1)[0]
print('Two interceptors and finance cancellation binding verified')
runs = sys.argv[2:]
assert runs
data = [json.loads(line) for path in runs for line in Path(path).read_text().splitlines()]
assert len(data) == 48 * len(runs)
for case in ('detail', 'list', 'cycle'):
    pairs = []
    for version in ('before', 'after'):
        rows = [r for r in data if r['name'] == case and r['version'] == version]
        assert [r['trial'] for r in rows] == list(range(1, 9)) * len(runs)
        assert all(len(r['times']) == (5 if case == 'cycle' else 30) and r['bytes'] > 0 for r in rows)
        durations = [pair for r in rows for pair in r['times']]
        assert all(len(p) == (2 if case == 'cycle' else 1) for p in durations)
        pairs.append([median(sum(pair) for pair in r['times']) for r in rows])
        print(case, version, 'bytes', median(r['bytes'] for r in rows))
        for label, values in [('combined', list(map(sum, durations)))] + (
                [('settle', [p[0] for p in durations]), ('reverse', [p[1] for p in durations])] if case == 'cycle' else []):
            print(label, len(values), round(median(values), 3), sorted(values)[ceil(.95*len(values))-1])
    print('lower median in', sum(y < x for x, y in zip(*pairs)), 'pairs')
