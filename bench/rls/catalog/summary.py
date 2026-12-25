"""Summarize interleaved HTTP latency samples for catalog policies."""
from math import ceil
from pathlib import Path
from statistics import median
import json
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
routes = ("cost-centers/list", "cost-centers/detail", "service-order-questions/list", "service-order-questions/detail", "sync")
if root.name == "contracts":
    routes = ("list", "detail", "print")
if root.name == "brands":
    routes = ("full", "partial", "detail", "sync")
modes = ("previous", "ready", "enabled")
samples = {(route, mode): [] for route in routes for mode in modes}
files = sorted(root.glob("http-*.jsonl"))
assert files
for path in files:
    rows = list(map(json.loads, path.read_text().splitlines()))
    assert len(rows) == 9 * len(routes) * len(modes)
    for i, row in enumerate(rows):
        cycle, pos = divmod(i, len(routes) * len(modes))
        step, index = divmod(pos, len(routes))
        assert row["round"] == cycle + 1 and row["route"] == routes[index]
        assert row["mode"] == modes[(cycle + 1 + step) % len(modes)]
        assert len(row["samples"]) == 10 and min(row["samples"]) > 0
        samples[row["route"], row["mode"]].extend(row["samples"])
for (route, mode), values in samples.items():
    print(route, mode, len(values), round(median(values), 3), sorted(values)[ceil(.95 * len(values)) - 1])
