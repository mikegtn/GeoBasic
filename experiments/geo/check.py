"""Compare the GeoBasic G1 lookup with the synthetic authority controls."""
import argparse
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent


def check(commands, work, reports):
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(work / "empty-store"))
    for name in ("join.bas", "points.bas", "areas.geojson"):
        shutil.copyfile(HERE / name, work / name)
    areas = work / "areas.geojson"
    original = areas.read_bytes()
    expected = {
        "accepted": ("145000", 285000),
        "adjusted": ("85000", 225000),
    }
    images = {}
    for i, path in enumerate(commands):
        cli = (["dotnet"] if path.suffix.lower() == ".dll" else []) + [str(path.resolve(strict=True))]

        def run(*args, fail=None):
            result = subprocess.run(cli + list(args), cwd=work, env=env, capture_output=True,
                                    encoding="utf-8", timeout=150)
            if fail is None:
                assert result.returncode == 0, (args, result.stderr)
            else:
                assert result.returncode != 0 and fail in result.stderr, (args, result.stderr)
            return result.stdout

        for stem in ("points", "join"):
            source = stem + ".bas"
            image = work / f"{stem}-{i}.blc"
            run("compile", source, image)
            data = image.read_bytes()
            assert images.setdefault(stem, data) == data, f"Compiler mismatch for {stem}"
            if stem == "points":
                assert "PASS 16 headless point checks" in run("run", image)
                continue
            for basis, (subtotal, total) in expected.items():
                for program in (source, image):
                    output = run("run", program, reports / f"{basis}.csv", basis)
                    assert f"Mapped {total}p, unmatched 0p, input {total}p" in output, output
                    report = work / "output" / basis
                    with report.with_suffix(".csv").open(encoding="utf-8-sig", newline="") as stream:
                        assert list(csv.reader(stream)) == [
                            ["authority_code", "amount_pence", "legend", "fill"],
                            ["TEST-A", "140000", "at least 1000 GBP", "#146C66"],
                            ["TEST-B", subtotal, "incomplete", "#F2AD45"],
                            ["TEST-C", "", "no observation", "#CED5DB"],
                        ]
                    assert report.with_suffix(".png").read_bytes().startswith(b"\x89PNG\r\n\x1a\n")
                    assert "leaflet" in report.with_suffix(".html").read_text("utf-8").lower()
                print(f"PASS {path.name} {basis}, mapped {total}p, source and linked image", flush=True)

        def trial(records, fail=None):
            with (work / "trial.csv").open("w", encoding="utf-8", newline="") as stream:
                writer = csv.writer(stream)
                writer.writerow(header)
                writer.writerows(records)
            return run("run", image, "trial.csv", "accepted", fail=fail)

        with (reports / "accepted.csv").open(encoding="utf-8-sig", newline="") as stream:
            header, a, b = list(csv.reader(stream))
        trial([a, b, a], "duplicat")
        trial([a, [b[0], "2024-04-01", *b[2:]]], "Mixed vintage")
        trial([a, [*b[:5], "1.50", *b[6:]]], "amount_pence")
        trial([a, [*b[:6], "complete", "1"]], "Conflicting rejection")
        output = trial([["TEST-X", *b[1:]], [*a[:5], "0", *a[6:]]])
        assert "Unmatched TEST-X 145000p" in output and "Mapped 0p, unmatched 145000p, input 145000p" in output
        assert "TEST-A | 0 | zero | #FFFFFF" in output and "TEST-B |  | no observation | #CED5DB" in output
        output = trial([["TEST-C", *a[1:5], "-1", *a[6:]], [*a[:5], "99999", *a[6:]]])
        assert "TEST-A | 99999 | below 1000 GBP | #7DC8B2" in output and "TEST-C | -1 | net credit | #B69BD9" in output
        altered = json.loads(original)
        altered["features"][1]["properties"]["authority_code"] = "TEST-A"
        areas.write_text(json.dumps(altered), encoding="utf-8")
        trial([a, b], "duplicat")
        areas.write_bytes(original)
        print("PASS key uniqueness, vintage, typed pence, coverage, unmatched and colour bands", flush=True)
    if len(commands) > 1:
        print("PASS identical geography images")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compilers", nargs="+", type=Path)
    parser.add_argument("--reports", type=Path, default=HERE, help="directory of accepted.csv and adjusted.csv")
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="GeoBasic areas ") as folder:
        check(options.compilers, Path(folder), options.reports.resolve(strict=True))
