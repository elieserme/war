"""Compare the real HTTP stacks and the stages of a completed sale."""
import json
from pathlib import Path
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'go-core'))
from measure import Client, EMAIL, PASSWORD


class Timed(Client):
    def call(self, path, **params):
        if path == 'sales-orders' and params:
            receive = self.http.getresponse
            def capture():
                response = receive()
                self.steps = list(map(int, response.getheader('X-Steps').split(',')))
                assert len(self.steps) == 8
                return response
            self.http.getresponse = capture
            try:
                return super().call(path, **params)
            finally:
                self.http.getresponse = receive
        return super().call(path, **params)

    def request(self, path):
        self.http.request('GET', '/' + path, headers=self.headers)
        resp = self.http.getresponse()
        return resp.status, resp.read()

    def preflight(self):
        item = self.products[0]
        status, data = self.request('v1/products/' + item)
        assert status == 200 and json.loads(data)['id'] == item
        for route in cases(self):
            if route == 'product':
                continue
            path = 'bench/' + route
            expected = b'{"ok":true}'
            if route in ('full', 'uncached', 'raw', 'mapped'):
                path += '/' + item
                expected = data if route in ('full', 'uncached') else b'P0000'
            status, body = self.request(path)
            print(self.name, route, status, len(body))
            assert status == 200 and body == expected, route

    def block_test(self):
        # Only the synthetic account in the disposable database seeded by this process.
        self.http.close()
        product = 'v1/products/' + self.products[0]
        assert self.request(product)[0] == 200
        sql = "update public.custom_user set blocked_at=now() where email='bench@example.test' returning 1"
        assert self.name in ('go', 'core')
        updated = subprocess.check_output(['psql', '-XqAt', '-v', 'ON_ERROR_STOP=1', '-d', self.name,
                                           '-c', sql], text=True)
        assert updated.strip() == '1'
        status = self.request(product)[0]
        fresh = self.request('bench/fresh' if self.name == 'go' else 'bench/access')[0]
        emit('block', dict(app=self.name, product=status, rechecked=fresh))
        print(self.name, 'blocked', status, fresh)


def cases(c):
    return ['static', 'jwt', 'access', 'raw', 'mapped', 'full', 'product'] + (
        ['fresh', 'uncached'] if c.name == 'go' else [])


def emit(name, row):
    with (out / (name + '.jsonl')).open('a') as file:
        print(json.dumps(row), file=file)


def write(c, trial):
    c.http.close()
    c.verify()
    for _ in range(50):
        start = time.perf_counter_ns()
        c.sale()
        elapsed = (time.perf_counter_ns() - start) / 1000
        emit('sales', dict(app=c.name, trial=trial, steps=c.steps, http_us=elapsed))
    c.verify()


def read(c, trial):
    tmp = out / f'{c.name}-{trial}.tmp'
    subprocess.run([load, '-url', f'http://127.0.0.1:{c.port}', '-pid', c.pid, '-email', EMAIL,
                    '-password', PASSWORD, '-c', '8', '-time', '2s', '-endpoints', ','.join(cases(c)),
                    '-out', tmp], check=True)
    rows = list(map(json.loads, tmp.read_text().splitlines()))
    assert [r['endpoint'] for r in rows] == cases(c)
    for row in rows:
        assert row['requests'] > 0 and row['statuses'] == {'200': row['requests']}
        del row['url']
        emit('reads', dict(app=c.name, trial=trial, **row))
    tmp.unlink()


phase, ref, load, folder, port_a, port_b, pid_a, pid_b = sys.argv[1:]
assert ref == 'go' and phase in ('reads', 'writes')
out = Path(folder)
clients = [Timed(ref, port_a, pid_a), Timed('core', port_b, pid_b)]
for c in clients:
    c.preflight()
    if phase == 'writes':
        for _ in range(10):
            c.sale()
for i in range(4):
    for c in clients[::(-1)**i]:
        (read if phase == 'reads' else write)(c, i)
for c in clients:
    if phase == 'reads':
        c.block_test()
    else:
        assert len(c.ids) == 310
