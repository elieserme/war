"""Run only via run.sh against synthetic sales databases."""
import itertools
import json
import os
import statistics
import subprocess
import sys
from math import ceil
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "sales"))
from run import prepare


def query(db, sql):
    return subprocess.check_output(["psql", "-XAt", "-v", "ON_ERROR_STOP=1",
                                    "-d", db, "-c", sql], text=True).strip()


def stats(db):
    values = query(db, """
        select sum(wal_bytes), sum(total_exec_time), sum(calls),
          (select count(*) from audit_logs),
          (select count(*) from audit_revision),
          (select count(*) from audit_record),
          pg_total_relation_size('audit_logs'),
          pg_total_relation_size('audit_record') + pg_total_relation_size('audit_revision'),
          sum(total_exec_time) filter (where query like 'insert into stock_movement %'),
          sum(total_exec_time) filter (where query like 'insert into public.audit_record %')
        from pg_stat_statements
        where dbid=(select oid from pg_database where datname=current_database())
          and userid='core_app'::regrole and toplevel
    """)
    names = 'wal_bytes exec_ms statements logs revisions records log_bytes revision_bytes movement_ms revision_ms'
    return dict(zip(names.split(), map(float, values.split('|')), strict=True))


def main():
    batch = sys.argv[1:] == ['batch']
    databases = ['baseline', 'batch'] if batch else ['baseline', 'composite', 'diagnostic']
    codecs = sys.argv[1:] == ['codecs']
    if codecs:
        databases = ['pglz', 'lz4']
    if (batch and os.getenv("REVERSE_BATCH") == "1") or (codecs and os.getenv("REVERSE_CODECS") == "1"):
        databases.reverse()
    clients = {db: prepare(port, int(os.environ['PGPORT']), db, 1, None)
               for port, db in enumerate(databases, 18421)}
    orders = list(itertools.permutations(clients))
    for size in (1, 10, 100, 500):
        for sell, _, _ in clients.values():
            for _ in range(5):
                sell(size)
        before = {db: stats(db) for db in clients}
        times = {db: [] for db in clients}
        for order in orders * (30 // len(orders)):
            for db in order:
                times[db].extend(clients[db][0](size)[0])
        after = {db: stats(db) for db in clients}
        for db, samples in times.items():
            n = len(samples)
            delta = {k: round((v - before[db][k]) / n, 3) for k, v in after[db].items()}
            if batch or codecs:
                assert delta['logs'] == 12 + 3 * size and delta['movement_ms'] > 0, delta
            total = clients[db][1]()
            print(json.dumps(dict(database=db, items=size, samples=n, total=total,
                                  p50_ms=round(statistics.median(samples), 3),
                                  p95_ms=round(sorted(samples)[ceil(.95*n)-1], 3),
                                  **delta, ms=[round(t, 3) for t in samples])), flush=True)
    for db, (_, _, connections) in clients.items():
        for connection, _ in connections:
            connection.close()
        checks = query(db, Path("bench/sales/verify.sql").read_text()).splitlines()
        assert checks[-2:] == ['21385|21385|0', '21385|0'], checks
        extra = {}
        if codecs:
            compression = query(db, """
                select coalesce(pg_column_compression(data),'plain'),count(*) from audit_record
                where entity_type='SalesOrder' group by 1 order by 1
            """)
            assert db in compression, compression
            extra["sale_compression"] = compression.splitlines()
        if batch or codecs:
            verified = query(db, """
                select count(*), count(distinct m.id), count(distinct l.id),
                       bool_and(l.new_values is not distinct from to_jsonb(m)
                         and l.old_values is null and l.user_id is not null and l.user_id = m.created_by)
                from stock_movement m
                left join audit_logs l on l.tenant_id=m.tenant_id and l.company_uuid=m.company_uuid
                  and l.entity_name='StockMovement' and l.entity_id=m.id::text and l.action='create'
                where m.tenant_id=public.core_tenant('12345678000195')
                  and m.company_uuid=public.core_company('12345678000195') and m.reason='sale'
            """)
            assert verified == '21385|21385|21385|t', verified
            extra["verified_movement_logs"] = 21385
        counts = query(db, """
            select entity_name, action, count(*) from audit_logs
            group by 1,2 order by 3 desc,1,2 limit 10
        """)
        print(json.dumps(dict(database=db, checks=checks, events=counts.splitlines(), **extra)), flush=True)


if __name__ == '__main__':
    main()
