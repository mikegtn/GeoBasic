"""Check the installed Data module with one or both compiler commands."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
FIXTURES = ROOT / "tests/fixtures/m0-data"


def exercise(work, compilers):
    store = work / "empty-store"
    store.mkdir()
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(store))

    def run(*args, failure=None):
        result = subprocess.run([*command, *args], cwd=work, env=env, capture_output=True,
                                encoding="utf-8", timeout=180)
        if failure is None:
            assert result.returncode == 0, (args, result.stdout, result.stderr)
        else:
            assert result.returncode != 0 and failure in result.stderr, (args, result.stderr)
        return result.stdout

    for name in ("small.csv", "mixed.csv", "broken.csv", "tokens-1900.xlsx", "tokens-1904.xlsx"):
        shutil.copyfile(FIXTURES / name, work / name)
    (work / "types.csv").write_bytes(
        b"\xef\xbb\xbfCode,N,Flag,When,Note,Amount\r\nb,-3,tRue,2026-01-01,,0.1\r\n"
        b"B,9223372036854775808,FALSE,2026-02-30,x,0.2\r\nb,3.0,1,2026-03-01,y,0.3\r\n")
    (work / "empty.csv").write_bytes(b"Key,Amount\r\n")
    (work / "ragged.csv").write_bytes(b"Key,Amount\n001\n")
    (work / "duplicate.csv").write_bytes(b"Key,Key\n1,2\n")
    (work / "overflow.csv").write_bytes(b"Key,Amount\n1,79228162514264337593543950335\n1,1\n")
    cases = json.loads((FIXTURES / "cases.json").read_text("utf-8"))
    programs = {c["id"]: (c["source"], c.get("stdout"), c.get("reason"))
                for c in cases if c["id"] in ("data-csv", "data-xlsx", "broken-csv")}
    assert len(programs) == 3
    rejects = (FIXTURES / "expected-rejections.csv").read_text("utf-8").splitlines()[1:]
    programs["types"] = ((ROOT / "tests/data_module.bas").read_text("utf-8"),
                         "\n".join([*rejects, "PASS typed snapshots", ""]), None)
    (work / "prices.csv").write_bytes(
        b'Amount,Key,Note\r\n0.10,001,=1+1\r\n-2.50,002,"a,b"\r\n0.20,003,""\r\n'
        b'0.10,001,"say ""yes"""\r\n0.30,004,"one\ntwo"\r\n')
    (work / "labels.csv").write_bytes(b"Code,Team\n001,South\n002,North\n")
    (work / "teams.csv").write_bytes(b"Name,Region\nSouth,S\nNorth,N\n")
    (work / "risk.csv").write_bytes(b"=Column,Note\n +1,\tcmd\n@task,  -2\n\"\rDanger\",\"\nDanger\"\n")
    machine = (b'Key,Cost,Note,Team,Matched\r\n001,0.10,=1+1,South,True\r\n'
               b'002,-2.50,"a,b",North,True\r\n003,0.20,"",,False\r\n'
               b'001,0.10,"say ""yes""",South,True\r\n004,0.30,"one\ntwo",,False\r\n')
    expected_files = {
        "machine.csv": machine,
        "display.csv": machine.replace(b"=1+1", b"'=1+1"),
        "safe.csv": b"'=Column,Note\r\n' +1,'\tcmd\r\n'@task,'  -2\r\n\"'\rDanger\",\"'\nDanger\"\r\n",
    }
    programs["transforms"] = ((ROOT / "tests/data_transforms.bas").read_text("utf-8"),
                              "PASS transforms, summary binding and exports\n", None)
    errors = {
        "duplicate-fields": ('Data.ReadCsv("empty.csv").SelectColumns(Split("Key|Key", "|"))', "duplicate"),
        "rename": ('Data.ReadCsv("empty.csv").Rename("Amount", "Key")', "duplicate"),
        "group-index": ('Data.ReadCsv("empty.csv").GroupBy("Key").Members(0)', "out of range"),
        "count-clash": ('Data.ReadCsv("empty.csv").Rename("Key", "Count").GroupBy("Count").Count()', "collides"),
        "null-predicate": ('Data.ReadCsv("empty.csv").Filter(Nothing)', "predicate"),
        "unknown-sort": ('Data.ReadCsv("empty.csv").SortBy("key", False)', "Unknown column"),
        "duplicate-key": ('Data.ReadCsv("labels.csv").Lookup(Data.ReadCsv("small.csv"), "Code", "Key")', "duplicated"),
        "type-clash": ('Data.ReadCsv("empty.csv").Lookup(Data.ReadCsv("prices.csv").ConvertColumn("Amount", '
                       'Data.ColumnKind.Decimal).Accepted.SelectColumns(Split("Amount", "|")), "Key", "Amount")', "same type"),
        "collision": ('Data.ReadCsv("small.csv").Lookup(Data.ReadCsv("labels.csv").Rename("Team", "Amount"), '
                      '"Key", "Code")', "duplicate"),
        "missing-key": ('Data.ReadCsv("teams.csv").Lookup(Data.ReadCsv("prices.csv").Lookup('
                        'Data.ReadCsv("labels.csv"), "Key", "Code").SelectColumns(Split("Team", "|")), '
                        '"Name", "Team")', "missing"),
        "missing-summand": ('Data.ReadCsv("prices.csv").SelectColumns(Split("Key", "|")).Lookup('
                             'Data.ReadCsv("labels.csv").Rename("Team", "Amount").ConvertColumn("Amount", '
                             'Data.ColumnKind.Decimal).Accepted, "Key", "Code").GroupBy("Key").Sum("Amount")', "Missing Decimal"),
        "ragged": ('Data.ReadCsv("ragged.csv")', "line 2"),
        "duplicate": ('Data.ReadCsv("duplicate.csv")', "duplicate"),
        "ordinal": ('Data.ReadCsv("empty.csv").ConvertColumn("amount", Data.ColumnKind.Decimal)', "Unknown column"),
        "wrong-sheet": ('Data.ReadExcel("tokens-1900.xlsx", "small", 1)', "small"),
        "wrong-type": ('Data.ReadCsv("small.csv").Row(0).DecimalValue("Amount")', "wrong type"),
        "overflow": ('Data.ReadCsv("overflow.csv").ConvertColumn("Amount", Data.ColumnKind.Decimal)'
                     '.Accepted.GroupBy("Key").Sum("Amount")', "Decimal overflow"),
    }
    # Run together so a failing negative check cannot be mistaken for a successful check.
    checks = ["Import Data", "Dim failures = 0"]
    for key, (expression, expected) in errors.items():
        checks += ["Try", "    Dim unexpected = " + expression, "Catch err As Exception",
                   f'    If InStr(err.Message, "{expected}") > 0 Then', "        failures += 1",
                   "    Else", f'        Throw "{key} " & err.Message', "    End If", "End Try"]
    programs["negative"] = ("\n".join([*checks, "Print failures", ""]), f"{len(errors)}\n", None)

    images = {}
    for number, path in enumerate(compilers):
        command = (["dotnet"] if path.suffix.lower() == ".dll" else []) + [str(path.resolve(strict=True))]
        listing = json.loads(run("query-modules", "--json"))
        module, = [entry for entry in listing["modules"] if entry["name"] == "Data"]
        assert module["kind"] == "packaged" and not module["error"], module
        assert Path(module["path"]).resolve() == (path.resolve().parent / "modules/Data.blc")
        module_image = work / f"module-{number}.blc"
        run("compile", ROOT / "src/GeoBasic.Cli/modules/Data.bas", module_image)
        run("check", module_image)
        assert images.setdefault("module", module_image.read_bytes()) == module_image.read_bytes()
        for key, (source, stdout, reason) in programs.items():
            script = work / (key + ".bas")
            script.write_text(source, encoding="utf-8")
            image = work / f"{key}-{number}.blc"
            run("check", script)
            run("compile", script, image)
            run("check", image)
            assert images.setdefault(key, image.read_bytes()) == image.read_bytes(), key
            # The reader reports the source file and start line of the malformed record.
            if key == "broken-csv":
                reason = f"broken.csv: {reason} at line 3"
            for file in (script, image):
                actual = run("run", file, failure=reason)
                if key == "transforms":
                    for name, expected in expected_files.items():
                        actual_bytes = (work / name).read_bytes()
                        assert actual_bytes == expected, (name, actual_bytes, expected)
                        (work / name).unlink()
                if stdout is not None:
                    assert actual == stdout, (key, actual, stdout)
            print("PASS", path.name, key, "source and bytecode", flush=True)
    assert not list(store.iterdir())
    if len(compilers) > 1:
        print("PASS identical module and application bytecode")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compilers", nargs="+", type=Path)
    options = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="Data module ") as folder:
        exercise(Path(folder), options.compilers)
