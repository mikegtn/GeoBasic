"""Verify geometry, typed spatial joins, direct binding and synthetic controls."""
import argparse
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent


def quarter_grid(work):
    """Independent rectangle and hole controls on a 49 by 33 quarter-unit grid."""
    def classify(x, y):
        def box(left, bottom, right, top):
            if not (left * 4 <= x <= right * 4 and bottom * 4 <= y <= top * 4):
                return "O"
            if x in (left * 4, right * 4) or y in (bottom * 4, top * 4):
                return "B"
            return "I"

        a = box(0, 0, 4, 4)
        hole = box(1, 1, 2, 2)
        if hole != "O":
            a = "B" if hole == "B" else "O"
        b = box(4, 0, 8, 4)
        if b == "O":
            b = box(6, 5, 7, 6)
        return a + b + box(0, 4, 4, 6)

    (work / "scan.bas").write_text(
        '''Import "PointRelation.bas"
Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
Dim layer = PointRelation.Prepare(features)
For iy As Integer = -4 To 28
    Dim row = ""
    For ix As Integer = -8 To 40
        Dim x = ToDecimal(ix) / 4D
        Dim y = ToDecimal(iy) / 4D
        Dim reference = PointRelation.ClassifyAll(features, x, y)
        Dim results = layer.ClassifyAll(x, y)
        For i As Integer = 0 To results.Length - 1
            Dim r = results[i]
            If r <> reference[i] Then
                Throw $"Feature {i} differs at ({x},{y})"
            End If
            If r = PointRelation.Location.Inside Then
                row &= "I"
            ElseIf r = PointRelation.Location.Boundary Then
                row &= "B"
            Else
                row &= "O"
            End If
        Next
    Next
    Print row
Next
''', encoding="utf-8")
    return ["".join(classify(x, y) for x in range(-8, 41)) for y in range(-4, 29)]


def grid_cases(work):
    """Check both windings against known positions on three right triangles.

    For a local hypotenuse y = 5x / 3, the cases one grid step below
    the line are inside. Those one grid step above are outside.
    All fixture coordinates originate in integer nanodegrees.
    """
    def number(units):
        whole, fraction = divmod(abs(units), 1_000_000_000)
        return ("-" if units < 0 else "") + f"{whole}.{fraction:09}"

    total = 0
    with (work / "grid.csv").open("w", newline="", encoding="utf-8") as stream:
        writer = csv.writer(stream)
        for x0, y0, scale in ((-180_000_000_000, -90_000_000_000, 1),
                              (179_999_999_970, 89_999_999_950, 1),
                              (-6_105_123_456, 51_173_956_042, 17_000_003)):
            ring = [(x0, y0), (x0 + 30 * scale, y0),
                    (x0 + 30 * scale, y0 + 50 * scale), (x0, y0)]
            for vertices in (ring, reversed(ring)):
                coords = ",".join(f"[{number(x)},{number(y)}]" for x, y in vertices)
                for i in range(1, 10):
                    for offset, expected in ((-1, "inside"), (0, "boundary"), (1, "outside")):
                        writer.writerow([f"[{coords}]", number(x0 + 3 * i * scale),
                                         number(y0 + 5 * i * scale + offset), expected])
                        total += 1
    (work / "grid.bas").write_text(
        '''Import "PointRelation.bas"
Dim tests = ReadCsv("grid.csv")
Dim previous = ""
Dim layer = PointRelation.Prepare(ParseJson("[]"))
For i As Integer = 0 To CsvRows(tests) - 1
    Dim fields = CsvRow(tests, i)
    If fields[0] <> previous Then
        previous = fields[0]
        Dim items = ParseJson("[{""type"":""Feature"",""geometry"":{""type"":""Polygon"",""coordinates"":[" & previous & "]}}]")
        layer = PointRelation.Prepare(items)
    End If
    Dim x = ToDecimal(fields[1])
    Dim y = ToDecimal(fields[2])
    Dim result = layer.ClassifyAll(x, y)[0]
    If result <> PointRelation.ClassifyRing(ParseJson(fields[0]), x, y) Then
        Throw $"Triangle differs at row {i}"
    End If
    Dim actual = "outside"
    If result = PointRelation.Location.Inside Then
        actual = "inside"
    ElseIf result = PointRelation.Location.Boundary Then
        actual = "boundary"
    End If
    If actual <> fields[3] Then
        Throw $"Grid row {i} got {actual}, expected {fields[3]}"
    End If
Next
Print CsvRows(tests)
''', encoding="utf-8")
    return total


def check(commands, work, reports):
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(work / "empty-store"))
    for name in ("join.bas", "Thematic.bas", "AreaReports.bas", "points.bas", "PointRelation.bas",
                 "PointChecks.bas", "areas.geojson", "GeoTable.bas", "tables.bas",
                 "accepted.csv", "adjusted.csv"):
        shutil.copyfile(HERE / name, work / name)
    grid_count = grid_cases(work)
    scan = quarter_grid(work)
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

        for stem in ("points", "tables", "grid", "scan", "join"):
            source = stem + ".bas"
            image = work / f"{stem}-{i}.blc"
            run("compile", source, image)
            data = image.read_bytes()
            assert images.setdefault(stem, data) == data, f"Compiler mismatch for {stem}"
            if stem == "points":
                for program in (source, image):
                    output = run("run", program)
                    assert output.splitlines() == ["PASS 16 headless point checks",
                                                   "PASS geometry precision and topology checks",
                                                   "PASS prepared geometry parity"], output
                print(f"PASS {path.name} prepared geometry, source and linked image", flush=True)
                continue
            if stem == "tables":
                for program in (source, image):
                    output = run("run", program)
                    assert output.splitlines() == [
                        "PASS 5 point rows, 7 candidates, 1500p once, no implicit allocation",
                        "PASS typed feature identity, lineage and direct binding",
                        "PASS source keys, diagnostic records, empty layers and invalid inputs",
                    ], output
                print(f"PASS {path.name} typed joins and bound tables, source and linked image", flush=True)
                continue
            if stem == "scan":
                rows = run("run", image).splitlines()
                assert len(rows) == len(scan), "Unexpected scan height"
                for y, (actual, control) in enumerate(zip(rows, scan)):
                    assert actual == control, (f"Quarter grid at y={(y - 4) / 4}", actual, control)
                print(f"PASS {path.name} {sum(map(len, rows))} rectangle relations", flush=True)
                continue
            if stem == "grid":
                assert run("run", image).strip() == str(grid_count)
                print(f"PASS {path.name} point relations and {grid_count} grid checks", flush=True)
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
        trial([a, b, a], "duplicated at records 1 and 3")
        trial([a, ["", *b[1:]]], "Missing key 'authority_code' at record 2")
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
        trial([a, b], "duplicated at indices 0 and 1")
        for value in (" ", None, 42):
            altered["features"][1]["properties"]["authority_code"] = value
            areas.write_text(json.dumps(altered), encoding="utf-8")
            trial([a, b], "Feature 1 missing text key 'authority_code'")
        del altered["features"][1]["properties"]["authority_code"]
        areas.write_text(json.dumps(altered), encoding="utf-8")
        trial([a, b], "Feature 1 missing text key 'authority_code'")
        altered = json.loads(original)
        altered["features"][1]["properties"]["boundary_vintage"] = "2024-04-01"
        areas.write_text(json.dumps(altered), encoding="utf-8")
        trial([a, b], "Invalid boundary vintage at feature 1")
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
