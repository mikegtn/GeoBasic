"""Compile the reviewed fixtures and check their desktop transcripts."""
from pathlib import Path
import subprocess
import sys

folder = Path(__file__).resolve().parent
compiler = sys.argv[1:] or ["geobasic-cs"]
expected = {
    "probe": "9007199254740993\n",
    "closure": "15\n",
    "amounts": "0.30\n",
    "review": "001 0.30\n3 TBC invalid_decimal\n",
    "fault": None,
    "loop": None,
}

for name, output in expected.items():
    image = folder / f"{name}.blc"
    subprocess.run([*compiler, "compile", folder / f"{name}.bas", image], check=True, timeout=120)
    if name == "loop":
        print("loop compiled for worker only")
        continue
    run = subprocess.run([*compiler, "run", image], text=True, capture_output=True, timeout=15)
    if name == "fault":
        diagnostic = run.stderr + run.stdout
        assert run.returncode and "fault.bas:2:9:" in diagnostic and "Division by zero." in diagnostic, diagnostic
        print(diagnostic.strip())
    else:
        assert run.returncode == 0 and run.stdout == output, (name, run.stdout, run.stderr)
        print(name, run.stdout.strip())
