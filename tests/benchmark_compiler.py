"""Measure fresh-process compilation time and verify matching bytecode."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import statistics
import subprocess
import tempfile
import time


ROOT = Path(__file__).resolve().parents[1]
EXAMPLES = ROOT / "examples"
COMPILER = ROOT / "compiler"
CASES = (
    "procedural",
    "generic-interfaces",
    "source-modules",
    "compiled-modules",
    "generated-medium",
    "generated-large",
    "large-artifact",
    "self-compiler",
)
BENCHMARK_CASES = CASES + (
    "wide-imports", "named-module-large", "large-source-imports", "layered-source-imports",
)
MODES = ("reference", "self_hosted")


def invoke(command, *, stdin="", timeout=600):
    started = time.perf_counter_ns()
    result = subprocess.run(
        [str(argument) for argument in command], cwd=ROOT, input=stdin,
        capture_output=True, text=True, encoding="utf-8", timeout=timeout,
        check=False,
    )
    elapsed_ms = (time.perf_counter_ns() - started) / 1_000_000
    if result.returncode:
        raise RuntimeError(
            f"{' '.join(str(argument) for argument in command)} "
            f"returned {result.returncode}\n{result.stdout}\n{result.stderr}"
        )
    return elapsed_ms, result.stdout


def fingerprint(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return path.stat().st_size, digest.hexdigest()


def processor_name():
    if platform.system() == "Windows":
        import winreg

        try:
            with winreg.OpenKey(
                winreg.HKEY_LOCAL_MACHINE, r"HARDWARE\DESCRIPTION\System\CentralProcessor\0"
            ) as key:
                name, _ = winreg.QueryValueEx(key, "ProcessorNameString")
                return name.strip()
        except OSError:
            pass
    return platform.processor() or platform.machine()


def source_fixture(directory, statements):
    source = directory / "main.bas"
    with source.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("Dim total As Integer = 0\n")
        for index in range(statements):
            stream.write(f"total = total + {index % 1000}\n")
        stream.write("Print total\n")
    return source


def large_artifact_fixture(directory):
    source = directory / "main.bas"
    mib = 1024 * 1024
    chunks = [4 * mib] * 8 + [3 * mib]
    with source.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("Dim total As Integer = 0\n")
        for size in chunks:
            stream.write('total = total + Len("')
            stream.write("x" * size)
            stream.write('")\n')
        stream.write("Print total\n")
    return source


def wide_imports_fixture(directory):
    sources = []
    for index in range(24):
        name = f"FixtureModule{index:02d}"
        module = directory / f"{name}.bas"
        module.write_text(
            f"Module {name}\nFunction Value() As Integer\nReturn {index}\nEnd Function\nEnd Module\n",
            encoding="utf-8",
        )
        sources.append(module)
    for index in range(1600):
        (directory / f"Unrelated{index:04d}.txt").touch()
    entry = directory / "main.bas"
    entry.write_text(
        "".join(f"Import {module.stem}\n" for module in sources) + "Print FixtureModule23.Value()\n",
        encoding="utf-8",
    )
    return entry, [entry, *sources], "24 named imports in a directory with 1,600 unrelated files"


def named_module_fixture(directory):
    source = directory / "FixtureModule.bas"
    with source.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write("Module FixtureModule\nFunction Sum() As Integer\nDim total As Integer = 0\n")
        stream.write("total = total + 1\n" * 3000)
        stream.write("Return total\nEnd Function\nEnd Module\n")
    return source


def write_demand_module(path, service, service_number, feeder, shared_weights):
    zones = range(1, 97)
    with path.open("w", encoding="utf-8", newline="\n") as stream:
        stream.write(f"Module {path.stem}\n")
        if feeder:
            stream.write(f"    Import Demand{feeder}\n")
        if shared_weights:
            stream.write("    Import DemandWeights\n")
        for zone in zones:
            peak_allowance = 4 + (service_number * 3 + zone) % 13
            peak = f"DemandWeights.AdjustPeakAllowance({peak_allowance})" if shared_weights else str(peak_allowance)
            stream.write(f"""
    Function Forecast{service}Zone{zone:02d}(passengers As Integer, seats As Integer) As Integer
        Dim peakAllowance As Integer = {peak}
        Dim reservedSeats As Integer = {2 + zone % 5}
        Dim carried As Integer = 0
        Dim deferred As Integer = 0
        For period As Integer = 1 To 4
            Dim arrivals As Integer = passengers + period * {1 + zone % 4}
            If period = 2 Or period = 3 Then
                arrivals = arrivals + peakAllowance
            End If
            Dim available As Integer = seats - reservedSeats
            If period = 4 Then
                available = seats
            End If
            Dim demand As Integer = arrivals + deferred
            Dim boarded As Integer = demand
            If demand > available Then
                boarded = available
            End If
            deferred = demand - boarded
            carried = carried + boarded
        Next period
        Dim reliefSeats As Integer = seats - reservedSeats
        Dim reliefBoarded As Integer = deferred
        If deferred > reliefSeats Then
            reliefBoarded = reliefSeats
        End If
        Return carried + reliefBoarded
    End Function
