"""Build only reviewed programs. Verify desktop results before embedding any images."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
GEO = HERE.parent / "geo"
TRANSCRIPTS = json.loads((HERE / "wwwroot/expected.json").read_text(encoding="utf-8"))
EXPECTED = {name: TRANSCRIPTS[name] for name in ("probe", "closure", "amounts", "review", "areas")}
EXPECTED.update(fault=None, loop=None, hosts=None, spending="TEST-B £1,450.00 Incomplete\n")


def area_input():
    return "".join(json.dumps((GEO / name).read_text(encoding="utf-8-sig")) + "\n"
                   for name in ("areas.geojson", "accepted.csv", "adjusted.csv"))


def verify(compiler, name, program, expected):
    result = subprocess.run([*compiler, "run", program], input=area_input() if name == "areas" else "",
                            encoding="utf-8", capture_output=True, timeout=30)
    if name == "fault":
        message = result.stderr + result.stdout
        if not result.returncode or "fault.bas:2:9:" not in message or "Division by zero." not in message:
            raise RuntimeError(message)
    elif result.returncode or result.stdout != expected:
        raise RuntimeError((name, str(program), result.stdout, result.stderr, expected))


def build(compiler, folder):
    images = {}
    for name, expected in EXPECTED.items():
        source = HERE / f"{name}.bas"
        image = folder / f"{name}.blc"
        subprocess.run([*compiler, "compile", source, image], check=True, timeout=120)
        if name in ("loop", "hosts"):
            print(f"{name} compiled for worker only")
        else:
            verify(compiler, name, image, expected)
            if name in ("areas", "spending"):
                verify(compiler, name, source, expected)
            print(f"PASS {name}", flush=True)
        images[name] = image.read_bytes()
    return images


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compiler", nargs="*", help="geobasic, geobasic-cs or dotnet followed by a DLL")
    parser.add_argument("--compare", nargs="+", help="also verify with this second compiler")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="GeoBasic fixtures ") as name:
        folder = Path(name)
        images = build(args.compiler or ["geobasic-cs"], folder)
        if args.compare:
            other = build(args.compare, folder)
            for key, data in images.items():
                if data != other[key]:
                    raise RuntimeError(f"Compiler disagreement for {key}.blc")
            print(f"PASS {len(images)} identical bytecode images")
        for key, data in images.items():
            (HERE / f"{key}.blc").write_bytes(data)


if __name__ == "__main__":
    main()
