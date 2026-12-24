"""Aggregate validated cost and migration benchmarks."""
from collections import defaultdict
import json
from math import ceil
from pathlib import Path
from statistics import mean, median
import sys


def summarize(directory):
    groups = defaultdict(list)
    triggers = defaultdict(list)
    scenarios = ("planning", "triggers", "parents", "steady", "release")
    for scenario in scenarios:
        files = sorted(directory.glob(f"{scenario}-*.jsonl"))
        for path in files:
            rows = [json.loads(line) for line in path.read_text().splitlines()]
            check, = [r for r in rows if "orders" in r]
            n = check["orders"]
            assert check["numbers"] == f"{n}|{n}|1|{n}", path
            if scenario == "triggers":
                for row in rows:
                    if "table" in row:
                        triggers[row["table"]].append(row)
                continue
            if scenario == "release":
                version = rows[0]["scripts"][-1]
                assert version in ("0002_StockMovementAudit.sql", "0003_LiveParentChecks.sql"), path
            for row in rows:
                if "mode" in row:
                    mode = version if scenario == "release" else row["mode"]
                    groups[scenario, row["items"], row["registers"], mode].append(row)
    if not groups and not triggers:
        raise ValueError("No benchmark results found")
    for key, rows in sorted(groups.items()):
        ms = sorted(t for row in rows for t in row["ms"])
        duration = sum(sum(row["block_ms"]) for row in rows)
        out = dict(group=key, samples=len(ms), p50=median(ms), p95=ms[ceil(.95*len(ms))-1],
                   sales_s=round(1000*len(ms)/duration, 3))
        for phase in ["items", "move", "ensure"]:
            out[phase] = round(mean(r["sql"][phase][1] for r in rows), 4)
        if key[0] == "planning":
            out["plan_ms"] = round(mean(r["plan_ms"] for r in rows), 4)
            out["ensure_plan_ms"] = round(mean(r["sql"]["ensure"][4] for r in rows), 4)
        print(json.dumps(out))
    for table, rows in sorted(triggers.items()):
        times = {k: round(mean(r["triggers"][k][1] for r in rows), 3) for k in rows[0]["triggers"]}
        print(json.dumps(dict(table=table, ms=mean(r["ms"] for r in rows), triggers=times)))


if __name__ == "__main__":
    summarize(Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent)
