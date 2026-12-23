"""Compare the GeoBasic-written compiler with the reference compiler and VM."""

import argparse
from pathlib import Path
import re
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
COMPILER = ROOT / "compiler" / "main.bas"


def invoke(runtime, *arguments, stdin="", success=True, timeout=120):
    result = subprocess.run(
        [*runtime, *(str(argument) for argument in arguments)], cwd=ROOT,
        input=stdin, capture_output=True, text=True, encoding="utf-8",
        timeout=timeout, check=False,
    )
    if (result.returncode == 0) != success:
        raise AssertionError(
            f"{arguments}: unexpected exit code {result.returncode}\n"
            f"stdout:\n{result.stdout}\nstderr:\n{result.stderr}"
        )
    return result


def compile_with(runtime, compiler, source, destination, success=True, timeout=120):
    return invoke(runtime, "run", compiler, stdin=f"{source}\n{destination}\n", success=success, timeout=timeout)


def assert_artifact_equal(actual, reference):
    actual_bytes = actual.read_bytes()
    reference_bytes = reference.read_bytes()
    if actual_bytes != reference_bytes:
        offset = next((i for i, (left, right) in enumerate(zip(actual_bytes, reference_bytes))
                       if left != right), min(len(actual_bytes), len(reference_bytes)))
        raise AssertionError(
            f"{actual.name} differs from {reference.name} at byte {offset} "
            f"(sizes {len(actual_bytes)} and {len(reference_bytes)})"
        )


def compare(runtime, compilers, directory, name, source, expected):
    path = directory / f"{name}.bas"
    path.write_bytes(source.encode("utf-8"))
    reference = directory / f"{name}-reference.blc"
    invoke(runtime, "compile", path, reference)
    reference_output = invoke(runtime, "run", reference).stdout.splitlines()
    assert reference_output == expected, (name, reference_output, expected)
    instructions = invoke(runtime, "disassemble", reference).stdout

    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        compile_with(runtime, compiler, path, destination)
        invoke(runtime, "check", destination)
        actual_output = invoke(runtime, "run", destination).stdout.splitlines()
        assert actual_output == expected, (name, compiler, actual_output, expected)
        actual_instructions = invoke(runtime, "disassemble", destination).stdout
        assert actual_instructions == instructions, (name, compiler, "instruction mismatch")
        assert_artifact_equal(destination, reference)
    print(f"PASS {name}")


def rejects(runtime, compilers, directory, name, source, diagnostic, diagnostic_source=None):
    path = directory / f"{name}.bas"
    path.write_text(source, encoding="utf-8")
    diagnostic_source = diagnostic_source or path
    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        result = compile_with(runtime, compiler, path, destination, success=False)
        location = re.search(r"error: (.+?):([1-9]\d*):([1-9]\d*):", result.stderr)
        assert location and Path(location[1]).samefile(diagnostic_source), result.stderr
        assert diagnostic.casefold() in result.stderr.casefold(), result.stderr
        assert not destination.exists(), (name, "failed compile created bytecode")

        original = b"existing destination"
        destination.write_bytes(original)
        compile_with(runtime, compiler, path, destination, success=False)
        assert destination.read_bytes() == original, (name, "failed compile replaced destination")
    print(f"PASS rejects {name} and preserves existing output")


def modular_fixture(directory):
    (directory / "FixtureModel.bas").write_text('''Module FixtureModel
    Enum ServiceKind
        Regular = 1
        Special = 3
    End Enum

    Class Item
        Private Label As String
        Public Miles As Integer

        Public Sub New(label As String, miles As Integer)
            Me.Label = label
            Me.Miles = miles
        End Sub

        Public Function Describe() As String
            Return Me.Label & ":" & ToStr(Me.Miles)
        End Function
    End Class

    Function CreateItem(label As String, miles As Integer) As Item
        Return New Item(label, miles)
    End Function
End Module
''', encoding="utf-8")
    (directory / "FixtureStats.bas").write_text('''Module FixtureStats
    Import FixtureModel

    Function Total(items As List(Of FixtureModel.Item)) As Integer
        Dim total = 0
        For Each item In items
            total = total + item.Miles
        Next item
        Return total
    End Function
End Module
''', encoding="utf-8")
    return '''Import FixtureStats
Import "FixtureModel.bas"

Dim items = New List(Of FixtureModel.Item)()
items.Add(FixtureModel.CreateItem("Bath", 3))
items.Add(New FixtureModel.Item("Wells", 5))
Dim copies = items.ToArray()
copies[1].Miles = 6
Print copies[0].Describe()
Print FixtureStats.Total(items)
Dim counts = New Dictionary(Of String,Integer)()
counts.Add("Bath", 3)
counts.Add("Wells", 6)
For Each entry In counts
    Print entry.Key & "=" & ToStr(entry.Value)
Next entry
Print counts["Bath"] + counts["Wells"]
Dim grouped As Dictionary(Of String,List(Of FixtureModel.Item)) = New Dictionary(Of String,List(Of FixtureModel.Item))()
grouped.Add("tour", items)
Print grouped["tour"][1].Miles
Print ToInt(FixtureModel.ServiceKind.Special)
Dim numbers = New Integer[2]
numbers[0] = 4
numbers[1] = 5
For Each number In numbers
    Print number
Next number
Try
    Throw "expected"
Catch err As Exception
    Print err.Message
Finally
    Print "finished"
End Try
''', ["Bath:3", "9", "Bath=3", "Wells=6", "9", "6", "3", "4", "5", "expected", "finished"]


