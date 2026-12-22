"""Compare array allocation, writes and primitive routine-call costs in compiled GeoBasic."""

import argparse
import math
import statistics
import subprocess
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]

# Source is compiled once by the first runtime; all runtimes execute the same
# verified, portable .blc files. The numbers are means over many operations.
CASES = {
    "allocate array": ("""Function Work(n As Integer) As Integer
    Dim values = New Integer[n]
    Return values.Length
End Function""", 500, 20000, 500),
    "allocate and fill": ("""Function Work(n As Integer) As Integer
    Dim values = New Integer[n]
    For i As Integer = 0 To n - 1
        values[i] = i
    Next i
    Return values[n - 1]
End Function""", 500, 10000, 499),
    "1000 leaf calls": ("""Function Increment(value As Integer) As Integer
    Return value + 1
End Function
Function Work(n As Integer) As Integer
    Dim total As Integer = 0
    For i As Integer = 0 To n - 1
        total = total + Increment(i)
    Next i
    Return total
End Function""", 1000, 10000, 500500),
    "1000 inline additions": ("""Function Work(n As Integer) As Integer
    Dim total As Integer = 0
    For i As Integer = 0 To n - 1
        total = total + (i + 1)
    Next i
    Return total
End Function""", 1000, 10000, 500500),
}


def source_for(body, size, repetitions):
    return f"""{body}
Dim checksum As Integer = 0
For warmup As Integer = 1 To 20
    checksum = Work({size})
Next warmup
Dim started = UtcNow()
checksum = 0
For iteration As Integer = 1 To {repetitions}
    checksum = checksum + Work({size})
Next iteration
Print checksum
Print TotalSeconds(UtcNow() - started) * 1000 / {repetitions}
"""


def run(command, checksum):
    result = subprocess.run(command, capture_output=True, text=True, check=True, timeout=120)
    lines = result.stdout.splitlines()
    if len(lines) != 2 or lines[0] != str(checksum):
        raise RuntimeError(f"Unexpected benchmark result: {result.stdout!r}")
    elapsed = float(lines[1])
    if not math.isfinite(elapsed) or elapsed <= 0:
        raise RuntimeError(f"Invalid timing: {elapsed}")
    return elapsed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, default=ROOT / "src/GeoBasic.Cli/bin/Release/net10.0/geobasic.exe")
    parser.add_argument("--previous-runtime", type=Path)
    parser.add_argument("--arrays-only-runtime", type=Path,
                        help="Optional diagnostic build with compact arrays and routine inlining disabled")
    parser.add_argument("--runs", type=int, default=3)
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs must be positive")
    runtimes = {"current": str(args.runtime.resolve())}
    if args.previous_runtime:
        runtimes["previous"] = str(args.previous_runtime.resolve())
    if args.arrays_only_runtime:
        runtimes["arrays-only"] = str(args.arrays_only_runtime.resolve())
    results = {(case, runtime): [] for case in CASES for runtime in runtimes}

    with tempfile.TemporaryDirectory(prefix="geobasic-hotspots-") as temp:
        for number, (case, (body, size, repetitions, value)) in enumerate(CASES.items()):
            source = Path(temp) / f"case-{number}.bas"
            bytecode = source.with_suffix(".blc")
            source.write_text(source_for(body, size, repetitions), encoding="utf-8")
            subprocess.run([runtimes["current"], "compile", str(source), str(bytecode)], check=True, capture_output=True)
            for trial in range(args.runs):
                order = list(runtimes) if trial % 2 == 0 else list(reversed(runtimes))
                for name in order:
                    elapsed = run([runtimes[name], "run", str(bytecode)], repetitions * value)
                    results[(case, name)].append(elapsed)
                    print(f"{case:24} {name:8} {trial + 1:2d} {elapsed:10.5f} ms", flush=True)

    print("\nMedian milliseconds per Work call")
    for case in CASES:
        for name in runtimes:
            print(f"{case:24} {name:8} {statistics.median(results[(case, name)]):10.5f}")


if __name__ == "__main__":
    main()
