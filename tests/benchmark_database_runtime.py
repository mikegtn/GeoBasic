"""Compare local SQLite materialisation and batch insertion between runtimes."""

import argparse
import json
import os
import sqlite3
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path

from benchmark_runtime import run_workload


def projection_source(declaration):
    return f'''
{declaration}
Function Work(db As Database, query As DBQuery) As Integer
    Dim rows = db.Select(Of Observation[])(query)
    If rows[0].Code <> "station-1" Or rows[rows.Length - 1].Code <> "station-2048" Then
        Throw "Projection returned unexpected row order or values."
    End If
    Return rows.Length + rows[0].Id + rows[rows.Length - 1].Amount + rows[0].Code.Len()
End Function
Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
db.ExecuteSql("CREATE TABLE observations (id INTEGER PRIMARY KEY, code TEXT, amount INTEGER)")
db.ExecuteSql("WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 2048) INSERT INTO observations SELECT n, 'station-' || n, n * 3 FROM numbers")
Dim query = New DBQuery("observations").OrderBy("id")
'''


CASES = {
    "class_projection": (
        projection_source('''Class Observation
    Public Id As Integer
    Public Code As String
    Public Amount As Integer
End Class'''),
        "Work(db, query)", 8202),
    "record_projection": (
        projection_source('''Type Observation
    Id As Integer
    Code As String
    Amount As Integer
End Type'''),
        "Work(db, query)", 8202),
    "batch_insert": ('''
Function Work(db As Database, rows As List(Of Dictionary(Of String,DBValue))) As Integer
    Dim inserted = db.InsertMany("observations", rows)
    Dim summary = db.QuerySql(Of Integer[])("SELECT SUM(amount) FROM observations")
    db.ExecuteSql("DELETE FROM observations")
    Return inserted + summary[0]
End Function
Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
db.ExecuteSql("CREATE TABLE observations (id INTEGER PRIMARY KEY, code TEXT, amount INTEGER)")
Dim inputRows = New List(Of Dictionary(Of String,DBValue))()
For i As Integer = 1 To 1024
    Dim row = New Dictionary(Of String,DBValue)()
    row.Add("code", New DBValue("station-" & ToStr(i)))
    row.Add("amount", New DBValue(i * 3))
    inputRows.Add(row)
Next i
''', "Work(db, inputRows)", 1575424),
}

DRIVER = '''
Dim warmups As Integer = ToInt(ReadLine())
Dim repetitions As Integer = ToInt(ReadLine())
Dim checksum As Integer = 0
For warmup As Integer = 1 To warmups
    checksum = {work}
Next warmup
Dim started = UtcNow()
checksum = 0
For iteration As Integer = 1 To repetitions
    checksum = checksum + {work}
Next iteration
Print checksum
Print TotalSeconds(UtcNow() - started) * 1000 / repetitions
db.Close()
'''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--previous-runtime", type=Path, required=True,
                        help="Compile workloads with this runtime and run the same bytecode on both versions")
    parser.add_argument("--csharp", type=Path, help="Also compare Python sqlite3 and this DatabaseBenchmarks executable")
    parser.add_argument("--case", action="append", choices=CASES)
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--warmups", type=int, default=8)
    parser.add_argument("--repetitions", type=int, default=50)
    parser.add_argument("--disable-tiered-jit", action="store_true")
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    if args.runs < 1 or args.warmups < 1 or args.repetitions < 1:
        parser.error("Runs, warmups and repetitions must be positive")
    if args.disable_tiered_jit:
        os.environ["DOTNET_TieredCompilation"] = "0"
        os.environ["COMPlus_TieredCompilation"] = "0"

    runtimes = {"previous": str(args.previous_runtime.resolve()), "current": str(args.runtime.resolve())}
    versions = {}
    if args.csharp:
        # A baseline-only comparison should not benchmark the same GeoBasic executable twice.
        if runtimes["previous"] == runtimes["current"]:
            del runtimes["previous"]
        runtimes.update(python=sys.executable, csharp=str(args.csharp.resolve()))
        versions["python"] = f"Python {sys.version.split()[0]}; SQLite {sqlite3.sqlite_version}"
        versions["csharp"] = subprocess.check_output([runtimes["csharp"], "--version"], text=True).strip()
        for label, version in versions.items():
            print(f"{label}: {version}", flush=True)
        print("Language references project detached classes/records directly from SQLite. "
              "GeoBasic additionally uses provider-neutral values and checked mapping.", flush=True)
    reference = Path(__file__).resolve().parent / "milestone_benchmarks" / "database" / "benchmark.py"
    results = {}
    with tempfile.TemporaryDirectory(prefix="geobasic-db-bench-") as directory:
        for name in args.case or CASES:
            source, work, checksum = CASES[name]
            path = Path(directory) / f"{name}.bas"
            compiled = path.with_suffix(".blc")
            path.write_text(source + DRIVER.format(work=work), encoding="utf-8")
            built = subprocess.run([str(args.previous_runtime.resolve()), "compile", str(path), str(compiled)],
                                   capture_output=True, text=True)
            if built.returncode:
                raise RuntimeError(f"{name}: {built.stderr.strip()}")
            timings = {label: [] for label in runtimes}
            for trial in range(args.runs):
                labels = list(runtimes)
                offset = trial % len(labels)
                order = labels[offset:] + labels[:offset]
                for label in order:
                    if label == "python":
                        command = [runtimes[label], str(reference), name]
                    elif label == "csharp":
                        command = [runtimes[label], name]
                    else:
                        command = [runtimes[label], "run", str(compiled)]
                    milliseconds = run_workload(command, checksum, args.warmups, args.repetitions,
                                                label in ("previous", "current"))
                    timings[label].append(milliseconds)
                    print(f"{name:20} {label:10} {milliseconds:9.4f} ms", flush=True)
            medians = {label: statistics.median(samples) for label, samples in timings.items()}
            results[name] = {"checksum": checksum, "samples_ms": timings, "median_ms": medians}
            if "previous" in medians:
                print(f"{name}: {medians['previous'] / medians['current']:.2f}x speedup", flush=True)
    print(f"All {len(results) * args.runs * len(runtimes)} timed batches passed checksum validation.")
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({"runtimes": runtimes, "versions": versions,
                                         "compiler_runtime": str(args.previous_runtime.resolve()),
                                         "runs": args.runs, "warmups": args.warmups,
                                         "repetitions": args.repetitions,
                                         "dotnet_tiered_compilation": os.environ.get("DOTNET_TieredCompilation"),
                                         "cases": results}, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
