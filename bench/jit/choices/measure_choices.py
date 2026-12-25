"""Paired HTTP, CPU and SQL measurements on a dedicated local cluster."""
import json
import os
from pathlib import Path
import re
import socket
import subprocess as sp
import sys
import time
from urllib.request import urlopen
from urllib.error import URLError

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'go-core'))
from measure import Client, EMAIL, PASSWORD, measure_writes

work, native, pooled, load = map(lambda s: Path(s).resolve(), sys.argv[1:])
out = work / 'results'
phase = os.environ['PHASE']
assert phase in ('reads', 'profile')
out.mkdir(exist_ok=True)
assert not (out / (phase + '.jsonl')).exists()
if phase == 'profile':
    assert not (out / 'writes.jsonl').exists()
direct = work / 'direct/out/Decisao.Core.Api'
binaries = dict(native=native, dapper=work / 'dapper/out/Decisao.Core.Api', pooled=pooled,
                direct=direct, shared=direct)
processes = []
cases = 'products,product,categories,search'
port = os.environ['PGPORT']


def sql(q, db='postgres'):
    return sp.check_output(['psql', '-XqAt', '-v', 'ON_ERROR_STOP=1', '-d', db, '-c', q], text=True)


def start(name, binary):
    sp.run(['createdb', name], check=True)
    sp.run(['psql', '-Xq', '-v', 'ON_ERROR_STOP=1', '-d', name, '-f', 'core/docker/local-access.sql'], check=True)
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        http = str(sock.getsockname()[1])
    admin = f"Host=127.0.0.1;Port={port};Database={name};Username=postgres;Password={os.environ['PGPASSWORD']}"
    env = dict(os.environ, PORT=http, DATABASE_URL=f'postgres://core_app:core_local@127.0.0.1:{port}/{name}',
               CORE_MIGRATIONS_CONNECTION=admin, TRIAL_SHARED=str(int(name == 'shared')))
    with (work / (name + '.log')).open('w') as log:
        proc = sp.Popen([binary], cwd=binary.parent, env=env, stdout=log, stderr=sp.STDOUT)
    processes.append(proc)
    for _ in range(120):
        assert proc.poll() is None, name
        try:
            with urlopen(f'http://127.0.0.1:{http}/health/ready', timeout=2):
                return Client(name, http, str(proc.pid))
        except URLError:
            time.sleep(.3)
    raise RuntimeError(name)


def emit(file, row):
    with (out / file).open('a') as stream:
        print(json.dumps(row), file=stream)


def read(c, trial):
    path = work / f'{trial}-{c.name}.jsonl'
    sp.run([load, '-url', f'http://127.0.0.1:{c.port}', '-pid', c.pid, '-email', EMAIL,
            '-password', PASSWORD, '-c', '8', '-time', '2s', '-endpoints', cases, '-out', path], check=True)
    rows = list(map(json.loads, path.read_text().splitlines()))
    assert [r['endpoint'] for r in rows] == cases.split(',')
    for r in rows:
        assert r['requests'] > 0 and r['statuses'] == {'200': r['requests']}
        r.pop('url')
        emit('reads.jsonl', dict(app=c.name, trial=trial, **r))


def profile(c, endpoint, path):
    for _ in range(20):
        c.call(path)
    sql('select pg_stat_statements_reset()')
    start = time.perf_counter_ns()
    for _ in range(100):
        c.call(path)
    elapsed = (time.perf_counter_ns() - start) / 100000
    lines = sql(f"""
        select case when query ilike '%membership_role%' then 'access'
                    when query ilike '%count(%' then 'count'
                    when query ilike '%product%' then 'rows' else 'other' end,
               sum(calls), sum(total_plan_time)*10, sum(total_exec_time)*10
        from pg_stat_statements
        where userid='core_app'::regrole and dbid=(select oid from pg_database where datname='{c.name}')
        group by 1
    """)
    stats = {}
    for line in lines.splitlines():
        kind, calls, plan, execute = line.split('|')
        stats[kind] = dict(calls=int(calls), plan_us=round(float(plan), 3), exec_us=round(float(execute), 3))
    assert stats['access']['calls'] == 100, stats
    emit('profile.jsonl', dict(app=c.name, endpoint=endpoint, samples=100, http_us=round(elapsed, 2), sql=stats))


def snapshot(c):
    results = []
    for path, total in [('products?size=20', 100), ('products?page=5&size=20', 100),
                        ('products/' + c.products[0], None), ('product-categories?size=20', 20)]:
        c.http.request('GET', '/v1/' + path, headers=c.headers)
        response = c.http.getresponse()
        body = response.read().decode()
        assert response.status == 200
        if total:
            assert int(response.getheader('X-Total-Count')) == total
        results.append(re.sub(r'[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}', 'id', body))
    return results


try:
    clients = [start(name, binary) for name, binary in binaries.items()]
    expected = snapshot(clients[0])
    for client in clients[1:]:
        assert snapshot(client) == expected, client.name
    print('Catalog responses matched')
    for trial in range(5 if phase == 'reads' else 0):
        for c in clients[trial:] + clients[:trial]:
            print('trial', trial, c.name)
            read(c, trial)
    if phase == 'reads':
        sys.exit(0)
    for c in clients:
        c.http.close()
        profile(c, 'product', 'products/' + c.products[0])
        profile(c, 'products', 'products?size=20')
        profile(c, 'categories', 'product-categories?size=20')
    # Both specialized variants change GET handlers only.
    for c in clients[:3]:
        c.http.close()
        for _ in range(10):
            c.sale()
    for i in range(4):
        for c in clients[:3][::(-1) ** i]:
            measure_writes(c, out, i + 1)
finally:
    for proc in processes:
        proc.terminate()
    for proc in processes:
        proc.wait(timeout=30)
