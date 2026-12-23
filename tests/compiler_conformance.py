"""Compare the GeoBasic-written compiler with the reference compiler and VM."""

import argparse
from pathlib import Path
import re
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
COMPILER = ROOT / "compiler" / "main.bas"


def invoke(runtime, *arguments, stdin="", success=True):
    result = subprocess.run(
        [*runtime, *(str(argument) for argument in arguments)], cwd=ROOT,
        input=stdin, capture_output=True, text=True, encoding="utf-8",
        timeout=120, check=False,
    )
    if (result.returncode == 0) != success:
        raise AssertionError(
            f"{arguments}: unexpected exit code {result.returncode}\n"
            f"stdout:\n{result.stdout}\nstderr:\n{result.stderr}"
        )
    return result


def compile_with(runtime, compiler, source, destination, success=True):
    return invoke(runtime, "run", compiler, stdin=f"{source}\n{destination}\n", success=success)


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
        assert destination.read_bytes() == reference.read_bytes(), (name, compiler, "artifact mismatch")
    print(f"PASS {name} (source and bytecode compiler)")


def rejects(runtime, compilers, directory, name, source, diagnostic):
    path = directory / f"{name}.bas"
    path.write_text(source, encoding="utf-8")
    for index, compiler in enumerate(compilers):
        destination = directory / f"{name}-{index}.blc"
        result = compile_with(runtime, compiler, path, destination, success=False)
        location = re.search(r"error: (.+?):([1-9]\d*):([1-9]\d*):", result.stderr)
        assert location and Path(location[1]).samefile(path), result.stderr
        assert diagnostic.casefold() in result.stderr.casefold(), result.stderr
        assert not destination.exists(), (name, "failed compile created bytecode")

        original = b"existing destination"
        destination.write_bytes(original)
        compile_with(runtime, compiler, path, destination, success=False)
        assert destination.read_bytes() == original, (name, "failed compile replaced destination")
    print(f"PASS rejects {name} and preserves existing output")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", required=True, type=Path)
    executable = parser.parse_args().runtime.resolve()
    runtime = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]

    with tempfile.TemporaryDirectory(prefix="geobasic compiler ") as temporary:
        directory = Path(temporary)
        compiled_compiler = directory / "compiler.blc"
        invoke(runtime, "check", COMPILER)
        invoke(runtime, "compile", COMPILER, compiled_compiler)
        invoke(runtime, "check", compiled_compiler)
        compilers = [COMPILER, compiled_compiler]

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
        rejects(runtime, compilers, directory, "unsupported-class", 'Class Example\nEnd Class\n', "Class")
        rejects(runtime, compilers, directory, "wrong-arity", 'Print Len("x", "y")\n', "arguments")
        rejects(runtime, compilers, directory, "missing-return", 'Function Value() As Integer\n    Print 42\nEnd Function\n', "return")
        rejects(runtime, compilers, directory, "out-of-scope", 'If True Then\n    Dim inside = 1\nEnd If\nPrint inside\n', "inside")
        rejects(runtime, compilers, directory, "malformed-exponent", 'Print 1e+\n', "exponent")
        rejects(runtime, compilers, directory, "integer-overflow", 'Print 9223372036854775808\n', "range")
        rejects(runtime, compilers, directory, "mismatched-next", 'For i As Integer = 1 To 3\n    Print i\nNext j\n', "Next i")
        rejects(runtime, compilers, directory, "distinct-unicode-names", 'Dim ſ = 1\nPrint S\n', "Unknown variable")

        default_source = directory / "default output.bas"
        default_source.write_text("Print 42\n", encoding="utf-8")
        invoke(runtime, "run", COMPILER, stdin=f"{default_source}\n\n")
        default_destination = default_source.with_suffix(".blc")
        invoke(runtime, "check", default_destination)
        assert invoke(runtime, "run", default_destination).stdout.splitlines() == ["42"]
        print("PASS default bytecode output")


if __name__ == "__main__":
    main()
