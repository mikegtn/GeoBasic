"""Measure two compiler/runtime revisions on identical inputs with C# controls."""

import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import platform
import statistics
import tempfile

import benchmark_compiler as bench


DEFAULT_CASES = ("procedural", "generic-interfaces", "generated-large", "large-artifact", "self-compiler")
ORDERS = (
    (("baseline", "reference"), ("candidate", "reference"), ("baseline", "self_hosted"), ("candidate", "self_hosted")),
    (("candidate", "self_hosted"), ("baseline", "self_hosted"), ("candidate", "reference"), ("baseline", "reference")),
    (("baseline", "self_hosted"), ("candidate", "self_hosted"), ("candidate", "reference"), ("baseline", "reference")),
    (("baseline", "reference"), ("candidate", "reference"), ("candidate", "self_hosted"), ("baseline", "self_hosted")),
)


def runtime_command(executable):
    return ["dotnet", str(executable)] if executable.suffix.lower() == ".dll" else [str(executable)]


def bootstrap(definitions, directory, timeout):
    compilers = {}
    variants = {}
    for variant, (executable, source) in definitions.items():
        copy = directory / ("driver-base" if variant == "baseline" else "driver-next")
        bench.copy_sources(source, copy)
        runtime = runtime_command(executable)
        artifact = directory / f"{variant}.blc"
        bench.invoke([*runtime, "compile", copy / "main.bas", artifact], timeout=timeout)
        bench.invoke([*runtime, "check", artifact], timeout=timeout)
        size, digest = bench.fingerprint(artifact)
        _, version = bench.invoke([*runtime, "--help"], timeout=timeout)
        core = executable.parent / "GeoBasic.Core.dll"
        variants[variant] = {
            "runtime": str(executable),
            "runtime_version": version.splitlines()[0],
            "runtime_sha256": bench.fingerprint(executable)[1],
            "runtime_core_sha256": bench.fingerprint(core)[1] if core.is_file() else None,
            "compiler_source_directory": str(source),
            "compiler_source_fingerprint": bench.source_tree_fingerprint(copy),
            "bootstrapped_compiler_bytes": size,
            "bootstrapped_compiler_sha256": digest,
        }
        compilers[variant] = runtime, artifact
    return compilers, variants


