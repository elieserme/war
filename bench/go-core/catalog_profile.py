"""Measure PostgreSQL on both binaries and internal spans on the instrumented Core."""
import gzip
import json
from pathlib import Path
from statistics import mean
import subprocess
import sys
from time import perf_counter_ns

from measure import Client

SAMPLES = 200


def sql(query):
    return subprocess.check_output(['psql', '-XAt', '-v', 'ON_ERROR_STOP=1', '-d', 'postgres',
                                    '-c', query], text=True)


def statements(database):
    if database not in ("previous", "core"):
        raise ValueError(database)
    # The server is disposable and receives requests from one client at a time.
    result = sql(f"""
        SELECT CASE WHEN query ILIKE '%membership_role%' THEN 'access'
                    WHEN query ILIKE '%select count(%' THEN 'count'
                    ELSE 'page' END,
               sum(calls), sum(plans), sum(total_plan_time), sum(total_exec_time)
        FROM pg_stat_statements
        WHERE userid = 'core_app'::regrole AND dbid = (SELECT oid FROM pg_database WHERE datname = '{database}')
          AND (query ILIKE '%membership_role%' OR query ILIKE '%from product%' OR query ILIKE '%from active_product%')
        GROUP BY 1
    """)
    stats = {}
    for line in result.splitlines():
        key, calls, plans, planning, execution = line.split('|')
        stats[key] = dict(calls=int(calls), plans=int(plans),
                          plan_us=float(planning) * 1000 / SAMPLES,
                          exec_us=float(execution) * 1000 / SAMPLES)
    return stats


def sample(client, path, size, total):
    start = perf_counter_ns()
    client.http.request('GET', '/v1/' + path, headers=client.headers)
    response = client.http.getresponse()
    body = response.read()
    if response.getheader('Content-Encoding') == 'gzip':
        body = gzip.decompress(body)
    elapsed = (perf_counter_ns() - start) / 1000
    assert response.status == 200
    data = json.loads(body)
    if size:
        assert len(data) == size and int(response.getheader('X-Total-Count')) == total
    else:
        assert data['id'] == client.products[0]
    values = {'http_us': elapsed, 'bytes': len(body)}
    if client.name == 'core':
        access, reader, count, mapping, writing = map(int, response.getheader('X-Catalog-Us').split(','))
        assert reader >= count and (count > 0) == ('?q=pro' in path)
        values.update(access_us=access, reader_us=reader, extra_count_us=count,
                      mapping_us=mapping, json_us=writing)
    return values


def profile(client, number, output):
    client.headers['Accept-Encoding'] = 'gzip'
    for endpoint, path, total in [
        ('products', 'products?size=20', 100),
        ('search', 'products?q=pro&size=20', 100),
        ('sku', 'products?q=P0001&size=20', 1),
        ('product', 'products/' + client.products[0], 0),
        ('categories', 'product-categories?size=20', 20),
    ]:
        size = min(total, 20)
        for _ in range(40):
            sample(client, path, size, total)
        sql('SELECT pg_stat_statements_reset()')
        rows = [sample(client, path, size, total) for _ in range(SAMPLES)]
        stats = statements(client.name)
        assert stats and all(item['calls'] == SAMPLES for item in stats.values()), stats
        values = {key: round(mean(r[key] for r in rows), 3) for key in rows[0]}
        print(json.dumps(dict(app=client.name, round=number, endpoint=endpoint, samples=SAMPLES,
                              sql=stats, **values)), file=output, flush=True)
        print(client.name, number, endpoint, values)


if __name__ == '__main__':
    folder, port_a, port_b, pid_a, pid_b = sys.argv[1:]
    clients = [Client('previous', port_a, pid_a), Client('core', port_b, pid_b)]
    with (Path(folder) / 'profile.jsonl').open('x') as output:
        for i in range(4):
            for client in clients[::(-1) ** i]:
                profile(client, i + 1, output)
