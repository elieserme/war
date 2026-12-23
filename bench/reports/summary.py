"""Validate a complete run and print p95 latency by client count."""
import json
import math
import sys
from datetime import date

from run import TYPES, cases


def summary(lines):
    scenarios = [(name, days) for name, days, _ in cases(date.today(), "", "")]
    expected = {(name, days, fmt, clients) for name, days in scenarios
                for fmt in TYPES for clients in (1, 4)}
    results = {}
    for line in lines:
        item = json.loads(line)
        key = item["report"], item["days"], item["format"], item["clients"]
        if key not in expected or key in results:
            raise ValueError(f"Unexpected or duplicate result: {key}")
        if item["samples"] != (20 if item["format"] == "pdf" else 80):
            raise ValueError(f"Invalid sample count: {key}")
        if any(not math.isfinite(item[k]) or item[k] <= 0
               for k in ("p50_ms", "p95_ms", "rows", "bytes", "rps", "rss_end_mib")):
            raise ValueError(f"Invalid measurement: {key}")
        if item["p95_ms"] < item["p50_ms"]:
            raise ValueError(f"Inverted percentiles: {key}")
        results[key] = item
    if expected != results.keys():
        raise ValueError(f"Missing {len(expected - results.keys())} measurements")
    table = ["| Relatório | Dias | Linhas | JSON (ms) | CSV (ms) | PDF (ms) |",
             "|---|---:|---:|---:|---:|---:|"]
    for name, days in scenarios:
        rows = {results[name, days, fmt, n]["rows"] for fmt in TYPES for n in (1, 4)}
        if len(rows) != 1:
            raise ValueError(f"Inconsistent rows for {name} ({days})")
        values = []
        for fmt in TYPES:
            pair = [results[name, days, fmt, n]["p95_ms"] for n in (1, 4)]
            values.append(" / ".join(f"{ms:.2f}".replace(".", ",") for ms in pair))
        table.append(f"| {name} | {days or '—'} | {rows.pop()} | " + " | ".join(values) + " |")
    return "\n".join(table)


if __name__ == "__main__":
    print(summary(sys.stdin))