def measure_case(compilers, source, destination, runs, case_index, timeout):
    expected = None
    rounds = []
    samples = {variant: {mode: [] for mode in bench.MODES} for variant in compilers}
    for iteration in range(-1, runs):
        order = ORDERS[0] if iteration == -1 else ORDERS[iteration % len(ORDERS)]
        if iteration >= 0 and case_index % 2:
            order = order[::-1]
        observed_round = []
        for variant, mode in order:
            runtime, compiler = compilers[variant]
            if destination.exists():
                destination.unlink()
            if mode == "reference":
                elapsed, _ = bench.invoke([*runtime, "compile", source, destination], timeout=timeout)
            else:
                elapsed, _ = bench.invoke(
                    [*runtime, "run", compiler], stdin=f"{source}\n{destination}\n", timeout=timeout,
                )
            observed = bench.fingerprint(destination)
            if expected is None:
                expected = observed
            if observed != expected:
                raise RuntimeError(f"Artifact mismatch {source} {variant} {mode}: {observed} != {expected}")
            if iteration == -1:
                bench.invoke([*runtime, "check", destination], timeout=timeout)
            else:
                samples[variant][mode].append(elapsed)
                observed_round.append({"variant": variant, "mode": mode, "elapsed_ms": elapsed})
        if iteration >= 0:
            rounds.append(observed_round)

    measurements = {
        variant: {
            mode: {"samples_ms": values, "median_ms": statistics.median(values)}
            for mode, values in modes.items()
        }
        for variant, modes in samples.items()
    }
    paired_speedups = {
        mode: [a / b for a, b in zip(samples["baseline"][mode], samples["candidate"][mode])]
        for mode in bench.MODES
    }
    return {
        "artifact_bytes": expected[0],
        "artifact_sha256": expected[1],
        "rounds": rounds,
        "measurements": measurements,
        "paired_speedup": {
            mode: {"samples": values, "median": statistics.median(values)}
            for mode, values in paired_speedups.items()
        },
        "self_hosted_time_ratio_to_reference": {
            variant: modes["self_hosted"]["median_ms"] / modes["reference"]["median_ms"]
            for variant, modes in measurements.items()
        },
        "self_hosted_median_time_speedup": (
            measurements["baseline"]["self_hosted"]["median_ms"] /
            measurements["candidate"]["self_hosted"]["median_ms"]
        ),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline-runtime", type=Path, required=True)
    parser.add_argument("--baseline-compiler-source", type=Path, required=True)
    parser.add_argument("--runtime", type=Path, required=True, help="Candidate runtime executable or DLL")
    parser.add_argument("--compiler-source", type=Path, default=bench.COMPILER, help="Candidate compiler source directory")
    parser.add_argument("--target-compiler-source", type=Path, required=True, help="Fixed source-only self-compiler workload")
    parser.add_argument("--case", action="append", choices=bench.BENCHMARK_CASES)
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--timeout", type=int, default=600)
    parser.add_argument("--json", type=Path, required=True)
    args = parser.parse_args()
    if args.runs < 1 or args.timeout < 1:
        parser.error("--runs and --timeout must be positive")
    definitions = {
        "baseline": (args.baseline_runtime.resolve(), args.baseline_compiler_source.resolve()),
        "candidate": (args.runtime.resolve(), args.compiler_source.resolve()),
    }
    target = args.target_compiler_source.resolve()
    for runtime, source in definitions.values():
        if not runtime.is_file():
            parser.error(f"Runtime does not exist: {runtime}")
        if not (source / "main.bas").is_file():
            parser.error(f"Compiler source directory must contain main.bas: {source}")
    if not (target / "main.bas").is_file() or any(target.glob("*.blc")):
        parser.error(f"Fixed target must contain main.bas and source modules only: {target}")
    selected = list(dict.fromkeys(args.case or DEFAULT_CASES))
    target_fingerprint = bench.source_tree_fingerprint(target)
    report = {
        "timestamp_utc": datetime.now(timezone.utc).isoformat(),
        "platform": platform.platform(),
        "processor": bench.processor_name(),
        "machine": platform.machine(),
        "runs": args.runs,
        "warmup_runs_per_variant_and_mode": 1,
        "timing": (
            "Fresh-process elapsed wall time including startup and output write. "
            "One C# and GeoBasic sample for each driver/runtime variant per round, "
            "with baseline and candidate samples of the same mode adjacent. "
            "Orders reverse and rotate to reduce host drift. The four variants use "
            "the same source and absent destination path, and all artifacts match SHA-256. "
            "Source fixtures, driver bootstrapping, hashing and preflight checks are outside timed samples."
        ),
        "target_compiler_source_directory": str(target),
        "target_compiler_source_fingerprint": target_fingerprint,
        "cases": {},
    }
    with tempfile.TemporaryDirectory(prefix="geobasic-paired-bench-") as temporary:
        directory = Path(temporary)
        compilers, report["variants"] = bootstrap(definitions, directory, args.timeout)
        cases = bench.prepare_cases(compilers["baseline"][0], directory, target / "main.bas", selected, args.timeout)
        destination = directory / "output.blc"
        print(report["processor"], report["platform"], flush=True)
        print("Paired fresh-process medians in ms; ratios are baseline / candidate.", flush=True)
        print(f"{'Case':24} {'C# old':>10} {'C# new':>10} {'Geo old':>10} {'Geo new':>10} {'Geo speedup':>12}", flush=True)
        for case_index, (name, (source, inputs, description)) in enumerate(cases.items()):
            summary = measure_case(compilers, source, destination, args.runs, case_index, args.timeout)
            summary["description"] = description
            summary["input_bytes"] = sum(path.stat().st_size for path in inputs)
            summary["input_files"] = len(inputs)
            report["cases"][name] = summary
            old = summary["measurements"]["baseline"]
            new = summary["measurements"]["candidate"]
            print(
                f"{name:24} {old['reference']['median_ms']:10.1f} {new['reference']['median_ms']:10.1f} "
                f"{old['self_hosted']['median_ms']:10.1f} {new['self_hosted']['median_ms']:10.1f} "
                f"{summary['self_hosted_median_time_speedup']:11.2f}x", flush=True)
        if bench.source_tree_fingerprint(target) != target_fingerprint:
            raise RuntimeError("Fixed compiler target changed during benchmark.")
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"All {len(selected) * args.runs * 4} timed artifacts were identical across the four variants. {args.json}", flush=True)


if __name__ == "__main__":
    main()