""")
        stream.write(f"\n    Function Forecast{service}(passengers As Integer) As Integer\n")
        stream.write("        Dim total As Integer = 0\n")
        for zone in zones:
            stream.write(
                f"        total = total + Forecast{service}Zone{zone:02d}(passengers + {zone}, {75 + zone % 10})\n"
            )
        if feeder:
            stream.write(f"        total = total + Demand{feeder}.Forecast{feeder}(passengers)\n")
        stream.write("        Return total\n    End Function\nEnd Module\n")


def large_source_imports_fixture(directory, *, layered):
    services = ("Rail", "Tram", "Ferry", "Metro", "Coach", "Bus", "Shuttle", "Taxi")
    feeder_by_service = dict(zip(services[:4], services[4:])) if layered else {}
    sources = []
    for service_number, service in enumerate(services):
        source = directory / f"Demand{service}.bas"
        write_demand_module(source, service, service_number, feeder_by_service.get(service), layered)
        sources.append(source)
    if layered:
        weights = directory / "DemandWeights.bas"
        weights.write_text(
            "Module DemandWeights\n"
            "    Function AdjustPeakAllowance(allowance As Integer) As Integer\n"
            "        Return allowance + 3\n"
            "    End Function\n"
            "End Module\n",
            encoding="utf-8", newline="\n",
        )
        sources.append(weights)

    direct_imports = services[:4] if layered else services
    entry = directory / "main.bas"
    with entry.open("w", encoding="utf-8", newline="\n") as stream:
        for service in direct_imports:
            stream.write(f"Import Demand{service}\n")
        stream.write("\nDim total As Integer = 0\n")
        for service in direct_imports:
            stream.write(f"total = total + Demand{service}.Forecast{service}(48)\n")
        stream.write("Print total\n")

    description = (
        "Eight passenger demand modules in two import layers with one shared dependency"
        if layered else "Eight independent source imports, each forecasting passenger demand in 96 zones"
    )
    return entry, [entry, *sources], description


def copy_sources(source, destination):
    destination.mkdir()
    for path in source.glob("*.bas"):
        shutil.copyfile(path, destination / path.name)


def source_tree_fingerprint(directory):
    files = []
    for path in sorted(directory.glob("*.bas"), key=lambda path: path.name):
        size, digest = fingerprint(path)
        files.append({"name": path.name, "bytes": size, "sha256": digest})
    manifest = json.dumps(files, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return {"sha256": hashlib.sha256(manifest).hexdigest(), "files": files}


def prepare_cases(runtime, directory, target_source, selected, timeout):
    cases = {}
    for name in selected:
        if name == "self-compiler":
            cases[name] = (
                target_source, list(target_source.parent.glob("*.bas")),
                "The complete GeoBasic compiler and its source imports",
            )
            continue

        fixture = directory / name
        if name in ("source-modules", "compiled-modules"):
            copy_sources(EXAMPLES / "modules", fixture)
            source = fixture / "main.bas"
            if name == "compiled-modules":
                for module in ("Contracts", "Vehicles", "Reporting"):
                    module_source = fixture / f"{module}.bas"
                    invoke([*runtime, "compile", module_source, module_source.with_suffix(".blc")], timeout=timeout)
                source.write_text(
                    source.read_text(encoding="utf-8").replace('"Reporting.bas"', '"Reporting.blc"'),
                    encoding="utf-8",
                )
                for module in ("Contracts", "Vehicles", "Reporting"):
                    (fixture / f"{module}.bas").unlink()
                inputs = [source, *fixture.glob("*.blc")]
                description = "Standalone entry with three compiled-only module dependencies"
            else:
                inputs = list(fixture.glob("*.bas"))
                description = "Multi-file program with source imports"
            cases[name] = source, inputs, description
            continue

        fixture.mkdir()
        if name == "wide-imports":
            cases[name] = wide_imports_fixture(fixture)
            continue
        if name in ("large-source-imports", "layered-source-imports"):
            cases[name] = large_source_imports_fixture(fixture, layered=name == "layered-source-imports")
            continue
        if name in ("generated-medium", "generated-large"):
            statements = 1000 if name == "generated-medium" else 5000
            source = source_fixture(fixture, statements)
            description = f"Generated program containing {statements:,} arithmetic assignments"
        elif name == "large-artifact":
            source = large_artifact_fixture(fixture)
            description = "35 MiB of string literals, producing bytecode above the old 64 MiB limit"
        elif name == "named-module-large":
            source = named_module_fixture(fixture)
            description = "Named module containing 3,000 arithmetic assignments"
        else:
            source = fixture / f"{name}.bas"
            shutil.copyfile(EXAMPLES / source.name, source)
            description = (
                "Small procedural example with a function, loop and conditional"
                if name == "procedural"
                else "Abstract classes, generic interfaces, overrides and constrained generic methods"
            )
        cases[name] = source, [source], description
    return cases


def measure_case(runtime, compiler, source, destination, runs, case_number, timeout):
    samples = {mode: [] for mode in MODES}
    expected = None

    # Each preflight and timed sample gets its own process and the same absent
    # destination. No verification, hashing or fixture construction is timed.
    for repetition in range(-1, runs):
        order = MODES if repetition == -1 or (repetition + case_number) % 2 == 0 else MODES[::-1]
        for mode in order:
            if destination.exists():
                destination.unlink()
            if mode == "reference":
                elapsed_ms, _ = invoke([*runtime, "compile", source, destination], timeout=timeout)
            else:
                elapsed_ms, _ = invoke(
                    [*runtime, "run", compiler], stdin=f"{source}\n{destination}\n", timeout=timeout,
                )
            observed = fingerprint(destination)
            if expected is None:
                expected = observed
            elif observed != expected:
                raise RuntimeError(
                    f"Bytecode mismatch for {source.name} ({mode}): "
                    f"expected {expected}, got {observed}"
                )
            if repetition == -1:
                invoke([*runtime, "check", destination], timeout=timeout)
            else:
                samples[mode].append(elapsed_ms)

    measurements = {
        mode: {"samples_ms": values, "median_ms": statistics.median(values)}
        for mode, values in samples.items()
    }
    return {
        "artifact_bytes": expected[0],
        "artifact_sha256": expected[1],
        "measurements": measurements,
        "self_hosted_to_reference_ratio": (
            measurements["self_hosted"]["median_ms"] / measurements["reference"]["median_ms"]
        ),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", required=True, type=Path, help="GeoBasic executable or CLI DLL")
    parser.add_argument("--compiler-source", type=Path, default=COMPILER,
                        help="Directory containing the compiler .bas files used to build the benchmark driver")
    parser.add_argument("--target-compiler-source", type=Path,
                        help="Fixed source-only directory to compile in the self-compiler case")
    parser.add_argument("--runs", type=int, default=3, help="Timed samples per compiler and case")
    parser.add_argument("--case", action="append", choices=BENCHMARK_CASES, help="Select individual benchmark cases")
    parser.add_argument("--timeout", type=int, default=600, help="Per-process timeout in seconds")
    parser.add_argument("--json", type=Path, help="Write all samples and environment details")
    args = parser.parse_args()
    if args.runs < 1 or args.timeout < 1:
        parser.error("--runs and --timeout must be positive")
    executable = args.runtime.resolve()
    if not executable.is_file():
        parser.error(f"Runtime does not exist: {executable}")
    driver_directory = args.compiler_source.resolve()
    target_directory = args.target_compiler_source.resolve() if args.target_compiler_source else None
    for label, source_directory in (("Compiler", driver_directory), ("Target compiler", target_directory)):
        if source_directory is not None and not (source_directory / "main.bas").is_file():
            parser.error(f"{label} source directory must contain main.bas: {source_directory}")
    if target_directory is not None and any(target_directory.glob("*.blc")):
        parser.error(f"Fixed target compiler directory contains compiled modules: {target_directory}")
    runtime = ["dotnet", str(executable)] if executable.suffix.lower() == ".dll" else [str(executable)]
    selected = [name for name in BENCHMARK_CASES if name in (args.case or CASES)]
    _, version = invoke([*runtime, "--help"], timeout=args.timeout)
    results = {
        "timestamp_utc": datetime.now(timezone.utc).isoformat(),
        "runtime": str(executable),
        "runtime_version": version.splitlines()[0],
        "compiler_source_directory": str(driver_directory),
        "target_compiler_source_directory": str(target_directory or driver_directory),
        "platform": platform.platform(),
        "machine": platform.machine(),
        "processor": processor_name(),
        "logical_cpus": os.cpu_count(),
        "runs": args.runs,
        "warmup_runs_per_mode": 1,
        "timing": "Fresh process elapsed wall time, including runtime startup and output write",
        "cases": {},
    }

    with tempfile.TemporaryDirectory(prefix="geobasic-compiler-bench-") as temporary:
        directory = Path(temporary)
        copy_sources(driver_directory, directory / "compiler-source")
        compiler_source = directory / "compiler-source" / "main.bas"
        target_source = target_directory / "main.bas" if target_directory is not None else compiler_source
        results["compiler_source_fingerprint"] = source_tree_fingerprint(compiler_source.parent)
        results["target_compiler_source_fingerprint"] = source_tree_fingerprint(target_source.parent)
        compiler = directory / "compiler.blc"
        invoke([*runtime, "compile", compiler_source, compiler], timeout=args.timeout)
        invoke([*runtime, "check", compiler], timeout=args.timeout)
        results["bootstrapped_compiler_bytes"], results["bootstrapped_compiler_sha256"] = fingerprint(compiler)

        cases = prepare_cases(runtime, directory, target_source, selected, args.timeout)
        destination = directory / "output.blc"
        print(
            f"{results['runtime_version']} | {results['processor']} | {results['platform']} | "
            f"{args.runs} samples per compiler", flush=True,
        )
        print("Fresh-process wall time in milliseconds (median); bytecode verified outside timing.", flush=True)
        print(f"{'Case':24} {'Input KiB':>10} {'Output KiB':>11} {'C#':>11} {'GeoBasic':>11} {'Ratio':>8}", flush=True)
        for case_number, (name, (source, inputs, description)) in enumerate(cases.items()):
            measured = measure_case(runtime, compiler, source, destination, args.runs, case_number, args.timeout)
            measured["description"] = description
            measured["input_bytes"] = sum(path.stat().st_size for path in inputs)
            measured["input_files"] = len(inputs)
            results["cases"][name] = measured
            print(
                f"{name:24} {measured['input_bytes'] / 1024:10.1f} "
                f"{measured['artifact_bytes'] / 1024:11.1f} "
                f"{measured['measurements']['reference']['median_ms']:11.1f} "
                f"{measured['measurements']['self_hosted']['median_ms']:11.1f} "
                f"{measured['self_hosted_to_reference_ratio']:7.2f}x", flush=True,
            )
        if source_tree_fingerprint(target_source.parent) != results["target_compiler_source_fingerprint"]:
            raise RuntimeError("The target compiler sources changed during the benchmark.")

    print(f"All {len(results['cases']) * len(MODES) * args.runs} timed artifacts matched their reference SHA-256.")
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
