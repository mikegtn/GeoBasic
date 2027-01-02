"""Compare the bootstrap compiler with the C# CLI using the M0 contracts.

From the repository root run python tests/m1_conformance.py path/to/geobasic.dll.
Pass --bootstrap to also rebuild the self-hosted compiler through two stages.
"""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


def run(*args, request=None, error_line=None):
    result = subprocess.run(["dotnet", cli, *args], capture_output=True, encoding="utf-8",
                            input=None if request is None else json.dumps(request) + "\n", cwd=work, timeout=240)
    if error_line is not None:
        diagnostic = result.stderr + result.stdout
        prefix = re.escape(request["source"]) if request else ""
        if not result.returncode or not re.search(rf"{prefix}:{error_line}:\d+:", diagnostic):
            raise AssertionError(f"expected failure on line {error_line}, got {diagnostic[:450]}")
    elif result.returncode:
        raise AssertionError((result.stderr + result.stdout)[:600])
    return result.stdout


def self_compile(compiler, source, target, line=None):
    run("run", compiler, request={"command": "compile", "source": str(source), "output": str(target)},
        error_line=line)


def same(a, b):
    if a.read_bytes() != b.read_bytes():
        raise AssertionError(f"{a.name} and {b.name} differ")


def check(case):
    path = work / (case["id"] + ".bas")
    path.write_text(case["source"], encoding="utf-8")
    reject = case.get("line") if case.get("phase") == "check" else None
    run("check", path, error_line=reject)
    ref, own = path.with_suffix(".ref.blc"), path.with_suffix(".self.blc")
    run("compile", path, ref, error_line=reject)
    self_compile(stage1, path, own, reject)
    if reject is not None:
        return
    same(ref, own)
    run("check", own)
    for source in (path, ref, own):
        output = run("run", source, error_line=case.get("line"))
        if "stdout" in case and output != case["stdout"]:
            raise AssertionError(f"unexpected {source.name} output {output!r}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("cli", type=Path)
    parser.add_argument("--bootstrap", action="store_true")
    args = parser.parse_args()
    cli = args.cli.resolve(strict=True)
    root = Path(__file__).resolve().parents[1]
    fixtures = root / "tests/fixtures/m0-data"
    cases = json.loads((fixtures / "cases.json").read_text(encoding="utf-8"))
    cases += json.loads((fixtures.parent / "m1-data/extra.json").read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory() as scratch:
        work = Path(scratch)
        shutil.copy(fixtures / "small.csv", work)
        stage1 = work / "stage1.blc"
        command = root / "compiler/command.bas"
        run("compile", command, stage1)
        if args.bootstrap:
            stage2, stage3 = work / "stage2.blc", work / "stage3.blc"
            self_compile(stage1, command, stage2)
            same(stage1, stage2)
            self_compile(stage2, command, stage3)
            same(stage2, stage3)
            print("PASS identical compiler generations", flush=True)
        failed = 0
        for case in cases:
            if case["id"] in {"data-csv", "data-xlsx", "broken-csv"}:
                continue  # exercised against both installed commands by data_module_test.py
            try:
                check(case)
                print("PASS", case["id"], flush=True)
            except AssertionError as exc:
                print("FAIL", case["id"], exc, flush=True)
                failed += 1
        raise SystemExit(bool(failed))
