"""Paired v1 workload, both APIs use fresh databases and the same app privileges."""
from pathlib import Path
import json
import sys
from time import perf_counter

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'ef'))
from compare import Client, expand_catalog, reads, sales, stats


def cycle(client, index):
    name = f'Label {index}'
    url = '/v1/brands'
    steps = []
    for verb, status, payload in [('POST', 201, {'name': name}), ('PUT', 204, {'name': name + 'B'}),
                                  ('DELETE', 204, None), ('POST', 200, None)]:
        start = perf_counter()
        client.http.request(verb, url, json.dumps(payload) if payload else None, client.headers)
        response = client.http.getresponse()
        data = response.read()
        steps.append((1000 * (perf_counter() - start), len(data)))
        if response.status != status:
            raise RuntimeError(f'{client.name} {verb} HTTP {response.status}')
        if status == 201:
            url += '/' + json.loads(data)['id']
        if verb == 'DELETE':
            url += '/restore'
        if status == 200:
            assert json.loads(data)['name'] == name.upper() + 'B'
    return steps


def catalog(clients):
    times = {c: [] for c in clients}
    for i in range(60):
        for c in (clients if i % 2 else reversed(clients)):
            steps = cycle(c, i)
            if i >= 10:
                times[c].append(steps)
    for c in clients:
        for label, steps in zip(['create', 'update', 'delete', 'restore'], zip(*times[c])):
            latency, lengths = zip(*steps)
            stats(c.name, 'brand-' + label, latency, sum(latency) / 1000, lengths)


class Candidate(Client):
    def paths(self):
        return {**super().paths(), 'report': 'reports/price-list?format=json',
                'brands': 'brands?size=20', 'units': 'units?size=20'}


clients = [Candidate('native', int(sys.argv[1])), Candidate('jit', int(sys.argv[2]))]
catalog(clients)
sales(clients, (1, 10, 50, 100))
reads(clients)
expand_catalog(clients)
sales(clients, (500,))