def module_rejections(runtime, compilers, directory):
    (directory / "CycleA.bas").write_text("Module CycleA\nImport CycleB\nEnd Module\n", encoding="utf-8")
    cycle_b = directory / "CycleB.bas"
    cycle_b.write_text("Module CycleB\nImport CycleA\nEnd Module\n", encoding="utf-8")
    rejects(runtime, compilers, directory, "module-cycle", "Import CycleA\nPrint 1\n", "cycle", cycle_b)

    (directory / "duplicate-a.bas").write_text("Module Duplicate\nEnd Module\n", encoding="utf-8")
    (directory / "duplicate-b.bas").write_text("Module Duplicate\nEnd Module\n", encoding="utf-8")
    rejects(runtime, compilers, directory, "duplicate-module",
            'Import "duplicate-a.bas"\nImport "duplicate-b.bas"\nPrint 1\n', "already declared")
    rejects(runtime, compilers, directory, "missing-import", 'Import "missing.bas"\nPrint 1\n', "Cannot read import")
    rejects(runtime, compilers, directory, "unimported-module",
            'Import FixtureStats\nDim item As FixtureModel.Item\n', "not imported")
    rejects(runtime, compilers, directory, "private-field",
            'Import FixtureModel\nDim item = New FixtureModel.Item("Bath", 3)\nPrint item.Label\n', "not accessible")
    rejects(runtime, compilers, directory, "constructor-arity",
            'Import FixtureModel\nDim item = New FixtureModel.Item("Bath")\n', "arguments")
    rejects(runtime, compilers, directory, "collection-property-call",
            'Dim items = New List(Of Integer)()\nPrint items.Count()\n', "not a method")


