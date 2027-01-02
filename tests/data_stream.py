"""Test public Data.OpenCsv from source and linked images. Add --scale for the M3 memory probe."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
FIXTURES = HERE / "fixtures/m0-data"


def make_inputs(work):
    for source in ("small.csv", "mixed.csv", "broken.csv"):
        shutil.copyfile(FIXTURES / source, work / source)
    mixed = (work / "mixed.csv").read_text("utf-8").replace("\n", "\r\n")
    (work / "bom.csv").write_bytes(mixed.encode("utf-8-sig"))
    for name, content in {
        "duplicate": b"Key,Key\n",
        "empty": b"",
        "blank": b"Key, \n",
        "header": b"Key,Amount\n",
        "wide": b"Key,Amount\n001,1\n002,2,x\n",
        "short": b"Key,Amount\n001,1\n002\n",
        # Force at least one successful batch before an invalid byte in a later buffer.
        "invalid-utf8": b"Key,Amount\n" + b"001,0.10\n" * 2048 + b"002,\xff\n",
    }.items():
        (work / (name + ".csv")).write_bytes(content)


def generate_scale(path, count):
    block = "".join(f"{i:03d},0.01,x,x,x,x,x,x\r\n" for i in range(100)).encode("ascii")
    assert count % 100 == 0
    with path.open("wb") as output:
        output.write(b"Key,Amount,A,B,C,D,E,F\r\n")
        for _ in range(count // 100):
            output.write(block)


def measure(args, work, env):
    # Obtain the peak of this child alone. Python's cumulative RUSAGE_CHILDREN
    # would include the compiler and any preceding, differently sized runs.
    start = time.monotonic()
    with tempfile.TemporaryFile() as log, subprocess.Popen(
            args, cwd=work, env=env, stdout=log, stderr=subprocess.STDOUT) as child:
        if os.name == "nt":
            import ctypes as ct

            class Counters(ct.Structure):
                _fields_ = [("cb", ct.c_uint32), ("faults", ct.c_uint32),
                            ("peak", ct.c_size_t), ("rest", ct.c_size_t * 7)]

            child.wait(timeout=300)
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
        elapsed = time.monotonic() - start
        log.seek(0)
        text = log.read().decode("utf-8").strip()
        assert child.returncode == 0, text
        return text, elapsed, peak / 1048576


def exercise(work, compilers, scale):
    make_inputs(work)
    store = work / "empty-store"
    store.mkdir()
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(store))
    images = {}
    for n, path in enumerate(compilers):
        command = (["dotnet"] if path.suffix.lower() == ".dll" else []) + [str(path.resolve(strict=True))]

        def run(*args):
            result = subprocess.run([*command, *args], cwd=work, env=env, capture_output=True,
                                    encoding="utf-8", timeout=180)
            assert not result.returncode, (command, args, result.stderr, result.stdout)
            return result.stdout.strip()

        assert "Data\tpackaged\t" in run("query-modules")
        for stem in ("data_stream", "data_scale"):
            source = work / (stem + ".bas")
            shutil.copyfile(HERE / source.name, source)
            target = work / (stem + f"-{n}.blc")
            run("check", source)
            run("compile", source, target)
            run("check", target)
            image = target.read_bytes()
            assert images.setdefault(stem, image) == image, f"Different bytecode for {stem}"
            if stem == "data_stream":
                for program in (source, target):
                    assert run("run", program) == "PASS stream snapshots, coordinates, limits, EOF and failure"
            else:
                generate_scale(work / "sample.csv", 500)
                for program in (source, target):
                    assert run("run", program, "sample.csv", "127", "500") == "500 rows, 100 keys, 5.00 total"
        print("PASS", path.name, "stream and ordered Decimal totals from source and bytecode", flush=True)
        if scale:
            for count in (150000, 300000):
                generate_scale(work / "large.csv", count)
                for size in (127, 4096):
                    result, elapsed, peak = measure(
                        [*command, "run", target, "large.csv", str(size), str(count)], work, env)
                    assert result == f"{count} rows, 100 keys, {count // 100}.00 total", result
                    print(f"PASS {path.name}, batch {size}, {result}, {elapsed:.2f} s, {peak:.1f} MiB peak", flush=True)
    if len(compilers) > 1:
        print("PASS both compilers emitted identical stream and scale images")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compilers", nargs="+", type=Path)
    parser.add_argument("--scale", action="store_true")
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="GeoBasic stream ") as folder:
        exercise(Path(folder), options.compilers, options.scale)
