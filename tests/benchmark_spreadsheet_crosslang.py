"""Compare spreadsheet kernels using matched checksums and warmed timing batches."""

import argparse
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys


CASES = ("literal_recalculation", "array_formula", "matrix_multiply", "cell_coordinates", "query_snapshot")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True, help="GeoBasic spreadsheet fixture built against the baseline Core")
    parser.add_argument("--runtime", type=Path, help="GeoBasic spreadsheet fixture built against the optimised Core")
    parser.add_argument("--csharp", type=Path, required=True, help="SpreadsheetReference executable")
    parser.add_argument("--case", action="append", choices=CASES)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    environment = dict(os.environ, DOTNET_TieredCompilation="0", COMPlus_TieredCompilation="0")
    references = Path(__file__).parent / "milestone_benchmarks" / "spreadsheet_reference"
    runners = {"previous": [str(args.baseline.resolve())], "csharp": [str(args.csharp.resolve())],
               "python": [sys.executable, str(references / "spreadsheet.py")]}
    if args.runtime:
        runners["current"] = [str(args.runtime.resolve())]

    results = {}
    for index, case in enumerate(args.case or CASES):
        results[case] = {}
        labels = list(runners)
        labels = labels[index % len(labels):] + labels[:index % len(labels)]
        for label in labels:
            process = subprocess.run([*runners[label], case], env=environment, capture_output=True, text=True, check=True, timeout=240)
            result = json.loads(process.stdout.strip())
            prior = list(results[case].values())
            if result["name"] != case or len(result["samples_ms"]) != 5 or result["median_ms"] <= 0 or (
                    prior and (prior[0]["checksum"] != result["checksum"] or prior[0]["repetitions"] != result["repetitions"])):
                raise ValueError(f"Invalid comparison measurement: {case}, {label}")
            results[case][label] = result
            print(f"{case:24} {label:10} {result['median_ms']:9.4f} ms", flush=True)

    report = {"runtimes": runners, "python_version": sys.version, "python_sqlite_version": sqlite3.sqlite_version,
              "dotnet_tiered_compilation": "0", "references": "Typed arithmetic and materialised cells; formula references exclude a general dependency/parser/error engine. Snapshot materialises both SQLite views.",
              "cases": results}
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
