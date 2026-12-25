"""Compare the RLS-enabled samples with both native executable orders."""
import json
from math import ceil
from pathlib import Path
from statistics import median

root = Path(__file__).parent
for name in ("detail", "list", "count"):
    previous, current = [], []
    wins = 0
    for folder, old, new in [(root, "previous", "enabled"), (root / "reverse", "enabled", "previous")]:
        paths = sorted(folder.glob("http-*.jsonl"))
        assert len(paths) == 3
        for path in paths:
            info, *rows = map(json.loads, path.read_text().splitlines())
            assert info["compareScoped"] and not info["includeUsers"]
            pair = [[x for row in rows if row["mode"] == mode and row["name"] == name
                     for x in row["samples"]] for mode in (old, new)]
            assert all(len(block) == 180 and min(block) > 0 for block in pair)
            previous.extend(pair[0])
            current.extend(pair[1])
            wins += median(pair[1]) < median(pair[0])
    print(name, "lower median in", wins, "of 6 runs")
    for label, samples in (("before", previous), ("after", current)):
        print(label, len(samples), "p50", round(median(samples), 3),
              "p95", round(sorted(samples)[ceil(.95 * len(samples)) - 1], 3))
