"""Profile compilation stages from a disposable GeoBasic compiler snapshot.

The driver follows the public compiler pipeline and uses UtcNow at phase
boundaries. Its external time includes process startup and bytecode loading.
Nested timings describe parts of the enclosing phase and are not additive to it.
The C# compile provides a bytecode reference and a single diagnostic time;
use benchmark_compiler.py for repeated comparisons against the C# compiler.
"""

import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import statistics
import tempfile

from benchmark_compiler import BENCHMARK_CASES, COMPILER, copy_sources, fingerprint, invoke, prepare_cases, processor_name


DEFAULT_CASES = (
    "generated-medium", "generated-large", "self-compiler",
    "generic-interfaces", "source-modules", "compiled-modules",
)

DRIVER = '''Import CompilerSyntax
Import CompilerFrontend
Import CompilerLinker
Import CompilerSemantic
Import CompilerBackend

Sub Report(stage As String, started As DateTime)
    Print "PHASE " & stage & " " & ToStr(TotalSeconds(UtcNow() - started) * 1000)
End Sub

Dim source = FullPath(Trim(ReadLine()))
Dim output = FullPath(Trim(ReadLine()))
Dim overall = UtcNow()
Dim started = UtcNow()
Dim sourceText = ReadText(source)
Report("read", started)
started = UtcNow()
Dim tokens = New CompilerFrontend.Lexer(sourceText, source).Scan()
sourceText = ""
Report("lex", started)
started = UtcNow()
Dim rawTree = New CompilerFrontend.Parser(tokens).ParseProgram(source)
Report("parse", started)
Dim linkedEntry = rawTree
started = UtcNow()
If rawTree.ModuleName <> "" Then
    linkedEntry = New CompilerFrontend.Parser(tokens).ParseProgram(source)
End If
tokens = Nothing
Report("module-copy", started)
started = UtcNow()
Dim linker = New CompilerLinker.Linker()
Dim tree = linker.LinkTree(linkedEntry, source)
Report("link", started)
started = UtcNow()
CompilerSemantic.CheckProgram(tree)
Report("semantic", started)
started = UtcNow()
linker.VerifyImportedModules(tree)
Report("verify-imports", started)
Dim metadataTree = tree
Dim kind = 1
Dim moduleName = ""
If rawTree.ModuleName <> "" Then
    metadataTree = rawTree
    kind = 2
    moduleName = rawTree.ModuleName
End If
started = UtcNow()
Dim bodies = CompilerBackend.CompileBodies(tree, moduleName)
Report("emit", started)
started = UtcNow()
Dim artifact = CompilerBackend.BuildArtifact(metadataTree, kind, bodies)
Report("artifact", started)
started = UtcNow()
artifact.Save(output)
Report("save", started)
Report("total", overall)
'''


def driver_for(directory):
    backend = (directory / "CompilerBackend.bas").read_text(encoding="utf-8")
    if "    Function BuildEncodedArtifact(" not in backend:
        return DRIVER

    previous = """started = UtcNow()
If rawTree.ModuleName <> "" Then
    linkedEntry = New CompilerFrontend.Parser(tokens).ParseProgram(source)
End If
tokens = Nothing
Report("module-copy", started)"""
    snapshot = """tokens = Nothing
Dim moduleMetadata As BinaryData
started = UtcNow()
If rawTree.ModuleName <> "" Then
    moduleMetadata = BinaryUtf8(CompilerBackend.ProgramJson(rawTree))
End If
Report("module-metadata", started)"""
    build = """Dim artifact As BinaryData
If kind = 2 Then
    artifact = CompilerBackend.BuildModule(moduleMetadata, metadataTree.Span, bodies)
Else
    artifact = CompilerBackend.BuildArtifact(metadataTree, kind, bodies)
End If"""
    return DRIVER.replace(previous, snapshot).replace(
        "Dim artifact = CompilerBackend.BuildArtifact(metadataTree, kind, bodies)", build,
    )


def detail_report(name):
    return f'Print "DETAIL {name} " & ToStr(TotalSeconds(UtcNow() - profileStart) * 1000)'


