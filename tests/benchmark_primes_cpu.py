"""Compare warmed CPU timings for the GeoBasic, Python and C# prime examples."""

import argparse
import math
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EXAMPLES = ROOT / "examples"
CHECKSUM = 1071300


def run_program(command):
    result = subprocess.run(command, capture_output=True, text=True, timeout=120, check=True)
    lines = result.stdout.splitlines()
    if len(lines) != 2 or lines[0].strip() != str(CHECKSUM):
        raise RuntimeError(f"Unexpected prime checksum from {command[0]}: {result.stdout!r}")
    mean_ms = float(lines[1])
    if not math.isfinite(mean_ms) or mean_ms <= 0:
        raise RuntimeError(f"Invalid calculation timing from {command[0]}: {mean_ms}")
    return mean_ms


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, default=ROOT / "src/GeoBasic.Cli/bin/Release/net10.0/geobasic.exe")
    parser.add_argument("--csharp", type=Path, default=EXAMPLES / "primes-csharp/bin/Release/net10.0-windows/Primes.exe")
    parser.add_argument("--previous-runtime", type=Path, help="Also compile and run with a previous GeoBasic runtime")
    parser.add_argument("--runs", type=int, default=3)
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs must be positive")

    runtime = str(args.runtime.resolve())
    source = str(EXAMPLES / "primes-benchmark.bas")

    with tempfile.TemporaryDirectory(prefix="geobasic-primes-cpu-") as temp:
        bytecode = str(Path(temp) / "primes-benchmark.blc")
        subprocess.run([runtime, "compile", source, bytecode], check=True, capture_output=True)
        commands = {
            "GeoBasic interpreted": [runtime, "run", source],
            "GeoBasic compiled": [runtime, "run", bytecode],
            "Python": [sys.executable, str(EXAMPLES / "primes.py"), "--benchmark"],
            "C#": [str(args.csharp.resolve()), "--benchmark"],
            "C# checked Int64": [str(args.csharp.resolve()), "--benchmark64"],
        }
        if args.previous_runtime is not None:
            previous_runtime = str(args.previous_runtime.resolve())
            previous_bytecode = str(Path(temp) / "primes-benchmark-previous.blc")
            subprocess.run([previous_runtime, "compile", source, previous_bytecode], check=True, capture_output=True)
            commands["GeoBasic previous compiled"] = [previous_runtime, "run", previous_bytecode]

        results = {name: [] for name in commands}
        names = list(commands)
        for trial in range(args.runs):
            offset = trial % len(names)
            for name in names[offset:] + names[:offset]:
                mean_ms = run_program(commands[name])
                results[name].append(mean_ms)
                print(f"{trial + 1:2d} {name:27} {mean_ms:9.3f} ms", flush=True)

    print("\nMedian milliseconds per calculation")
    for name, trials in results.items():
        print(f"{name:27} {statistics.median(trials):9.3f} ms")
    print(f"All {args.runs * len(names)} runs returned the expected checksum of {CHECKSUM}.")


if __name__ == "__main__":
    main()
