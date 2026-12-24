"""Compare two local binaries on one disposable database and cash session."""
import argparse
import json
import statistics
from math import ceil

from run import prepare


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--compare-port", type=int, required=True)
    args = parser.parse_args()
    if args.port == args.compare_port:
        parser.error("Use two distinct API ports")
    sell, verify, connections = prepare(args.port, None, None, 1, None, shared_port=args.compare_port)
    try:
        for size in (1, 10, 11, 50):
            times = [[], []]
            for i in range(105):
                for index in ((0, 1) if i % 2 == 0 else (1, 0)):
                    elapsed, _ = sell(size, offset=index)
                    if i >= 5:
                        times[index].extend(elapsed)
            total = verify()
            for label, samples in zip(("before", "after"), times):
                print(json.dumps(dict(version=label, items=size, samples=len(samples),
                                      p50_ms=round(statistics.median(samples), 3),
                                      p95_ms=round(sorted(samples)[ceil(.95 * len(samples))-1], 3),
                                      combined_total=total, ms=[round(t, 3) for t in samples])), flush=True)
    finally:
        for connection, _ in connections:
            connection.close()


if __name__ == "__main__":
    main()
