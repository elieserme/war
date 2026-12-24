"""Loopback sales on isolated benchmark builds sharing one synthetic store."""
from concurrent.futures import ThreadPoolExecutor
from http.client import HTTPConnection
from math import ceil
from pathlib import Path
import json
import os
import statistics
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from run import prepare


def query(sql):
    return subprocess.check_output(["psql", "-XAt", "-v", "ON_ERROR_STOP=1", "-c", sql], text=True).strip()


def stats():
    rows = query("""
        select
          case when query like 'insert into sales_order_item %' then 'items'
               when query like 'insert into stock_balance %' then 'ensure'
               when query like 'update stock_balance%' then 'update'
               when query like 'update document_sequence%' then 'number'
               when query like 'select b.id,%from stock_balance b%for update%' then 'lock'
               when query like 'insert into stock_movement %' then 'move'
               else 'other' end as phase,
          sum(calls),sum(total_exec_time),sum(wal_bytes),sum(plans),sum(total_plan_time)
        from pg_stat_statements
        where dbid=(select oid from pg_database where datname=current_database())
          and userid='core_app'::regrole and toplevel group by 1
    """)
    return {key: list(map(float, nums)) for key, *nums in (row.split('|') for row in rows.splitlines())}


def main(pool):
    sell, verify, connections = prepare(18428, int(os.environ["PGPORT"]), "options", 4, pool)
    native = os.getenv("NATIVE_BENCH") == "1"
    modes = os.environ["BENCH_MODES"].split() if native else ["base", "items", "balances", "combined"]
    for port in range(18429, 18428 + len(modes)):
        for _, auth in connections[:4]:
            connections.append((HTTPConnection("127.0.0.1", port, timeout=90), auth))
    orders = 0
    lines = 0

    scenario = os.environ.get("SCENARIO", "single")
    parents = scenario in ("parents", "steady")
    if parents:
        variants_sql = {
            "dynamic": query("select pg_get_functiondef('public.core_live_parent()'::regprocedure)"),
            "fixed": Path("bench/sales/options/fixed-parents.sql").read_text(),
        }
    planning = scenario == "planning"
    width = 5 if planning else 3
    probe = scenario == "probe"
    if probe:
        timing_query = Path("bench/sales/options/sequence-times.sql").read_text()

    def measure(size, active, variants, reps, blocks=4):
        nonlocal orders, lines
        data = {name: dict(ms=[], duration=0, blocks=[], sql={}) for name in variants}
        for trial in range(blocks + 1):
            order = variants if trial % 2 else list(reversed(variants))
            if native:
                offset = trial % len(variants)
                order = variants[offset:] + variants[:offset]
                if os.getenv("REVERSE_SEQUENCE") == "1":
                    order.reverse()
            for name in order:
                group = data[name]
                if scenario == "parents":
                    query(variants_sql[name])
                if probe and trial == 1:
                    query("truncate public.sequence_probe")
                elapsed_before = group["duration"]
                start = stats()
                for _ in range(reps if trial else 3):
                    times, duration = sell(size, offset=modes.index("final" if parents else name)*4, active=active)
                    orders += active
                    lines += active * size
                    if trial:
                        group["ms"].extend(times)
                        group["duration"] += duration
                if not trial:
                    continue
                group["blocks"].append(round(group["duration"] - elapsed_before, 3))
                for key, end in stats().items():
                    old = start.get(key, [0]*width)
                    totals = group["sql"].setdefault(key, [0]*width)
                    for i in range(width):
                        totals[i] += end[i] - old[i]
        revenue = verify()
        assert revenue == lines * 10
        for name, group in data.items():
            samples = group["ms"]
            n = len(samples)
            counters = {k: [round(v/n, 3) for v in values] for k, values in group["sql"].items()}
            assert counters['items'][0] == (size if native or name in ('base', 'balances') else ceil(size/64))
            extra = dict(block_ms=group["blocks"]) if planning or parents or scenario in ("small", "release") else {}
            if planning:
                extra["seed"] = modes[0]
                extra["plan_ms"] = round(sum(values[4] for values in group["sql"].values()) / n, 4)
            if probe:
                sequences = json.loads(query(timing_query))
                assert set(sequences) == {"sales_order", "financial_title"}, sequences
                for seq in sequences.values():
                    assert seq["samples"] == seq["transactions"] == seq["commits"] == seq["pairs"] == n, seq
                extra["sequences"] = sequences
            print(json.dumps(dict(**extra, mode=name, registers=active, items=size, samples=n,
                                  p50=round(statistics.median(samples), 3),
                                  p95=round(sorted(samples)[ceil(.95*n)-1], 3),
                                  sales_s=round(1000*n/group['duration'], 2),
                                  calls=round(sum(c[0] for c in counters.values()), 2),
                                  sql=counters, ms=[round(t, 3) for t in samples])), flush=True)

    if scenario == "release" and native:
        applied = query("select scriptname from dbup.schema_versions order by schemaversionsid").splitlines()
        print(json.dumps(dict(scripts=applied)), flush=True)
        for size, reps in [(1, 10), (100, 3)]:
            for active in (1, 4):
                measure(size, active, ["final"], reps, blocks=6)
        query(Path("bench/sales/options/check-parents.sql").read_text())
    elif scenario == "steady" and native:
        name = os.environ["PARENT_MODE"]
        query(variants_sql[name])
        for active in (1, 4):
            measure(1, active, [name], 12, blocks=12)
    elif parents and native:
        for size, reps in [(1, 8), (100, 3)]:
            for active in (1, 4):
                measure(size, active, ["dynamic", "fixed"], reps, blocks=6)
        for definition in variants_sql.values():
            query(definition)
            query(Path("bench/sales/options/check-parents.sql").read_text())
        query(variants_sql["dynamic"])
    elif planning and native:
        assert query("show pg_stat_statements.track_planning") == "on"
        measure(1, 1, ["before", "number", "final"], 12, blocks=12)
    elif scenario == "triggers" and native:
        # Enable only after synthetic provisioning and only on this disposable cluster.
        query("alter system set auto_explain.log_min_duration = 0")
        assert query("select pg_reload_conf()") == "t"
        import time
        time.sleep(0.5)
        measure(100, 1, ["final"], 2)
    elif scenario == "small" and native:
        # 999 sales including warm-up, against 1,000 units of the first product.
        for active, reps in [(1, 12), (2, 3), (4, 2)]:
            measure(1, active, modes, reps, blocks=12)
    elif probe and native:
        for size in (1, 100):
            for active in (1, 2, 4):
                measure(size, active, ["final"], 8 if size == 1 else 4)
    elif scenario == "single":
        for size in (1, 10, 100, 500):
            measure(size, 1, modes, 5 if size < 500 else 3)
    elif scenario == "concurrent":
        import tempfile
        with tempfile.TemporaryFile() as samples:
            monitor = subprocess.Popen(["psql", "-XqAt", "-f", "bench/sales/options/waits.sql"], stdout=samples)
            try:
                for active in (1, 2, 4):
                    for size in (1, 100):
                        measure(size, active, modes if native else ["base", "combined"], 4)
                if native:
                    measure(500, 1, modes, 3)
            finally:
                monitor.terminate()
                monitor.wait()
            samples.seek(0)
            from collections import Counter
            print(json.dumps(dict(waits=Counter(line.decode().strip() for line in samples if b"|" in line))), flush=True)
    else:
        raise ValueError("Unknown scenario")
    checks = query(Path("bench/sales/verify.sql").read_text()).splitlines()
    assert checks[-2:] == [f"{lines}|{lines}|0", f"{lines}|0"], checks
    assert checks[0] == f"{orders}|{lines*10}.00|{lines*4}.00", checks
    assert checks[1] == f"500|{500000-lines}.0000", checks
    assert checks[2] == f"{orders}|{lines*10}.00", checks
    numbers = query("select count(*),count(distinct number),min(number),max(number) from sales_order "
                    "where tenant_id=public.core_tenant('12345678000195') "
                    "and company_uuid=public.core_company('12345678000195')")
    assert numbers == f"{orders}|{orders}|1|{orders}", numbers
    print(json.dumps(dict(numbers=numbers, orders=orders, lines=lines, checks=checks)), flush=True)
    for conn, _ in connections:
        conn.close()


if __name__ == "__main__":
    with ThreadPoolExecutor(max_workers=4) as workers:
        main(workers)
