"""Compare Math and Map workloads using shared inputs and output checks."""

import argparse
import json
import os
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile

from benchmark_runtime import DRIVER, run_workload


MATH = """
Import Math
Function Work(values As List(Of Integer)) As Integer
    Return ToInt(Math.Mean(values)) + ToInt(Math.Median(values))
End Function
Dim values = New List(Of Integer)()
For i As Integer = 100001 To 1 Step -1
    values.Add(i)
Next i
""" + DRIVER.replace("Work()", "Work(values)")

MAP = """
Import Map
Function Work(view As MapView) As Integer
    view.Render()
    If view.Canvas.GetPixel(160, 120) = "#FFFF0000" And view.Canvas.GetPixel(0, 0) = "#FFFFFFFF" Then
        Return 1
    End If
    Return 0
End Function
Dim view = Map.Create(320, 240)
Dim layer = view.LoadGeoJson("Points", "{path}")
layer.SetStyle("red", "transparent", 0, 5)
view.Background = "white"
view.SetView(0, 0, 10)
""" + DRIVER.replace("Work()", "Work(view)")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline-runtime", type=Path, required=True)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--csharp", type=Path, help="Path to the MathMapBenchmarks Release executable")
    parser.add_argument("--python", action="store_true", help="Include standard-library statistics and Pillow map rendering")
    parser.add_argument("--target-ms", type=int, help="Calibrate repetitions for each implementation to a warm batch duration")
    parser.add_argument("--case", action="append", choices=("math_numeric_list", "map_offscreen_points"))
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    if args.runs < 1 or args.target_ms is not None and args.target_ms < 1:
        parser.error("--runs and --target-ms must be positive")
    os.environ["DOTNET_TieredCompilation"] = "0"
    os.environ["COMPlus_TieredCompilation"] = "0"
    runtimes = {"before": args.baseline_runtime.resolve()}
    if args.runtime.resolve() != runtimes["before"]:
        runtimes["after"] = args.runtime.resolve()
    if args.csharp:
        runtimes["C#"] = args.csharp.resolve()
    if args.python:
        runtimes["Python"] = Path(sys.executable).resolve()
    results = {}
    with tempfile.TemporaryDirectory(prefix="geobasic-math-map-") as directory:
        root = Path(directory)
        fixture = root / "points.geojson"
        # Every point except the centre marker is far outside the viewport.
        points = [((i % 3600) / 10 - 180, 55 + (i % 10) / 10) for i in range(9999)]
        points.append((0, 0))
        fixture.write_text(json.dumps({"type": "FeatureCollection", "features": [
            {"type": "Feature", "geometry": {"type": "Point", "coordinates": point}}
            for point in points
        ]}), encoding="utf-8")
        cases = {
            "math_numeric_list": (MATH, 100002, 30),
            "map_offscreen_points": (MAP.format(path=str(fixture).replace('"', '""')), 1, 20),
        }
        for name in args.case or cases:
            source, checksum, repetitions = cases[name]
            path = root / f"{name}.bas"
            compiled = path.with_suffix(".blc")
            path.write_text(source, encoding="utf-8")
            subprocess.run([str(runtimes["before"]), "compile", str(path), str(compiled)],
                           check=True, capture_output=True, text=True, timeout=180)
            commands = {}
            for label, runtime in runtimes.items():
                if label == "Python":
                    references = Path(__file__).resolve().parent / "milestone_benchmarks" / "math_map" / "run_python.py"
                    commands[label] = ([str(runtime), str(references), name, str(fixture)], False)
                elif label == "C#":
                    commands[label] = ([str(runtime), name, str(fixture)], False)
                else:
                    commands[label] = ([str(runtime), "run", str(compiled)], True)
            counts = dict.fromkeys(runtimes, repetitions)
            if args.target_ms is not None:
                for label, (command, geobasic) in commands.items():
                    pilot = run_workload(command, checksum, 3, 10, geobasic)
                    counts[label] = max(10, min(20000, round(args.target_ms / pilot)))
            samples = {label: [] for label in runtimes}
            for trial in range(args.runs):
                labels = list(runtimes)
                offset = trial % len(labels)
                order = labels[offset:] + labels[:offset]
                for label in order:
                    command, geobasic = commands[label]
                    ms = run_workload(command, checksum, 3, counts[label], geobasic)
                    samples[label].append(ms)
                    print(f"{name} {label} {trial + 1}: {ms:.4f} ms", flush=True)
            medians = {label: statistics.median(values) for label, values in samples.items()}
            results[name] = {"checksum": checksum, "repetitions": counts, "warmups": 3,
                             "samples_ms": samples, "median_ms": medians}
            if "after" in medians:
                results[name]["speedup"] = medians["before"] / medians["after"]
                print(f"{name}: {results[name]['speedup']:.2f}x faster", flush=True)
            for label, ms in medians.items():
                print(f"{name} {label}: median {ms:.4f} ms", flush=True)
    print(f"All {len(results) * args.runs * len(runtimes)} timed batches passed checksum validation.")
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({"runs": args.runs, "target_ms": args.target_ms, "dotnet_tiered_compilation": "0",
                                         "runtimes": {k: str(v) for k, v in runtimes.items()},
                                         "math_reference": "Python exact integer sum/count and statistics.median; C# exact Int128 sum and sorted integer snapshot",
                                         "map_reference": "Geographic input, Web Mercator, wrapped world copies; Python Pillow and C#/GeoBasic SkiaSharp",
                                         "cases": results}, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
