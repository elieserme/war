"""Validate the paired catalog load runs and report HTTP latency and throughput."""
from itertools import product
import json
from math import ceil
from pathlib import Path
from statistics import median
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
routes = ("centerList", "centerDetail", "questionList", "questionDetail", "sync")
sizes, clients = (100, 2000), (1, 8, 32)
blocks = {}
for run in range(2):
    rows = list(map(json.loads, (root / f"run-{run}.jsonl").read_text().splitlines()))
    assert len(rows) == 24
    for size, round_id in product(sizes, range(2)):
        descending = run != round_id
        for enabled in ([True, False] if descending else [False, True]):
            for users in (reversed(clients) if descending else clients):
                row = rows.pop(0)
                assert row["reverse"] is bool(run) and row["enabled"] is enabled
                assert (row["size"], row["round"], row["clients"]) == (size, round_id, users)
                assert row["elapsed"] > 0 and row["db"]["calls"] >= 960
                assert set(row["times"]) == set(routes)
                assert all(len(times) == 192 and min(times) > 0 for times in row["times"].values())
                blocks[run, round_id, size, users, enabled] = row


def latency(values):
    times = sorted(values)
    return median(times), times[ceil(len(times) * .95) - 1], times[ceil(len(times) * .99) - 1]


def throughput(rows):
    return len(rows) * 960_000 / sum(row["elapsed"] for row in rows)


print("size clients RLS req/s p50 p95 p99 route_p95(centerList centerDetail questionList questionDetail sync) plans plan_ms/req exec_ms/req")
for size, users in product(sizes, clients):
    pair = []
    for enabled in (False, True):
        rows = [blocks[run, i, size, users, enabled] for run, i in product(range(2), repeat=2)]
        pair.append(rows)
        times = [t for row in rows for values in row["times"].values() for t in values]
        per_route = [latency(t for row in rows for t in row["times"][route])[1] for route in routes]
        print(size, users, "on" if enabled else "off", round(throughput(rows)),
              *(round(v, 3) for v in (*latency(times), *per_route)),
              sum(r["db"]["plans"] for r in rows),
              *(round(sum(r["db"][key] for r in rows) / len(times), 3) for key in ("plan", "exec")))
    print("paired throughput change (%)", [round(100 * (a["elapsed"] / b["elapsed"] - 1), 1)
                                            for a, b in zip(*pair)])
