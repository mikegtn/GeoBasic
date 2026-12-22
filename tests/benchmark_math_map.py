"""Compare the same portable bytecode on two runtimes for Math and Map hotspots."""

import argparse
import json
import os
from pathlib import Path
import statistics
import subprocess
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
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs must be positive")
    os.environ["DOTNET_TieredCompilation"] = "0"
    os.environ["COMPlus_TieredCompilation"] = "0"
    runtimes = {"before": args.baseline_runtime.resolve(), "after": args.runtime.resolve()}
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
        for name, (source, checksum, repetitions) in cases.items():
            path = root / f"{name}.bas"
            compiled = path.with_suffix(".blc")
            path.write_text(source, encoding="utf-8")
            subprocess.run([str(runtimes["before"]), "compile", str(path), str(compiled)],
                           check=True, capture_output=True, text=True, timeout=180)
            samples = {label: [] for label in runtimes}
            for trial in range(args.runs):
                order = list(runtimes) if trial % 2 == 0 else list(reversed(runtimes))
                for label in order:
                    ms = run_workload([str(runtimes[label]), "run", str(compiled)],
                                      checksum, 3, repetitions, True)
                    samples[label].append(ms)
                    print(f"{name} {label} {trial + 1}: {ms:.4f} ms", flush=True)
            medians = {label: statistics.median(values) for label, values in samples.items()}
            results[name] = {"checksum": checksum, "repetitions": repetitions, "warmups": 3,
                             "samples_ms": samples, "median_ms": medians,
                             "speedup": medians["before"] / medians["after"]}
            print(f"{name}: {results[name]['speedup']:.2f}x faster", flush=True)
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({"runs": args.runs, "dotnet_tiered_compilation": "0",
                                         "runtimes": {k: str(v) for k, v in runtimes.items()},
                                         "cases": results}, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
