"""Check the scope inventory and summarize end-to-end colors reads."""
import json
from math import ceil
from pathlib import Path
import re
from statistics import median
import sys

here = Path(__file__).parent
root = Path(sys.argv[1]) if len(sys.argv) > 1 else here
schema = (here / '../../core/src/Decisao.Core.Api/Migrations/0001_InitialCore.sql').read_text()
tables = {name: '    tenant_id uuid' in fields for name, fields in
          re.findall(r'CREATE TABLE public\.(\w+) \((.*?)\n\);', schema, re.S)}
sections = (here / 'SCOPE.md').read_text().split('## Cadastro')[1].split('## Outras tabelas')
for scoped, section in zip((True, False), sections):
    names = re.findall(r'`([a-z_]+)`', section)
    assert sorted(name for name in names if name != 'tenant_id') == sorted(t for t in tables if tables[t] == scoped)

modes = ('previous', 'ready', 'enabled')
cases = ('detail', 'list', 'count')
paths = sorted(root.glob('http-*.jsonl'))
assert paths
baseline = None
for path in paths:
    inventory, *rows = map(json.loads, path.read_text().splitlines())
    scoped = inventory.get('compareScoped', False)
    if baseline is None:
        baseline = scoped
        if inventory.get('includeUsers'):
            cases += ('users', 'member')
        samples = {(name, mode): [] for name in cases for mode in modes}
        print('previous RLS', 'enabled' if scoped else 'disabled')
    assert baseline == scoped
    assert inventory['tables'] == sorted(t for t in tables if tables[t])
    assert len(rows) == 27 * len(cases)
    for i, block in enumerate(rows):
        trial, pos = divmod(i, 3 * len(cases))
        assert block['round'] == trial + 1 and block['name'] == cases[pos % len(cases)]
        assert block['mode'] == modes[(trial + 1 + pos // len(cases)) % 3]
        assert len(block['samples']) == 20 and min(block['samples']) > 0
        samples[block['name'], block['mode']].extend(block['samples'])
for (name, mode), values in samples.items():
    print(name, mode, len(values), 'p50', round(median(values), 3),
          'p95', round(sorted(values)[ceil(.95 * len(values)) - 1], 3))
