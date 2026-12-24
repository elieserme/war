"""Summarize equally sized interleaved small-sale blocks and separate probe runs."""
from collections import defaultdict
import json
from math import ceil
from pathlib import Path
from statistics import mean, median
import sys


def rows(path):
    data = [json.loads(line) for line in path.read_text().splitlines()]
    assert data[-1]["numbers"] == f"{data[-1]['orders']}|{data[-1]['orders']}|1|{data[-1]['orders']}", path
    return data[:-1]


def summarize(directory):
    groups = defaultdict(list)
    probes = defaultdict(list)
    for path in sorted(directory.glob("small-*.jsonl")):
        for row in rows(path):
            groups[row["registers"], row["mode"]].append(row)
    for path in sorted(directory.glob("probe-*.jsonl")):
        for row in rows(path):
            for key, times in row["sequences"].items():
                probes[row["items"], row["registers"], key].append(times)
    if not groups or not probes:
        raise ValueError("Expected small-*.jsonl and probe-*.jsonl results")
    for (active, mode), runs in sorted(groups.items()):
        baseline = groups[active, "before"]
        ms = sorted(t for row in runs for t in row["ms"])
        blocks = [t for row in runs for t in row["block_ms"]]
        reference = [t for row in baseline for t in row["block_ms"]]
        wins = sum(t < ref for t, ref in zip(blocks, reference, strict=True))
        print(active, mode, len(ms), round(median(ms), 2), round(ms[ceil(.95*len(ms))-1], 2),
              round(1000*len(ms)/sum(blocks), 2), round(100*(sum(reference)/sum(blocks)-1), 2),
              f"{wins}/{len(blocks)}", [r["sales_s"] for r in runs])
    for key, runs in sorted(probes.items()):
        assert len({row["samples"] for row in runs}) == 1
        print(*key, sum(row["samples"] for row in runs),
              *(round(mean(row[field] for row in runs), 3) for field in ("update_mean", "remaining_mean")))


if __name__ == "__main__":
    summarize(Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent)
