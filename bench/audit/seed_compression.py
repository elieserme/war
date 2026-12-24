"""Generate real Core audit events in a freshly migrated synthetic database."""
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "sales"))
from run import prepare


def main():
    sell, verify, clients = prepare(int(os.environ["PORT"]), int(os.environ["PGPORT"]),
                                    os.environ["PGDATABASE"], 1, None)
    for _ in range(5):
        for size in (1, 10, 100, 500):
            sell(size)
    assert verify() == 30550
    for connection, _ in clients:
        connection.close()


if __name__ == "__main__":
    main()
