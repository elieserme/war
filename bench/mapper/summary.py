"""Combine paired runs without averaging percentiles."""
from collections import defaultdict
from math import ceil
from pathlib import Path
from statistics import median
import json
import sys


def summarize(folder):
    groups = defaultdict(list)
    seeds = []
    for path in sorted(folder.glob("run-*.jsonl")):
        rows = [json.loads(line) for line in path.read_text().splitlines()]
        seeds.append(rows[0]["seed"])
        assert len([r for r in rows if "checks" in r]) == 1
        assert len({(r["scenario"], r["mode"]) for r in rows if "scenario" in r}) == 10
        for row in rows:
            if "scenario" in row:
                groups[row["scenario"], row["mode"]].append(row)
    assert seeds and seeds.count("direct") == seeds.count("mapper")
    for (scenario, mode), runs in sorted(groups.items()):
        times = sorted(t for row in runs for t in row["ms"])
        allocations = [a for row in runs for a in row["allocated"]]
        n = len(times)
        print(json.dumps(dict(scenario=scenario, mode=mode, samples=n,
                              p50=round(median(times), 3), p95=round(times[ceil(.95*n)-1], 3),
                              requests_s=round(1000*n/sum(times), 2),
                              bytes_per_request=median(allocations),
                              rates=[row["requests_s"] for row in runs])))


if __name__ == "__main__":
    summarize(Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent)
