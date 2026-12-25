"""Validate the two runs and summarize first-page timings in milliseconds."""
from pathlib import Path
from statistics import mean, median
from math import ceil
import json
import sys

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent
runs = {}
for run in range(2):
    blocks = list(map(json.loads, (root / f"run-{run}.jsonl").read_text().splitlines()))
    assert len(blocks) == 12
    for index in (bool(run), not run):
        for concurrency in ([32, 8, 1] if run else [1, 8, 32]):
            for mix in (False, True):
                block = blocks.pop(0)
                assert block["reverse"] == bool(run) and block["indexed"] == index
                assert block["clients"] == concurrency and block["mixed"] == mix
                assert len(block["samples"]) == block["db"]["questionPage"][0] == 192
                assert block["db"]["checkpoint"][0] == (960 if mix else 192)
                for sample in block["samples"]:
                    assert len(sample) == 13 and min(sample) >= 0
                    assert sample[6] > 0 and sample[8] > 0 and sample[12] > 0
                    assert sample[3] >= sample[1] and sample[7] >= sample[10]
                runs[run, index, concurrency, mix] = block


def p95(values):
    return sorted(values)[ceil(.95 * len(values)) - 1]


def describe(node):
    result = node["type"] + " (" + str(node["rows"]) + ")"
    return result + "".join(" > " + describe(child) for child in node.get("children", []))


for index in (False, True):
    for run in range(2):
        plan = runs[run, index, 1, False]["plan"]
        print("index", index, "run", run, describe(plan), "buffers", plan["buffers"])
print("mixed clients index p50 p95 avg-handler avg-acquire p95-acquire auth-net checkpoint pages present-net projection wrap json question-SQL")
for mix in (False, True):
    for clients in (1, 8, 32):
        for index in (False, True):
            blocks = [runs[run, index, clients, mix] for run in range(2)]
            rows = [s for b in blocks for s in b["samples"]]
            http = [r[0] for r in rows]
            acquire = [r[1] + r[2] for r in rows]
            m = list(map(mean, zip(*rows)))
            question = sum(b["db"]["questionPage"][3] for b in blocks) / len(rows)
            print(mix, clients, index, *(round(x, 3) for x in (
                median(http), p95(http), m[12], mean(acquire), p95(acquire), m[3]-m[1], m[4],
                m[5], m[7]-m[10], m[10], m[9], m[11], question)))
            if len(blocks[0]["db"]["questionPage"]) > 5:
                print("  question page buffers per call", [round(b["db"]["questionPage"][5] / 192, 1) for b in blocks])
            if not mix:
                print("  SQL calls/page", sum(d[0] for b in blocks for d in b["db"].values()) / len(rows),
                      "pages", m[6], "presentations", m[8],
                      "db execution ms/page", {k: round(sum(b["db"][k][3] for b in blocks) / len(rows), 3)
                                               for k in blocks[0]["db"]})
