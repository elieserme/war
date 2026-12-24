"""Keep only aggregate timing data from synthetic PostgreSQL auto_explain plans."""
from collections import defaultdict
import json
import re
import sys


def inserts(stream):
    for line in stream:
        message = json.loads(line).get("message", "")
        match = re.match(r"duration: ([0-9.]+) ms\s+plan:\s*", message)
        if not match:
            continue
        plan = json.loads(message[match.end():])
        root = plan["Plan"]
        if root.get("Operation") != "Insert":
            continue
        table = root.get("Relation Name")
        if table in ("sales_order_item", "stock_movement"):
            yield table, float(match[1]), plan["Triggers"]


def main():
    samples = defaultdict(list)
    for table, elapsed, triggers in inserts(sys.stdin):
        samples[table].append((elapsed, triggers))
    for table, statements in (("sales_order_item", 100), ("stock_movement", 1)):
        rows = samples[table]
        # Three warm-up sales, then eight measured sales with 100 items each.
        if len(rows) != statements * 11:
            raise ValueError(f"Expected {statements * 11} inserts for {table}, got {len(rows)}")
        rows = rows[3 * statements:]
        time = defaultdict(float)
        calls = defaultdict(int)
        for elapsed, triggers in rows:
            for trigger in triggers:
                name = "foreign_keys" if "Constraint Name" in trigger else trigger["Trigger Name"]
                time[name] += trigger["Time"]
                calls[name] += trigger["Calls"]
        assert calls["guard_scope"] == 800, calls
        total = sum(elapsed for elapsed, _ in rows)
        print(json.dumps(dict(table=table, sales=8, statements=statements, ms=round(total/8, 3),
                              other_ms=round((total-sum(time.values()))/8, 3),
                              triggers={k: [calls[k]/8, round(v/8, 3)] for k, v in time.items()})))


if __name__ == "__main__":
    main()