def instrument_frontend(directory):
    path = directory / "CompilerFrontend.bas"
    source = path.read_text(encoding="utf-8")
    original = """        Dim lexer = New Lexer(source, sourceName)
        Dim parser = New Parser(lexer.Scan())
        Return parser.ParseProgram(sourceName)"""
    replacement = f"""        Dim profileStart = UtcNow()
        Dim lexer = New Lexer(source, sourceName)
        Dim tokens = lexer.Scan()
        {detail_report('dependency-lex')}
        profileStart = UtcNow()
        Dim parser = New Parser(tokens)
        Dim tree = parser.ParseProgram(sourceName)
        {detail_report('dependency-parse')}
        Return tree"""
    if source.count(original) != 1:
        return False
    path.write_text(source.replace(original, replacement), encoding="utf-8")
    return True


def instrument_backend(directory):
    path = directory / "CompilerBackend.bas"
    source = path.read_text(encoding="utf-8")
    start = source.find("    Function BuildEncodedArtifact(")
    encodes_metadata_in_wrapper = start >= 0
    if not encodes_metadata_in_wrapper:
        start = source.find("    Function BuildArtifact(")
    if start < 0:
        return False
    end = source.index("\n    End Function", start)
    body = source[start:end]
    loop_encoding = "        For Each body In bodies\n            AppendBody(parts, body)\n        Next body"
    shared_encoding = "        AppendCode(parts, bodies)"
    encoding = shared_encoding if shared_encoding in body else loop_encoding
    timer = "Dim profileStart" if encodes_metadata_in_wrapper else "profileStart"
    replacements = {
        encoding: (
            f"        {timer} = UtcNow()\n"
            f"{encoding}\n"
            f"        {detail_report('encode-instructions')}\n"
            "        profileStart = UtcNow()"
        ),
        "        Return BinaryConcat(artifact)": (
            "        Dim result = BinaryConcat(artifact)\n"
            f"        {detail_report('container-and-hash')}\n"
            "        Return result"
        ),
    }
    metadata = "        Dim metadata = BinaryUtf8(ProgramJson(tree))"
    timed_metadata = "        Dim profileStart = UtcNow()\n" + metadata + f"\n        {detail_report('metadata')}"
    if not encodes_metadata_in_wrapper:
        replacements[metadata] = timed_metadata
    if any(body.count(original) != 1 for original in replacements):
        return False
    for original, replacement in replacements.items():
        body = body.replace(original, replacement)
    source = source[:start] + body + source[end:]
    if encodes_metadata_in_wrapper:
        wrapper = "        Return BuildEncodedArtifact(BinaryUtf8(ProgramJson(tree)), tree.Span, kind, bodies)"
        if source.count(wrapper) != 1:
            return False
        source = source.replace(wrapper, timed_metadata + "\n" +
                                "        Return BuildEncodedArtifact(metadata, tree.Span, kind, bodies)")
    path.write_text(source, encoding="utf-8")
    return True


def parse_samples(stdout):
    phases = {}
    details = {}
    nested = {}
    pending = {}
    for line in stdout.splitlines():
        category, stage, elapsed = line.split()
        if category == "PHASE":
            if stage in phases:
                raise RuntimeError(f"Duplicate top-level phase: {stage}")
            phases[stage] = float(elapsed)
            for name, value in pending.items():
                nested[f"{stage}/{name}"] = value
            pending.clear()
        elif category == "DETAIL":
            details[stage] = details.get(stage, 0) + float(elapsed)
            pending[stage] = pending.get(stage, 0) + float(elapsed)
        else:
            raise RuntimeError(f"Unexpected profiling output: {line}")
    if pending or "total" not in phases:
        raise RuntimeError("Profile output ended before all phases were reported")
    return {"phases_ms": phases, "details_ms": details, "nested_ms": nested}


def median_stages(samples, group):
    return {name: statistics.median(sample[group][name] for sample in samples) for name in samples[0][group]}


def source_fingerprint(directory):
    digest = hashlib.sha256()
    for path in sorted(directory.glob("*.bas")):
        digest.update(path.name.encode("utf-8"))
        digest.update(b"\0")
        digest.update(path.read_bytes())
        digest.update(b"\0")
    return digest.hexdigest()


