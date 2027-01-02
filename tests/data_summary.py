"""Verify the supplier summary example with the installed commands."""
from pathlib import Path
import os
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "examples/data-summary/summary.bas"
EXPECTED = """Accepted GBP 16.55 | Incomplete | 1 unpriced
West Tools | 2 payments | Largest first | 0.30 | 003
East Paper | 2 payments | Largest first | 13.75 | 002
South Signs | 1 payment | Largest first | 2.50 | 006
1
"""


def exercise(commands):
    with tempfile.TemporaryDirectory(prefix="Supplier summary ") as tmp:
        work = Path(tmp)
        env = dict(os.environ, GEOBASIC_MODULE_STORE=str(work / "empty"))
        expected_image = None
        for i, path in enumerate(commands):
            command = Path(path).resolve(strict=True)
            target = work / f"summary-{i}.blc"

            def run(*args):
                return subprocess.run([command, *args], env=env, cwd=ROOT, text=True, encoding="utf8",
                                      stdout=subprocess.PIPE, timeout=90, check=True).stdout

            run("compile", SOURCE, target)
            image = target.read_bytes()
            assert expected_image is None or expected_image == image, "Compiler images differ"
            expected_image = image
            for program in (SOURCE, target):
                result = run("run", program)
                assert result == EXPECTED, result
            print("PASS", command.name, "supplier subtotals, members and unpriced count")


if __name__ == "__main__":
    if not sys.argv[1:]:
        sys.exit("Supply paths to installed GeoBasic commands")
    exercise(sys.argv[1:])
