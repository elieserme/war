"""Run against a disposable local Core instance. Output contains metrics only."""
import argparse
import csv
import io
import json
import math
import os
import statistics
from concurrent.futures import ThreadPoolExecutor
from datetime import timedelta
from http.client import HTTPConnection
from pathlib import Path
from time import perf_counter
from urllib.parse import urlencode

from seed import seed

SNAPSHOTS = ("price-list", "stock-position", "stock-valuation", "low-stock",
             "inventory-count-sheet", "aging", "cash-session")
PERIODS = ("stock-movements", "abc-curve", "sales", "sales-orders", "commissions",
           "service-orders", "financial-titles", "cash-flow", "dre")
REPORTS = SNAPSHOTS + PERIODS
TYPES = {"json": "application/json", "csv": "text/csv", "pdf": "application/pdf"}


def cases(today, session, count):
    for name in REPORTS:
        params = {"sales": {"groupBy": "product"},
                  "cash-session": {"sessionId": session},
                  "inventory-count-sheet": {"countId": count},
                  "aging": {"kind": "payable"},
                  "financial-titles": {"kind": "payable"}}.get(name, {})
        for days in ([0] if name in SNAPSHOTS else [30, 90, 365]):
            if days:
                params.update(dateFrom=today - timedelta(days=days - 1), dateTo=today)
            yield name, days, params.copy()


def fetch(client, token, path, fmt):
    start = perf_counter()
    client.request("GET", path, headers={"Authorization": "Bearer " + token})
    response = client.getresponse()
    body = response.read()
    ms = (perf_counter() - start) * 1000
    if response.status != 200 or response.headers.get_content_type() != TYPES[fmt]:
        raise RuntimeError(f"{path.split('?')[0]} {fmt}: HTTP {response.status}")
    if fmt == "pdf" and not (body.startswith(b"%PDF-") and body.rstrip().endswith(b"%%EOF")):
        raise ValueError("Invalid PDF")
    if fmt == "csv" and not body.startswith(b"\xef\xbb\xbf"):
        raise ValueError("Missing CSV BOM")
    return ms, body


def cpu_rss(pid):
    fields = Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()
    return (sum(map(int, fields[11:15])) / os.sysconf("SC_CLK_TCK"),
            int(fields[21]) * os.sysconf("SC_PAGE_SIZE") / 1048576)


def measure(pool, clients, args, token, path, fmt, samples):
    def batch(client):
        results = []
        for _ in range(samples // len(clients)):
            ms, body = fetch(client, token, path, fmt)
            results.append((ms, len(body)))
        return results

    for client in clients:
        fetch(client, token, path, fmt)
    before, _ = cpu_rss(args.pid)
    start = perf_counter()
    results = [pair for group in pool.map(batch, clients) for pair in group]
    elapsed = perf_counter() - start
    after, rss = cpu_rss(args.pid)
    times = sorted(t for t, _ in results)
    return dict(clients=len(clients), samples=samples, p50_ms=round(statistics.median(times), 3),
                p95_ms=round(times[math.ceil(.95 * samples) - 1], 3),
                rps=round(samples / elapsed, 2), bytes=round(statistics.mean(n for _, n in results)),
                cpu_ms_per_request=round(1000 * (after - before) / samples, 2),
                rss_end_mib=round(rss, 2))


def run(args, fixture):
    token, today, session, count = fixture
    clients = [HTTPConnection("127.0.0.1", args.port, timeout=90) for _ in range(4)]
    _, catalog = fetch(clients[0], token, "/v1/reports", "json")
    if sorted(r["id"] for r in json.loads(catalog)) != sorted(REPORTS):
        raise ValueError("Unexpected catalog")
    with ThreadPoolExecutor(4) as pool:
        for name, days, params in cases(today, session, count):
            for fmt in TYPES:
                path = f"/v1/reports/{name}?" + urlencode(dict(params, format=fmt))
                _, body = fetch(clients[0], token, path, fmt)
                if fmt == "json":
                    data = json.loads(body)
                    rows = len(data["rows"])
                    if data["report"] != name or not rows:
                        raise ValueError(f"Unexpected data for {name} ({days})")
                if fmt == "csv":
                    records = csv.reader(io.StringIO(body.decode("utf-8-sig")), delimiter=";")
                    if sum(1 for _ in records) != rows + 1:
                        raise ValueError(f"CSV mismatch for {name}")
                for concurrency in (1, 4):
                    stats = measure(pool, clients[:concurrency], args, token, path, fmt,
                                    20 if fmt == "pdf" else 80)
                    print(json.dumps(dict(report=name, days=days, format=fmt, rows=rows,
                                          **stats)), flush=True)
    for client in clients:
        client.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", required=True, type=int)
    parser.add_argument("--pid", required=True, type=int, help="Core PID on Linux")
    args = parser.parse_args()
    cpu_rss(args.pid)
    run(args, seed(args.port))
