"""Warmed, local SQLite workloads matching GeoBasic's database benchmark."""

from dataclasses import dataclass
import sqlite3
import sys
import time
from typing import NamedTuple


@dataclass(slots=True)
class ObservationClass:
    id: int
    code: str
    amount: int


class ObservationRecord(NamedTuple):
    id: int
    code: str
    amount: int


def run(case, warmups, repetitions):
    connection = sqlite3.connect(":memory:", isolation_level=None)
    try:
        connection.execute("CREATE TABLE observations (id INTEGER PRIMARY KEY, code TEXT, amount INTEGER)")
        if case == "batch_insert":
            inputs = [(f"station-{i}", i * 3) for i in range(1, 1025)]

            def work():
                connection.execute("BEGIN")
                try:
                    inserted = connection.executemany(
                        "INSERT INTO observations (code, amount) VALUES (?, ?)", inputs).rowcount
                    connection.execute("COMMIT")
                except BaseException:
                    if connection.in_transaction:
                        connection.execute("ROLLBACK")
                    raise
                summary = connection.execute("SELECT SUM(amount) FROM observations").fetchone()[0]
                connection.execute("DELETE FROM observations")
                return inserted + summary
        else:
            connection.execute(
                "WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 2048) "
                "INSERT INTO observations SELECT n, 'station-' || n, n * 3 FROM numbers")
            projection = {"class_projection": ObservationClass, "record_projection": ObservationRecord}[case]

            def work():
                rows = [projection(*row) for row in connection.execute("SELECT * FROM observations ORDER BY id")]
                if rows[0].code != "station-1" or rows[-1].code != "station-2048":
                    raise RuntimeError("Projection returned unexpected row order or values.")
                return len(rows) + rows[0].id + rows[-1].amount + len(rows[0].code)

        for _ in range(warmups):
            work()
        started = time.perf_counter()
        checksum = sum(work() for _ in range(repetitions))
        ms = (time.perf_counter() - started) * 1000 / repetitions
        print(checksum)
        print(ms)
    finally:
        connection.close()


if __name__ == "__main__":
    run(sys.argv[1], int(sys.argv[2]), int(sys.argv[3]))