def bootstrap(runtime, stage0, directory):
    stage1 = directory / "compiler-stage1.blc"
    stage2 = directory / "compiler-stage2.blc"
    compile_with(runtime, stage0, COMPILER, stage1, timeout=600)
    invoke(runtime, "check", stage1, timeout=600)
    assert_artifact_equal(stage1, stage0)
    print("PASS bootstrap stage1 exactly matches the reference compiler artifact", flush=True)
    compile_with(runtime, stage1, COMPILER, stage2, timeout=600)
    invoke(runtime, "check", stage2, timeout=600)
    assert_artifact_equal(stage2, stage1)
    print("PASS bootstrap stage2 exactly matches stage1", flush=True)

    source, expected = modular_fixture(directory)
    compare(runtime, [stage2], directory, "self-hosted-modular", source, expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", required=True, type=Path)
    parser.add_argument("--bootstrap-only", action="store_true", help="run just the self-bootstrap and stage2 fixture")
    args = parser.parse_args()
    executable = args.runtime.resolve()
    runtime = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]

    with tempfile.TemporaryDirectory(prefix="geobasic compiler ") as temporary:
        directory = Path(temporary)
        compiled_compiler = directory / "compiler-stage0.blc"
        invoke(runtime, "check", COMPILER)
        invoke(runtime, "compile", COMPILER, compiled_compiler)
        invoke(runtime, "check", compiled_compiler)
        compilers = [COMPILER, compiled_compiler]

        if args.bootstrap_only:
            bootstrap(runtime, compiled_compiler, directory)
            return

        compare(runtime, compilers, directory, "empty", "' no statements\n", [])
        compare(runtime, compilers, directory, "scalars", '''' a comment
Dim café As Integer = 4
Dim count = 3
Dim message As String = "Bath ""Spa"""
Dim ready As Boolean
Let count = count + café * 2
Print count
Print message & " 🚆"
Print ready
Print 1.5e1 / 2
Print -9223372036854775808
''', ["11", 'Bath "Spa" 🚆', "False", "7.5", "-9223372036854775808"])
        compare(runtime, compilers, directory, "control", '''Dim total As Integer
Dim value = 1
While value <= 4
    If value Mod 2 = 0 Then
        total = total + value
    Else
        total = total + 10
    End If
    value = value + 1
End While
Print total
Print False And (1 \\ 0 = 0)
Print True Or (1 \\ 0 = 0)
Print Not False
''', ["26", "False", "True", "True"])
        compare(runtime, compilers, directory, "for", '''Dim total As Integer
For value As Integer = 4 To 1 Step -1
    total = total + value
Next value
Print total
''', ["10"])
        compare(runtime, compilers, directory, "routines", '''Function Factorial(n As Integer) As Integer
    If n <= 1 Then
        Return 1
    Else
        Return n * Factorial(n - 1)
    End If
End Function

Sub Display(value As Integer)
    Print value
End Sub

Display(Factorial(5))
''', ["120"])
        compare(runtime, compilers, directory, "scopes-and-builtins", '''dIm value As integer = 9
If True Then
    Dim VALUE As INTEGER = 4
    Print ToStr(value) & LCase("X")
End If
Print VALUE
Print Min(3, 2.5)
Print Len("é")
Dim i As Integer
For i = 1 To 3
    Print i
Next
'''.replace("\n", "\r\n"), ["4x", "9", "2.5", "1", "1", "2", "3"])
        compare(runtime, compilers, directory, "literal-boundaries", 'Print .5\rPrint 001E+2\rPrint -0009223372036854775808\rPrint Nothing\rPrint ""\rPrint """"\r', ["0.5", "100", "-9223372036854775808", "Nothing", "", '"'])
        compare(runtime, compilers, directory, "unicode-ordinal-names", '''Function ſub() As Integer
    Return 7
End Function
Dim ſ = 1
Dim S = 2
Dim café = 3
Print ſ
Print s
Print CAFÉ
Print ſub()
''', ["1", "2", "3", "7"])
        compare(runtime, compilers, directory, "batched-output", "Print 1\n" * 1000, ["1"] * 1000)
        rejects(runtime, compilers, directory, "type-mismatch", 'Dim amount As Integer = "four"\n', "Integer")
        rejects(runtime, compilers, directory, "unknown-variable", 'Print unknownValue\n', "unknownValue")
        rejects(runtime, compilers, directory, "unterminated-string", 'Print "unfinished\n', "string")
        rejects(runtime, compilers, directory, "unsupported-record", 'Type Example\n    Number As Integer\nEnd Type\n', "Type")
        rejects(runtime, compilers, directory, "wrong-arity", 'Print Len("x", "y")\n', "arguments")
        rejects(runtime, compilers, directory, "missing-return", 'Function Value() As Integer\n    Print 42\nEnd Function\n', "return")
        rejects(runtime, compilers, directory, "out-of-scope", 'If True Then\n    Dim inside = 1\nEnd If\nPrint inside\n', "inside")
        rejects(runtime, compilers, directory, "malformed-exponent", 'Print 1e+\n', "exponent")
        rejects(runtime, compilers, directory, "integer-overflow", 'Print 9223372036854775808\n', "range")
        rejects(runtime, compilers, directory, "mismatched-next", 'For i As Integer = 1 To 3\n    Print i\nNext j\n', "Next i")
        rejects(runtime, compilers, directory, "distinct-unicode-names", 'Dim ſ = 1\nPrint S\n', "Unknown variable")

        source, expected = modular_fixture(directory)
        compare(runtime, compilers, directory, "modular-collections", source, expected)
        nested = directory / "nested"
        nested.mkdir()
        (nested / "Relative.bas").write_text('''Module Relative
    Import "../FixtureModel.bas"
    Function MakeName() As String
        Return FixtureModel.CreateItem("Bath", 5).Describe()
    End Function
End Module
''', encoding="utf-8")
        compare(runtime, compilers, directory, "relative-import", 'Import "nested/Relative.bas"\nPrint Relative.MakeName()\n', ["Bath:5"])
        module_rejections(runtime, compilers, directory)

        default_source = directory / "default output.bas"
        default_source.write_text("Print 42\n", encoding="utf-8")
        invoke(runtime, "run", COMPILER, stdin=f"{default_source}\n\n")
        default_destination = default_source.with_suffix(".blc")
        invoke(runtime, "check", default_destination)
        assert invoke(runtime, "run", default_destination).stdout.splitlines() == ["42"]
        print("PASS default bytecode output")
        bootstrap(runtime, compiled_compiler, directory)


if __name__ == "__main__":
    main()
