"""Compare the GeoBasic, Python and C# GUI prime examples on Windows."""

import argparse
import math
import statistics
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EXAMPLES = ROOT / "examples"


def run_program(command, expected_rows):
    started = time.perf_counter()
    result = subprocess.run(command, capture_output=True, text=True, timeout=30, check=True)
    wall_ms = (time.perf_counter() - started) * 1000
    lines = result.stdout.splitlines()
    if len(lines) != 22 or lines[:20] != expected_rows:
        raise RuntimeError(f"Unexpected prime output from {command[0]}")
    labels = ("Calculation (ms): ", "Open, calculate and display (ms): ")
    timings = []
    for label, line in zip(labels, lines[20:]):
        if not line.startswith(label):
            raise RuntimeError(f"Unexpected timing output: {line}")
        timings.append(float(line[len(label):]))
    return (*timings, wall_ms)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, default=ROOT / "src/GeoBasic.Cli/bin/Release/net10.0/geobasic.exe")
    parser.add_argument("--csharp", type=Path, default=EXAMPLES / "primes-csharp/bin/Release/net10.0-windows/Primes.exe")
    parser.add_argument("--runs", type=int, default=7)
    parser.add_argument("--legacy-bytecode", type=Path, help="Validate an earlier primes.blc before timing")
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs must be positive")

    source = EXAMPLES / "primes.bas"
    primes = [n for n in range(2, 3572) if all(n % d for d in range(2, math.isqrt(n) + 1))]
    if len(primes) != 500:
        raise RuntimeError("Unexpected reference result")
    expected_rows = ["".join(f"{n:4d}  " for n in primes[i:i + 25]) for i in range(0, 500, 25)]
    runtime = str(args.runtime.resolve())

    with tempfile.TemporaryDirectory(prefix="geobasic-primes-") as temp:
        bytecode = Path(temp) / "primes.blc"
        subprocess.run([runtime, "compile", str(source), str(bytecode)], check=True, capture_output=True)
        commands = {
            "GeoBasic interpreted": [runtime, "run", str(source)],
            "GeoBasic compiled": [runtime, "run", str(bytecode)],
            "Python": [sys.executable, str(EXAMPLES / "primes.py")],
            "C#": [str(args.csharp.resolve())],
        }
        if args.legacy_bytecode is not None:
            run_program([runtime, "run", str(args.legacy_bytecode.resolve())], expected_rows)
            print("Existing bytecode verified", flush=True)

        results = {name: [] for name in commands}
        names = list(commands)
        for name in names:
            run_program(commands[name], expected_rows)
        print("All warm-ups verified", flush=True)

        for trial in range(args.runs):
            offset = trial % len(names)
            for name in names[offset:] + names[:offset]:
                timings = run_program(commands[name], expected_rows)
                results[name].append(timings)
                print(f"{trial + 1:2d} {name:21} {timings[0]:9.3f} {timings[1]:9.3f} {timings[2]:10.3f} ms", flush=True)

    print("\nMedian milliseconds")
    print(f"{'Language':21} {'Calculation':>11} {'Open/display':>13} {'Full process':>13}")
    for name, trials in results.items():
        calculation, workload, wall = [statistics.median(values) for values in zip(*trials)]
        print(f"{name:21} {calculation:11.3f} {workload:13.3f} {wall:13.3f}")
    print(f"All {args.runs * len(names)} timed runs returned exactly the expected 500 primes.")


if __name__ == "__main__":
    main()
