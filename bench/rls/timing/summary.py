"""Summarize instrumented color reads. All durations are in milliseconds."""
import json
from math import ceil, isfinite
from pathlib import Path
from statistics import mean, median
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
paths = sorted(root.glob("timing-*.jsonl"))
assert paths
blocks = []
for path in paths:
    rows = list(map(json.loads, path.read_text().splitlines()))
    assert len(rows) == 12
    for i, row in enumerate(rows):
        assert row["round"] == i // 2 and row["enabled"] == (i % 4 in (1, 2))
        assert len(row["reads"]) == 60 and len(row["pings"]) == 20
        assert set(row["db"]) == {"membership", "scope", "color"}
        for name, stats in {**row["db"], "ping": row["pingDb"]}.items():
            calls, plans, planning, execution, returned = stats
            assert calls == returned == (20 if name == "ping" else 60)
            assert plans >= 0 and planning >= 0 and execution > 0
        assert all(isfinite(x) and x > 0 for x in row["pings"])
        for read in row["reads"]:
            assert len(read) == 5 and all(isfinite(x) and x >= 0 for x in read)
            assert read[-1] >= sum(read[:4])
    for enabled in [False, True]:
        subset = [b for b in rows if b["enabled"] == enabled]
        print(path.name, "RLS", enabled, "HTTP p50", round(median(t[4] for b in subset for t in b["reads"]), 4),
              "color exec/call", round(mean(b["db"]["color"][3] / 60 for b in subset), 6))
    blocks.extend(rows)

first = [r["first"] for r in blocks if "first" in r]
assert len(first) == len(paths)
print("First use with RLS disabled, mean planning and execution per call")
for name in ["membership", "scope", "color"]:
    stats = [r["db"][name] for r in first]
    assert all(calls == plans == returned == 1 and planning > 0 for calls, plans, planning, _, returned in stats)
    print(name, round(mean(s[2] for s in stats), 6), round(mean(s[3] for s in stats), 6))

for enabled in [False, True]:
    selected = [r for r in blocks if r["enabled"] == enabled]
    reads = [x for r in selected for x in r["reads"]]
    pings = [x for r in selected for x in r["pings"]]
    print("RLS", enabled, "reads", len(reads), "pings", len(pings))
    parts = dict(zip(["jwt", "membership", "require", "detail", "http"], zip(*reads)))
    parts["auth"] = [sum(x[:3]) for x in reads]
    parts["other"] = [x[4] - sum(x[:4]) for x in reads]
    parts["ping"] = pings
    print("phase             mean      p50      p95")
    for name, values in parts.items():
        p95 = sorted(values)[ceil(.95 * len(values)) - 1]
        print(f"{name:14} {mean(values):8.5f} {median(values):8.5f} {p95:8.5f}")
    print("SQL            calls  plans   plan/call   exec/call")
    server = {}
    for name in ["membership", "scope", "color", "ping"]:
        stats = [r["pingDb"] if name == "ping" else r["db"][name] for r in selected]
        calls, plans, planning, execution, _ = map(sum, zip(*stats))
        server[name] = (planning + execution) / calls
        print(f"{name:14} {calls:5} {plans:6} {planning/calls:11.6f} {execution/calls:11.6f}")
    print("mean residual including communication")
    for name, queries in [("membership", ["membership"]), ("detail", ["scope", "color"]), ("ping", ["ping"])]:
        print(name, round(mean(parts[name]) - sum(server[q] for q in queries), 6))
    print("auth % of HTTP time", round(100 * sum(parts["auth"]) / sum(parts["http"]), 2))
