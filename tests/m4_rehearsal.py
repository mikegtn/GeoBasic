"""Run the pinned, synthetic LA Spend checks offline. Never read live council files."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import subprocess
import tempfile

APPLICATION = "27c332e90c10adee7568e49fb7d77928ce07a8ad"
CASES = ("spend", "tests/intake", "tests/payments", "tests/workflow", "tests/profiles")
VERSION = "GeoBasic 0.53.0"


def exercise(repo, commands, work, jobs):
    def git(*args):
        return subprocess.check_output(["git", "-C", repo, *args], text=True).strip()

    if git("rev-parse", "HEAD") != APPLICATION or git("status", "--porcelain", "--ignored"):
        raise SystemExit("Use a fresh local LA Spend clone at " + APPLICATION)
    print("Testing LA Spend", APPLICATION, flush=True)

    def execute(command, *args):
        env = dict(os.environ, GEOBASIC_MODULE_STORE=str(work / "empty"))
        run = subprocess.run([command, *args], cwd=repo, env=env, capture_output=True,
                             encoding="utf8", timeout=600)
        if run.returncode:
            raise RuntimeError((command, args, run.stdout, run.stderr))
        return run.stdout.strip()

    images = {}
    for i, command in enumerate(commands):
        if execute(command, "--version") != VERSION:
            raise ValueError(f"Expected {VERSION} at {command}")
        if "Data\tpackaged\t" not in execute(command, "query-modules"):
            raise ValueError("Data must be installed alongside the commands")
        print(command.name, execute(command, "run", "tests/check.bas"), flush=True)
        for case in CASES:
            image = work / f"{i}-{Path(case).name}.blc"
            execute(command, "compile", case + ".bas", image)
            if image.read_bytes() != images.setdefault(case, image.read_bytes()):
                raise ValueError(f"Compiler images differ for {case}")
            images[i, case] = image
    print("PASS bytecode agreement", flush=True)

    def run_case(item):
        i, compiled = item
        command = commands[i]

        def program(name):
            return images[i, name] if compiled else name + ".bas"

        for case in CASES[1:]:
            output = execute(command, "run", program(case), command, program("spend"))
            if not output.startswith("PASS"):
                raise RuntimeError((command, case, output))
            print(command.name, program(case), output, flush=True)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        list(pool.map(run_case, [(i, mode) for i in range(2) for mode in (False, True)]))
    print("PASS all four source and bytecode combinations")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("application", type=Path)
    parser.add_argument("commands", nargs=2, type=Path)
    parser.add_argument("--jobs", choices=(1, 2, 4), type=int, default=2)
    args = parser.parse_args()
    pair = [p.resolve(strict=True) for p in args.commands]
    if {p.stem for p in pair} != {"geobasic", "geobasic-cs"}:
        parser.error("Pass one geobasic command and one geobasic-cs command")
    with tempfile.TemporaryDirectory(prefix="GeoBasic rehearsal ") as folder:
        exercise(args.application.resolve(strict=True), pair, Path(folder), args.jobs)
