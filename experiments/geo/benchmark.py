"""Time the M1 query grid and record per-process peak resident memory."""
import argparse
from datetime import datetime
import os
from pathlib import Path
from statistics import median
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent


def measure(command, env):
    # As in tests/data_stream.py, read this child's peak only. Cumulative child
    # usage also counts the compiler and other benchmark modes.
    with tempfile.TemporaryFile() as log, subprocess.Popen(
            command, cwd=HERE, env=env, stdout=log, stderr=subprocess.STDOUT) as child:
        if os.name == "nt":
            import ctypes as ct

            class Counters(ct.Structure):
                _fields_ = [("cb", ct.c_uint32), ("faults", ct.c_uint32),
                            ("peak", ct.c_size_t), ("rest", ct.c_size_t * 7)]

            child.wait(timeout=180)
            counters = Counters()
            counters.cb = ct.sizeof(counters)
            if not ct.windll.psapi.GetProcessMemoryInfo(
                    ct.c_void_p(int(child._handle)), ct.byref(counters), counters.cb):
                raise ct.WinError()
            peak = counters.peak
        else:
            _, status, usage = os.wait4(child.pid, 0)
            child.returncode = os.waitstatus_to_exitcode(status)
            peak = usage.ru_maxrss * (1 if sys.platform == "darwin" else 1024)
        log.seek(0)
        output = log.read().decode("utf-8").strip()
        if child.returncode:
            raise RuntimeError(output)
        return output.splitlines(), peak / 1048576


def run(command, image, env, mode):
    lines, peak = measure([*command, "run", image, mode], env)
    expected = "0 0 0" if mode == "prepare" else "539 208 4104"
    if len(lines) != 4 or lines[3] != expected:
        raise RuntimeError(f"{mode} gave {lines}, expected three timestamps and {expected}")
    # Now() is UTC with seven decimal places. Keep microseconds on Python 3.9+.
    start, ready, end = [datetime.fromisoformat(t[:26]) for t in lines[:3]]
    if not start <= ready <= end:
        raise RuntimeError("Wall clock moved backwards")
    return (ready - start).total_seconds() * 1000, (end - ready).total_seconds() * 1000, peak


def benchmark(compilers, runs, work):
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(work / "empty"))
    first = None
    for index, path in enumerate(compilers):
        command = (["dotnet"] if path.suffix.lower() == ".dll" else []) + [str(path.resolve(strict=True))]
        image = work / f"benchmark-{index}.blc"
        subprocess.run([*command, "compile", "benchmark.bas", image], cwd=HERE, env=env,
                       check=True, timeout=180)
        if first is None:
            first = image.read_bytes()
        elif image.read_bytes() != first:
            raise RuntimeError("Compilers produced different benchmark bytecode")
        samples = {"prepare": [], "prepared": [], "reference": []}
        for _ in range(runs):
            for mode, rows in samples.items():
                rows.append(run(command, image, env, mode))
        print(path.name, "median of", runs, "fresh processes per mode")
        print("mode       prepare_ms    query_ms    peak_MiB")
        for mode, rows in samples.items():
            build, query, peak = map(median, zip(*rows))
            prep = "-" if mode == "reference" else f"{build:.2f}"
            scan = "-" if mode == "prepare" else f"{query:.2f}"
            print(f"{mode:10} {prep:>10} {scan:>11} {peak:>11.2f}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compilers", nargs="+", type=Path)
    parser.add_argument("--runs", type=int, default=3)
    options = parser.parse_args()
    if options.runs < 1:
        parser.error("--runs must be at least 1")
    with tempfile.TemporaryDirectory(prefix="GeoBasic measurement ") as folder:
        benchmark(options.compilers, options.runs, Path(folder))
