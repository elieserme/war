"""Check every block, then separate startup costs from warmed HTTP/API/SQL samples."""
import json
from math import ceil
from pathlib import Path
from statistics import median
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
routes = ("cost-centers/list", "cost-centers/detail", "service-order-questions/list",
          "service-order-questions/detail", "sync", "control")
modes = ("previous", "ready", "enabled")


def load(folder):
    for i in range(1, 5):
        rows = list(map(json.loads, (folder / f"run-{i}.jsonl").read_text().splitlines()))
        assert len(rows) == 4 * len(modes) * len(routes)
        seen = set()
        for row in rows:
            assert row["reverse"] == (i in (2, 3))
            assert row["round"] in range(4) and row["mode"] in modes and row["route"] in routes
            assert len(row["samples"]) == 50 and min(row["samples"]) > 0
            assert row["db"]["calls"] >= 50 and row["db"]["plans"] >= 0
            assert ("apiMs" in row) == (folder.name == "balanced")
            scoped = row["route"] == "control" or row["mode"] != "previous"
            assert row["db"]["scopeCalls"] == (50 if scoped else 0)
            if "apiMs" in row:
                assert row["apiMs"] > 0
            seen.add((row["round"], row["mode"], row["route"]))
        assert len(seen) == len(rows)
        yield rows


for name in ("asymmetric", "balanced"):
    runs = list(load(root / name))
    print(name, "first 50 measured requests per binary, after 12 warmups")
    for route in ("cost-centers/list", "sync"):
        for previous in (True, False):
            blocks = [next(r for r in run if (r["mode"] == "previous") == previous and r["route"] == route)
                      for run in runs]
            print(route, "old" if previous else "new", "plans", [r["db"]["plans"] for r in blocks],
                  "plan ms/request", round(sum(r["db"]["plan"] for r in blocks) / 200, 3))
    for route in routes:
        medians = [{mode: median(x for r in run if r["round"] and r["route"] == route and r["mode"] == mode
                                for x in r["samples"]) for mode in modes} for run in runs]
        print(route, "paired p50 deltas (ms): ready - previous, enabled - ready",
              [(round(m["ready"] - m["previous"], 3), round(m["enabled"] - m["ready"], 3)) for m in medians])
    print(name, "rounds 1-3: route mode n p50 p95 mean api plan exec scope-exec plans")
    for route in routes:
        for mode in modes:
            blocks = [r for run in runs for r in run if r["round"] and r["route"] == route and r["mode"] == mode]
            values = sorted(x for r in blocks for x in r["samples"])
            n = len(values)
            api = round(sum(r["apiMs"] for r in blocks) / n, 3) if name == "balanced" else "-"
            print(route, mode, n, round(median(values), 3), round(values[ceil(.95 * n) - 1], 3),
                  round(sum(values) / n, 3), api,
                  *(round(sum(r["db"][key] for r in blocks) / n, 4) for key in ("plan", "exec", "scopeExec")),
                  sum(r["db"]["plans"] for r in blocks))
