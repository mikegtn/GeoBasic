"""Run the payment review with packaged GeoBasic commands and an empty module store."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
REVIEW = Path("examples/data-review/review.bas")
CHECKS = Path("tests/data_review_bindings.bas")
INPUTS = Path("tests/fixtures/m0-data")
HEADLESS = """Accepted 2 | GBP 0.30 | Rejected 1 | Incomplete
Showing 2 of 2 preview payments
Record 1 | Key 001 | GBP 0.10 | {first}
Diagnostics | Showing 1 of 1
Accepted rows | Showing 2 of 2
largest | Grid 0 | Picker 0 | Record 2 | Key 001 | GBP 0.20 | {second}
below | Grid -1 | Picker -1 | No payment selected
all | Grid -1 | Picker -1 | No payment selected
"""
BINDINGS = """PASS invalid rebind and broken file rollback
PASS two to four columns, empty preview and unbind
PASS diagnostics, exact worksheet token and missing cell
PASS editable query conflicts in both directions
"""


def terminal(command, work, env, path, kind):
    """Drive the actual Terminal controls through a private Windows pseudoterminal."""
    import select
    import time
    import pyte
    from winpty import PtyProcess

    app = PtyProcess.spawn([*command, "run", str(path), kind, "Terminal"], cwd=str(work),
                           env=env, dimensions=(45, 145))
    screen = pyte.Screen(145, 45)
    stream = pyte.Stream(screen)

    def press(keys, *expected, ordered=False):
        if keys:
            app.write(keys)
        deadline = time.monotonic() + 12
        while time.monotonic() < deadline:
            if not select.select([app.fileobj], [], [], 0.1)[0]:
                continue
            try:
                stream.feed(app.read(8192))
            except EOFError:
                break
            display = "\n".join(screen.display)
            if all(item in display for item in expected):
                if not ordered or display.index(expected[0]) < display.index(expected[1]):
                    return display
        raise AssertionError((keys, expected, "\n".join(line.rstrip() for line in screen.display)))

    try:
        address = "line 3" if kind == "csv" else "Small!B3"
        selected = "Record 2 | Key 001 | GBP 0.20 | " + address
        press("", "> * 1 | 001 | 0.10", "TBC | invalid_decimal", "Accepted 2 | GBP 0.30")
        press("\x1b[B", selected, "> * 2 | 001 | 0.20")
        press("\t", "> < 001 >")
        press("\x1b[A", "Record 1 | Key 001 | GBP 0.10", "* 1 | 001 | 0.10")
        press("\x1b[B", selected, "* 2 | 001 | 0.20")
        press("\t", "> [Largest first]")
        press("\r", "* 2 | 001 | 0.20", "    1 | 001 | 0.10", selected, ordered=True)
        press("\t\r", "Showing 1 of 2", "< Choose >", "No payment selected", "Accepted 2 | GBP 0.30")
        press("\t\r", "Showing 2 of 2", "2 | 001 | 0.20", "No payment selected")
        press("\t\t\r", "Accepted rows | Showing 2 of 2", "001 | 0.20")
        press("\t\r", "Diagnostics | Showing 1 of 1", "TBC | invalid_decimal")
        app.write("\t\r")
        deadline = time.monotonic() + 8
        while app.isalive() and time.monotonic() < deadline:
            time.sleep(0.05)
        assert not app.isalive() and app.exitstatus == 0, "Close failed"
        print("PASS Terminal keyboard and rebind", path, kind, flush=True)
    finally:
        app.close(force=True)


def exercise(commands, work, use_terminal):
    store = work / "empty-store"
    store.mkdir()
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(store))
    for source in (REVIEW, REVIEW.with_suffix(".xml"), CHECKS, INPUTS / "small.csv",
                   INPUTS / "tokens-1900.xlsx", INPUTS / "broken.csv"):
        (work / source).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / source, work / source)
    (work / "unpriced.csv").write_text("Key,Amount\n009,TBC\n", encoding="utf-8")
    (work / "long.csv").write_text("Key,Amount\n" + "001,0.10\n" * 10 + "002,5.25\n", encoding="utf-8")

    def run(command, *args):
        result = subprocess.run([*command, *map(str, args)], cwd=work, env=env, capture_output=True,
                                encoding="utf-8", timeout=150)
        assert result.returncode == 0, (command, args, result.stdout, result.stderr)
        return result.stdout

    reference = {}
    for n, command in enumerate(commands):
        print(run(command, "--help").splitlines()[:2], flush=True)
        assert "Data\tpackaged\t" in run(command, "query-modules")
        for source in (REVIEW, CHECKS):
            target = Path(f"{source.stem}-{n}.blc")
            run(command, "check", source)
            run(command, "compile", source, target)
            run(command, "check", target)
            image = (work / target).read_bytes()
            assert reference.setdefault(source, image) == image, f"Compiler mismatch for {source}"
            for path in (source, target):
                if source == CHECKS:
                    output = run(command, "run", path)
                    assert output == BINDINGS, output
                    print(output.strip(), flush=True)
                    continue
                for kind, first, second in (("csv", "line 2", "line 3"), ("xlsx", "Small!B2", "Small!B3")):
                    output = run(command, "run", path, kind)
                    assert output == HEADLESS.format(first=first, second=second), output
                    print("PASS Headless review", path, kind, flush=True)
                    if use_terminal:
                        terminal(command, work, env, path, kind)
                output = run(command, "run", path, "csv", "headless", "unpriced.csv")
                assert output.splitlines() == [
                    "Accepted 0 | GBP 0.00 | Rejected 1 | Incomplete", "Showing 0 of 0 preview payments",
                    "No payment selected", "Diagnostics | Showing 1 of 1", "Accepted rows | Showing 0 of 0"
                ], output
                output = run(command, "run", path, "csv", "Headless", "long.csv")
                assert output.splitlines()[:5] == [
                    "Accepted 11 | GBP 6.25 | Rejected 0", "Showing 10 of 10 preview payments",
                    "Record 1 | Key 001 | GBP 0.10 | line 2", "Diagnostics | Showing 0 of 0",
                    "Accepted rows | Showing 10 of 11"
                ], output
                print("PASS empty and bounded reviews", path, flush=True)
    if len(commands) > 1:
        print("PASS identical linked images for review and binding checks")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compilers", nargs="+", type=Path)
    parser.add_argument("--terminal", action="store_true", help="drive the Terminal backend on Windows with pywinpty + pyte")
    args = parser.parse_args()
    commands = [(["dotnet"] if path.suffix.lower() == ".dll" else []) + [str(path.resolve(strict=True))]
                for path in args.compilers]
    with tempfile.TemporaryDirectory(prefix="payment review ") as directory:
        exercise(commands, Path(directory), args.terminal)