def profile_case(runtime, driver, source, destination, runs, timeout):
    reference = destination.with_name("reference.blc")
    reference_elapsed, _ = invoke([*runtime, "compile", source, reference], timeout=timeout)
    expected = fingerprint(reference)
    samples = []
    for _ in range(runs):
        if destination.exists():
            destination.unlink()
        elapsed, stdout = invoke([*runtime, "run", driver], stdin=f"{source}\n{destination}\n", timeout=timeout)
        if fingerprint(destination) != expected:
            raise RuntimeError(f"Profiled compiler output differs from the reference: {source}")
        sample = parse_samples(stdout)
        sample["process_ms"] = elapsed
        samples.append(sample)
    invoke([*runtime, "check", destination], timeout=timeout)
    return {
        "reference_ms": reference_elapsed,
        "artifact_bytes": expected[0],
        "artifact_sha256": expected[1],
        "samples": samples,
        "median_phases_ms": median_stages(samples, "phases_ms"),
        "median_details_ms": median_stages(samples, "details_ms"),
        "median_nested_ms": median_stages(samples, "nested_ms"),
        "median_process_ms": statistics.median(sample["process_ms"] for sample in samples),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--compiler-source", type=Path, default=COMPILER, help="Directory holding a compiler source snapshot")
    parser.add_argument("--target-compiler-source", type=Path,
                        help="Stable read-only source snapshot for self-compiler workload (defaults to a copy of the driver)")
    parser.add_argument("--case", action="append", choices=BENCHMARK_CASES)
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--timeout", type=int, default=600)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    if args.runs < 1 or args.timeout < 1:
        parser.error("--runs and --timeout must be positive")
    executable = args.runtime.resolve()
    if not executable.is_file():
        parser.error(f"Runtime does not exist: {executable}")
    if not (args.compiler_source / "main.bas").is_file():
        parser.error(f"Compiler entry source does not exist: {args.compiler_source / 'main.bas'}")
    if args.target_compiler_source and not (args.target_compiler_source / "main.bas").is_file():
        parser.error(f"Target compiler entry source does not exist: {args.target_compiler_source / 'main.bas'}")
    runtime = ["dotnet", str(executable)] if executable.suffix.lower() == ".dll" else [str(executable)]
    _, version = invoke([*runtime, "--help"], timeout=args.timeout)
    selected = args.case or DEFAULT_CASES
    results = {
        "timestamp_utc": datetime.now(timezone.utc).isoformat(),
        "processor": processor_name(),
        "runs": args.runs,
        "runtime": str(executable),
        "runtime_version": version.splitlines()[0],
        "timing": "Fresh-process elapsed wall time with internal phase boundaries; nested times are inclusive",
        "cases": {},
    }
    with tempfile.TemporaryDirectory(prefix="geobasic-compiler-profile-") as temporary:
        directory = Path(temporary)
        profiler = directory / "profiler-source"
        if args.target_compiler_source:
            target = args.target_compiler_source.resolve()
            if any(target.glob("*.blc")):
                parser.error("Stable target compiler source directory must contain source modules only")
            copy_sources(args.compiler_source, profiler)
        else:
            target = directory / "compiler-source"
            copy_sources(args.compiler_source, target)
            copy_sources(target, profiler)
        results["compiler_source_sha256"] = source_fingerprint(profiler)
        results["target_compiler_source_sha256"] = source_fingerprint(target)
        results["dependency_parse_details"] = instrument_frontend(profiler)
        results["artifact_details"] = instrument_backend(profiler)
        driver_source = profiler / "profile.bas"
        driver_source.write_text(driver_for(profiler), encoding="utf-8")
        driver = directory / "profile.blc"
        invoke([*runtime, "compile", driver_source, driver], timeout=args.timeout)
        cases = prepare_cases(runtime, directory, target / "main.bas", selected, args.timeout)
        print(f"{results['processor']} | {args.runs} samples (milliseconds)", flush=True)
        for name, (source, inputs, description) in cases.items():
            result = profile_case(runtime, driver, source, directory / "output.blc", args.runs, args.timeout)
            result["input_bytes"] = sum(path.stat().st_size for path in inputs)
            result["description"] = description
            results["cases"][name] = result
            print(f"{name}: process={result['median_process_ms']:.1f}, reference={result['reference_ms']:.1f}", flush=True)
            print("  " + "  ".join(f"{key}={value:.1f}" for key, value in result["median_phases_ms"].items()), flush=True)
            print("  nested: " + "  ".join(f"{key}={value:.1f}" for key, value in result["median_nested_ms"].items()), flush=True)
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
