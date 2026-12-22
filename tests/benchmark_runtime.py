"""Run matched GeoBasic, Python and C# workloads, checking every result."""

import argparse
import json
import math
import os
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SUITE = ROOT / "tests" / "runtime_benchmarks"
DRIVER = """
Dim warmups As Integer = ToInt(ReadLine())
Dim repetitions As Integer = ToInt(ReadLine())
Dim checksum As Integer = 0
For warmup As Integer = 1 To warmups
    checksum = Work()
Next warmup
Dim started = UtcNow()
checksum = 0
For iteration As Integer = 1 To repetitions
    checksum = checksum + Work()
Next iteration
Print checksum
Print TotalSeconds(UtcNow() - started) * 1000 / repetitions
"""


def run_workload(command, checksum, warmups, repetitions, geobasic):
    if geobasic:
        arguments = command
        stdin = f"{warmups}\n{repetitions}\n"
    else:
        arguments = [*command, str(warmups), str(repetitions)]
        stdin = None
    completed = subprocess.run(arguments, input=stdin, capture_output=True, text=True, timeout=180)
    if completed.returncode != 0:
        raise RuntimeError(f"{arguments[0]} returned {completed.returncode}: {completed.stderr.strip()}")
    lines = completed.stdout.splitlines()
    if len(lines) != 2 or lines[0].strip() != str(checksum * repetitions):
        raise RuntimeError(f"Unexpected checksum from {arguments[0]}: {completed.stdout!r}")
    ms = float(lines[1])
    if not math.isfinite(ms) or ms <= 0:
        raise RuntimeError(f"Invalid benchmark timing: {ms}")
    return ms


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, default=ROOT / "src/GeoBasic.Cli/bin/Release/net10.0/geobasic.exe")
    parser.add_argument("--compiler-runtime", type=Path, help="Generate bytecode with another GeoBasic version to check compatibility")
    parser.add_argument("--baseline-runtime", type=Path, help="An original GeoBasic runtime for comparison")
    parser.add_argument("--previous-runtime", type=Path, help="An intermediate GeoBasic runtime for comparison")
    parser.add_argument("--csharp", type=Path, default=SUITE / "csharp/bin/Release/net10.0/RuntimeBenchmarks.exe")
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--target-ms", type=int, default=150, help="Approximate timed duration per batch")
    parser.add_argument("--disable-tiered-jit", action="store_true",
                        help="Disable tiered JIT compilation in every CLR subprocess")
    parser.add_argument("--steady-calibration", action="store_true",
                        help="Recalibrate warm batches to amortise initial CLR preparation")
    parser.add_argument("--case", action="append", help="Select individual case identifiers")
    parser.add_argument("--mode", action="append", choices=("interpreted", "compiled", "python", "csharp", "baseline", "previous"),
                        help="Select a subset of the runtime modes")
    parser.add_argument("--json", type=Path, help="Write full measurements to a JSON file")
    args = parser.parse_args()
    if args.runs < 1 or args.target_ms < 1:
        parser.error("--runs and --target-ms must be positive")
    if args.disable_tiered_jit:
        os.environ["DOTNET_TieredCompilation"] = "0"
        os.environ["COMPlus_TieredCompilation"] = "0"

    all_cases = json.loads((SUITE / "manifest.json").read_text(encoding="utf-8-sig"))
    cases = {name: case for name, case in all_cases.items() if not args.case or name in args.case}
    if not cases or (args.case and len(set(args.case)) != len(cases)):
        parser.error("Unknown or empty benchmark case selection")

    if args.mode and (("baseline" in args.mode and not args.baseline_runtime) or
                      ("previous" in args.mode and not args.previous_runtime)):
        parser.error("Selected comparison mode requires its runtime path")
    mode_labels = {"interpreted": "GeoBasic interpreted", "compiled": "GeoBasic compiled", "python": "Python",
                   "csharp": "C# checked Int64", "baseline": "GeoBasic baseline compiled", "previous": "GeoBasic previous compiled"}
    runtime = str(args.runtime.resolve())
    compiler_runtime = str((args.compiler_runtime or args.runtime).resolve())
    results = {}
    with tempfile.TemporaryDirectory(prefix="geobasic-runtime-bench-") as directory:
        for case_number, (name, case) in enumerate(cases.items()):
            source = Path(directory) / f"{name}.bas"
            bytecode = source.with_suffix(".blc")
            source.write_text((SUITE / f"{name}.bas").read_text(encoding="utf-8-sig") + "\n" + DRIVER,
                              encoding="utf-8")
            compiled = subprocess.run([compiler_runtime, "compile", str(source), str(bytecode)], capture_output=True, text=True)
            if compiled.returncode != 0:
                raise RuntimeError(f"Compilation failed for {name}: {compiled.stderr.strip()}")
            programs = {
                "GeoBasic interpreted": ([runtime, "run", str(source)], True),
                "GeoBasic compiled": ([runtime, "run", str(bytecode)], True),
                "Python": ([sys.executable, str(SUITE / "run_python.py"), name], False),
                "C# checked Int64": ([str(args.csharp.resolve()), name], False),
            }
            if args.baseline_runtime:
                programs["GeoBasic baseline compiled"] = ([str(args.baseline_runtime.resolve()), "run", str(bytecode)], True)
            if args.previous_runtime:
                programs["GeoBasic previous compiled"] = ([str(args.previous_runtime.resolve()), "run", str(bytecode)], True)
            if args.mode:
                selected = {mode_labels[mode] for mode in args.mode}
                programs = {label: command for label, command in programs.items() if label in selected}

            print(f"\n{name} - {case['description']}", flush=True)
            measured = {}
            # Calibrate each runtime separately so that an inexpensive workload
            # and a slower one both receive a substantial timed batch. The work
            # and its verified checksum are identical per repetition.
            for label, (command, geobasic) in programs.items():
                pilot = run_workload(command, case["checksum"], 10, 10, geobasic)
                repetitions = max(3, min(10000, round(args.target_ms / pilot)))
                calibrated = pilot
                if args.steady_calibration:
                    calibration_reps = min(5000, repetitions)
                    calibration_warmups = max(10, min(100, calibration_reps // 10))
                    calibrated = run_workload(command, case["checksum"], calibration_warmups,
                                              calibration_reps, geobasic)
                    repetitions = max(3, min(100000, round(args.target_ms / calibrated)))
                warmups = max(10, min(100, repetitions // 10))
                measured[label] = {"pilot_ms": pilot, "calibrated_ms": calibrated,
                                   "warmups": warmups, "repetitions": repetitions, "samples_ms": []}
                print(f"  {label:28} pilot {pilot:9.4f} ms  calibrated {calibrated:9.4f} ms  reps {repetitions}", flush=True)

            labels = list(programs)
            for trial in range(args.runs):
                offset = (trial + case_number) % len(labels)
                for label in labels[offset:] + labels[:offset]:
                    command, geobasic = programs[label]
                    measurement = measured[label]
                    ms = run_workload(command, case["checksum"], measurement["warmups"],
                                      measurement["repetitions"], geobasic)
                    measurement["samples_ms"].append(ms)
                    print(f"  {trial + 1:2d} {label:28} {ms:9.4f} ms", flush=True)
            for measurement in measured.values():
                measurement["median_ms"] = statistics.median(measurement["samples_ms"])
            results[name] = {**case, "results": measured}

    print("\nMedian milliseconds per complete workload")
    labels = list(next(iter(results.values()))["results"])
    print(f"{'Case':25}" + "".join(f"{label:>29}" for label in labels))
    for name, case in results.items():
        print(f"{name:25}" + "".join(f"{case['results'][label]['median_ms']:29.4f}" for label in labels))
    print(f"All {len(results) * len(labels) * args.runs} timed batches passed their checksum validation.")
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({"runs": args.runs, "target_ms": args.target_ms,
                                         "compiler_runtime": compiler_runtime,
                                         "runtime": runtime,
                                         "csharp_runtime": str(args.csharp.resolve()),
                                         "previous_runtime": str(args.previous_runtime.resolve()) if args.previous_runtime else None,
                                         "baseline_runtime": str(args.baseline_runtime.resolve()) if args.baseline_runtime else None,
                                         "dotnet_tiered_compilation": os.environ.get("DOTNET_TieredCompilation"),
                                         "steady_calibration": args.steady_calibration,
                                         "cases": results}, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
