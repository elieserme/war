"""Validate and summarize membership samples in microseconds per request."""
from pathlib import Path
from statistics import mean, median
from math import ceil, isfinite
import json
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
files = sorted(root.glob("membership-*.jsonl"))
assert files
profiles = ["owner", "seller", "multi"]
levels = [1, 8, 32]
counts = {}
blocks = []
for path in files:
    rows = list(map(json.loads, path.read_text().splitlines()))
    assert len(rows) == 27
    for i, row in enumerate(rows):
        trial, position = divmod(i, 9)
        c, p = divmod(position, 3)
        profile = profiles[(p + c + 2 * trial) % 3]
        assert row["round"] == trial and row["profile"] == profile
        assert row["concurrency"] == levels[(c + trial) % 3]
        assert counts.setdefault(profile, row["counts"]) == row["counts"]
        roles, raw, distinct, stores = row["counts"]
        assert (roles, stores) == ((3, 2) if profile == "multi" else (1, 0))
        assert raw >= distinct >= 0
        calls, plans, planning, execution, returned = row["db"]
        assert len(row["reads"]) == calls == returned == 96
        assert plans >= 0 and planning >= 0 and execution > 0
        for read in row["reads"]:
            assert len(read) == 8 and all(isfinite(x) and x >= 0 for x in read)
            assert 0 < sum(read[:7]) <= read[7]
    blocks.extend(rows)

print("roles, permission codes, distinct codes, stores", counts)
for level in levels:
    print("clients", level)
    for profile in profiles + ["all"]:
        group = [r for r in blocks if r["concurrency"] == level and profile in ("all", r["profile"])]
        reads = [x for r in group for x in r["reads"]]
        calls, plans, planning, execution, _ = map(sum, zip(*(r["db"] for r in group)))
        assert calls == len(reads)
        print(profile, calls, "calls", plans, "plans; plan/exec us", round(planning*1000/calls, 3), round(execution*1000/calls, 3))
        phases = dict(zip(["pool", "command", "first", "fields", "arrays", "hash", "cleanup", "HTTP"], zip(*reads)))
        phases["mapping"] = [sum(r[3:6]) for r in reads]
        phases["total"] = [sum(r[:7]) for r in reads]
        print("phase          mean       p50       p95    share %")
        for name, values in phases.items():
            p95 = sorted(values)[ceil(.95 * len(values)) - 1]
            share = f'{100 * sum(values) / sum(phases["total"]):.2f}' if name != "HTTP" else "-"
            print(f"{name:9} {mean(values):9.3f} {median(values):9.3f} {p95:9.3f} {share:>9}")
