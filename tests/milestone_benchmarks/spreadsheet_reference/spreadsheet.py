"""Matched spreadsheet arithmetic, coordinate and SQLite materialisation references."""

from collections import namedtuple
from itertools import groupby
import argparse
import gc
import json
import sqlite3
import statistics
import time


Cell = namedtuple("Cell", "row column value kind formula")
ARRAY_FORMULA = "IF(SEQUENCE(20000,1)<=10000,SEQUENCE(20000,1)*3,SEQUENCE(20000,1)*2)"
MATRIX_FORMULA = "MMULT(SEQUENCE(120,4),SEQUENCE(4,120))"
MAX_COLUMNS = 16384
COORDINATE_COUNT = 200000


def literal_cells():
    return [Cell((i - 1) // 100 + 1, (i - 1) % 100 + 1, i, "Integer", None)
            for i in range(1, 100001)]


def snapshot_cells():
    headers = [Cell(1, col, f"Field{col}", "String", None) for col in range(1, 11)]
    return headers + [Cell(row, col, row * 100 + col, "Integer", None)
                      for row in range(2, 2002) for col in range(1, 11)]


LITERAL = literal_cells()
SNAPSHOT = snapshot_cells()


def checked_sum(cells, count):
    if len(cells) != count:
        raise ValueError("Incorrect result cell count.")
    total = 0
    for cell in cells:
        if cell.kind != "Integer" or type(cell.value) is not int:
            raise ValueError("Incorrect result type.")
        total += cell.value
    return total


def literal():
    if any(cell.formula is not None for cell in LITERAL):
        raise ValueError("Expected literals.")
    return checked_sum(LITERAL, 100000)


# Direct typed computations of the given fixtures, including intermediate
# arrays and all result cells, without a general-purpose formula engine.
def array_formula():
    condition = list(range(1, 20001))
    first = [value * 3 for value in range(1, 20001)]
    second = [value * 2 for value in range(1, 20001)]
    mask = [value <= 10000 for value in condition]
    cells = [Cell(i + 1, 1, first[i] if flag else second[i], "Integer", ARRAY_FORMULA if i == 0 else None)
             for i, flag in enumerate(mask)]
    return checked_sum(cells, 20000)


def matrix_formula():
    left, right = list(range(1, 120 * 4 + 1)), list(range(1, 4 * 120 + 1))
    cells = []
    for row in range(120):
        for col in range(120):
            value = 0
            for k in range(4):
                value += left[row * 4 + k] * right[k * 120 + col]
            cells.append(Cell(row + 1, col + 1, value, "Integer", MATRIX_FORMULA if row == col == 0 else None))
    return checked_sum(cells, 14400)


def column_name(column):
    letters = []
    while column > 0:
        column, digit = divmod(column - 1, 26)
        letters.append(chr(ord("A") + digit))
    return "".join(reversed(letters))


def address(row, column):
    return column_name(column) + str(row)


def parse_address(text):
    column, index = 0, 0
    while index < len(text) and text[index].isascii() and text[index].isalpha():
        column = column * 26 + ord(text[index].upper()) - ord("A") + 1
        index += 1
    row_digits = text[index:]
    if not 1 <= column <= MAX_COLUMNS or not row_digits.isascii() or not row_digits.isdecimal():
        raise ValueError("Invalid spreadsheet cell address.")
    row = int(row_digits)
    if not 1 <= row <= 1048576:
        raise ValueError("Invalid spreadsheet row.")
    return row, column


def coordinates():
    total = 0
    for i in range(COORDINATE_COUNT):
        row, column = i + 1, i % MAX_COLUMNS + 1
        name, cell_address = column_name(column), address(row, column)
        parsed = parse_address(cell_address)
        if parsed != (row, column) or not cell_address.startswith(name):
            raise ValueError("Coordinate did not round-trip.")
        total += sum(parsed)
    return total


def query_snapshot():
    db = sqlite3.connect(":memory:", isolation_level=None)
    try:
        db.executescript("CREATE TABLE _Sheets (Name TEXT, TableName TEXT, CellsTableName TEXT);"
                         "CREATE TABLE Data (_Row INTEGER PRIMARY KEY, _RowTitle TEXT, "
                         + ", ".join(f"Field{col}" for col in range(1, 11)) + ");"
                         "CREATE TABLE Data_Cells (Address TEXT PRIMARY KEY, Row INTEGER, Column TEXT, Value, Kind TEXT, Formula TEXT, RowTitle TEXT, ColumnTitle TEXT);")
        db.execute("BEGIN")
        db.execute("INSERT INTO _Sheets VALUES ('Data','Data','Data_Cells')")
        titles = {cell.column: cell.value for cell in SNAPSHOT[:10]}
        names = {column: column_name(column) for column in range(1, 11)}
        rows, cells = [], []
        for row, group in groupby(SNAPSHOT, key=lambda cell: cell.row):
            entries = list(group)
            title = str(entries[0].value)
            if row > 1:
                rows.append((row, title, *(cell.value for cell in entries)))
            for cell in entries:
                name = names[cell.column]
                cells.append((name + str(row), row, name, cell.value, cell.kind, cell.formula, title, titles[cell.column]))
        db.executemany("INSERT INTO Data VALUES (?,?,?,?,?,?,?,?,?,?,?,?)", rows)
        db.executemany("INSERT INTO Data_Cells VALUES (?,?,?,?,?,?,?,?)", cells)
        db.commit()
        value = db.execute("SELECT Value, Column, RowTitle, ColumnTitle FROM Data_Cells WHERE Address='J2001'").fetchall()
        if value != [(200110, "J", "200101", "Field10")]:
            raise ValueError("Incorrect snapshot.")
        return db.execute("SELECT (SELECT COUNT(*) FROM Data) + (SELECT COUNT(*) FROM Data_Cells)").fetchone()[0]
    finally:
        db.close()


def measure(name, work, expected, repetitions):
    def run():
        if work() != expected:
            raise ValueError(f"Unexpected {name} checksum.")

    for _ in range(3):
        run()
    samples = []
    for _ in range(5):
        gc.collect()
        started = time.perf_counter()
        for _ in range(repetitions):
            run()
        samples.append((time.perf_counter() - started) * 1000 / repetitions)
    print(json.dumps({"name": name, "repetitions": repetitions, "checksum": expected,
                      "samples_ms": samples, "median_ms": statistics.median(samples)}), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("case", nargs="?", choices=["literal_recalculation", "array_formula", "matrix_multiply", "cell_coordinates", "query_snapshot"])
    args = parser.parse_args()
    matrix_checksum = sum((row * 4 + k + 1) * (k * 120 + col + 1)
                          for row in range(120) for col in range(120) for k in range(4))
    coordinate_checksum = sum(i + 1 + i % MAX_COLUMNS + 1 for i in range(COORDINATE_COUNT))
    cases = [
        ("literal_recalculation", literal, 5_000_050_000, 30),
        ("array_formula", array_formula, 450_025_000, 50),
        ("matrix_multiply", matrix_formula, matrix_checksum, 50),
        ("cell_coordinates", coordinates, coordinate_checksum, 8),
        ("query_snapshot", query_snapshot, 22010, 4),
    ]
    for case in cases:
        if args.case is None or case[0] == args.case:
            measure(*case)


if __name__ == "__main__":
    main()
