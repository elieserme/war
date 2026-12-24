"""Measure authenticated HTTP requests against two local Native AOT builds."""
from http.client import HTTPConnection
from math import ceil
from pathlib import Path
from statistics import median
from time import perf_counter_ns
import json
import os
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "sales"))
from run import prepare


def query(sql):
    return subprocess.check_output(["psql", "-XAt", "-v", "ON_ERROR_STOP=1", "-c", sql], text=True).strip()


def main(modes):
    assert sorted(modes) == ["direct", "mapper"]
    sell, verify, connections = prepare(18432, int(os.environ["PGPORT"]), "mapper", 1, None)
    connections.append((HTTPConnection("127.0.0.1", 18433, timeout=90), connections[0][1]))
    product = query("""select id from product where tenant_id=public.core_tenant('12345678000195')
        and company_uuid=public.core_company('12345678000195') and deleted_at is null and sku='P0200'""")
    assert len(product) == 36

    def get(index, path):
        conn, auth = connections[index]
        start = perf_counter_ns()
        conn.request("GET", "/__bench/" + path, headers=auth)
        response = conn.getresponse()
        data = response.read()
        ms = (perf_counter_ns() - start) / 1e6
        if response.status != 200:
            raise RuntimeError(f"{modes[index]}: {path.split('?')[0]} HTTP {response.status}")
        return data, ms

    def allocated(index):
        return int(get(index, "alloc")[0])

    overhead = []
    for index in range(2):
        snapshots = [allocated(index) for _ in range(15)]
        overhead.append(median(b-a for a, b in zip(snapshots[3:], snapshots[4:])))
    print(json.dumps(dict(seed=modes[0], allocation_overhead=dict(zip(modes, overhead)))), flush=True)

    def measure(name, repetitions, path=None, count=None):
        expected = None
        if path:
            expected = get(0, path)[0]
            assert expected == get(1, path)[0], name
            rows = json.loads(expected)
            assert len(rows) == count and len({r["Id"] for r in rows}) == count, name
            if name == "product":
                assert rows[0]["Id"] == product and rows[0]["Price"] == 10
            elif name == "finance":
                assert all(r["Amount"] == 1000 and r["Account"] for r in rows)
            elif name == "report":
                assert all(r["Quantity"] > 0 and r["Warehouse"] for r in rows)
        results = [dict(ms=[], allocated=[]) for _ in modes]
        for block in range(11):
            for index in ([0, 1] if block % 2 == 0 else [1, 0]):
                group = results[index]
                start = allocated(index)
                for _ in range(repetitions if block else 3):
                    if path:
                        body, elapsed = get(index, path)
                        assert body == expected, name
                    else:
                        elapsed = sell(100, offset=index)[0][0]
                    if block:
                        group["ms"].append(round(elapsed, 6))
                delta = allocated(index) - start - overhead[index]
                if block:
                    group["allocated"].append(round(delta/repetitions))
        for mode, data in zip(modes, results):
            times = data["ms"]
            n = len(times)
            print(json.dumps(dict(scenario=name, mode=mode, samples=n, rows=count or 100,
                                  p50=round(median(times), 3), p95=round(sorted(times)[ceil(.95*n)-1], 3),
                                  requests_s=round(1000*n/sum(times), 2),
                                  bytes_per_request=median(data["allocated"]), **data)), flush=True)

    measure("sale", 5)
    assert verify() == 106000
    checks = query(Path("bench/sales/verify.sql").read_text()).splitlines()
    assert checks[:3] == ["106|106000.00|42400.00", "500|489400.0000", "106|106000.00"], checks
    assert checks[-2:] == ["10600|10600|0", "10600|0"], checks
    print(json.dumps(dict(checks=checks)), flush=True)
    measure("product", 30, "product?id=" + product, 1)
    measure("page", 25, "page", 100)
    measure("finance", 25, "finance", 100)
    measure("report", 3, "report", 10000)
    for conn, _ in connections:
        conn.close()


if __name__ == "__main__":
    main(sys.argv[1:])
