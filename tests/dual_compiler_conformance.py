#!/usr/bin/env python3
"""Verify the two released self-contained commands and their shared bytecode format."""

import argparse
import os
import re
import subprocess
import tempfile
from pathlib import Path

COMMAND_PROGRAM = """Dim given = Arguments()
Print given.Length
For Each value In given
    Print "[" & value & "]"
Next value
SetExitCode(given.Length)
"""


def run(executable, *args, cwd, environment, stdin="", expected_code=0):
    result = subprocess.run(
        [str(executable), *(str(arg) for arg in args)],
        cwd=cwd, env=environment, input=stdin, capture_output=True,
        text=True, encoding="utf-8", timeout=180,
    )
    if result.returncode != expected_code:
        raise AssertionError(
            f"{executable.name} {' '.join(map(str, args))} returned "
            f"{result.returncode}, expected {expected_code}\n{result.stdout}\n{result.stderr}"
        )
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--self-hosted", required=True, type=Path)
    parser.add_argument("--reference", required=True, type=Path)
    args = parser.parse_args()
    self_hosted = args.self_hosted.resolve(strict=True)
    reference = args.reference.resolve(strict=True)
    suffix = ".exe" if os.name == "nt" else ""

    # Windows can hold a program that has just finished for a moment longer, which must not fail the checks.
    with tempfile.TemporaryDirectory(prefix="geobasic-dual-", ignore_cleanup_errors=True) as directory:
        working = Path(directory)
        environment = os.environ.copy()
        environment["GEOBASIC_MODULE_STORE"] = str(working / "module-store")
        kwargs = {"cwd": working, "environment": environment}

        self_help = run(self_hosted, "--help", **kwargs).stdout.splitlines()
        reference_help = run(reference, "--help", **kwargs).stdout.splitlines()
        assert self_help[0].startswith("GeoBasic ") and self_help[0] == reference_help[0]
        assert "Compiler: GeoBasic (self-hosted)" in self_help, self_help
        assert "Compiler: C# (reference)" in reference_help, reference_help
        for executable in (self_hosted, reference):
            assert run(executable, "--version", **kwargs).stdout.splitlines() == [self_help[0]]
        print("Both compiler identities and versions verified")

        http_source = Path(__file__).resolve().parents[1] / "examples" / "http-api.bas"
        application = working / "http application.bas"
        application.write_bytes(http_source.read_bytes())
        http_artifacts = []
        for executable in (self_hosted, reference):
            assert " serve " in run(executable, "--help", **kwargs).stdout
            assert "HttpApi\tpackaged\t" in run(executable, "query-modules", **kwargs).stdout
            module_path = executable.parent / "modules" / "HttpApi.blc"
            disassembly = run(executable, "disassemble", module_path, **kwargs).stdout
            assert "  ; HttpApi.bas:" in disassembly and "/HttpApi.bas:" not in disassembly.replace("\\", "/")
            run(executable, "check", application, **kwargs)
            artifact = working / (executable.name + "-http.blc")
            run(executable, "compile", application, artifact, **kwargs)
            http_artifacts.append(artifact.read_bytes())
        assert http_artifacts[0] == http_artifacts[1]
        print("Both compilers found the packaged HttpApi module and produced identical applications")

        command_source = working / "command.bas"
        command_source.write_text(COMMAND_PROGRAM, encoding="utf-8")
        given = ["Bath Spa", "", "--help", "-", "é"]
        reply = ["5", *(f"[{value}]" for value in given)]
        for executable, name in ((self_hosted, "command-self"), (reference, "command-reference")):
            artifact = working / (name + ".blc")
            linked = working / (name + suffix)
            run(executable, "compile", command_source, artifact, **kwargs)
            run(executable, "link", artifact, linked, **kwargs)
            for command in ((executable, "run", command_source), (executable, "run", artifact), (linked,)):
                assert run(*command, *given, expected_code=5, **kwargs).stdout.splitlines() == reply, command
                assert run(*command, **kwargs).stdout.splitlines() == ["0"], command
            typed = run(executable, "run", "-", *given, stdin=COMMAND_PROGRAM, expected_code=5, **kwargs)
            assert typed.stdout.splitlines() == reply
            # An error that the program does not catch replaces the code it set.
            run(executable, "run", "-", stdin='SetExitCode(9)\nThrow "failed"\n', expected_code=1, **kwargs)
            run(executable, "check", command_source, "extra", expected_code=2, **kwargs)
            run(executable, "repl", stdin="SetExitCode(Arguments().Length + 4)\n:quit\n", expected_code=4, **kwargs)
        assert (working / "command-self.blc").read_bytes() == (working / "command-reference.blc").read_bytes()
        print("Arguments and exit codes verified from source, bytecode, standard input and standalone programs")

        module_source = working / "FixtureShared.bas"
        module_source.write_text("""Module FixtureShared
    Delegate Function Transform(n As Integer) As Integer
    Function Scale(value As Integer) As Integer
        Return 4 * value
    End Function
    Function DefaultTransform() As Transform
        Return AddressOf Scale As Transform
    End Function
    Function AddOffset(offset As Integer) As Transform
        Return Function(value) Captures(offset As Integer) As Transform
            Return value + offset
        End Function
    End Function
End Module
""", encoding="utf-8")
        module = module_source.with_suffix(".blc")
        reference_module = working / "FixtureShared-reference.blc"
        run(self_hosted, "compile", module_source, **kwargs)
        run(reference, "compile", module_source, reference_module, **kwargs)
        assert module.read_bytes() == reference_module.read_bytes()
        run(reference, "check", module, **kwargs)
        module_source.unlink()

        program_source = working / "sample café.bas"
        program_source.write_text('''Import "FixtureShared.blc"
Const Limit = 2 * 7
Dim transform = FixtureShared.DefaultTransform()
Dim scaled = transform.Invoke(3)
While True
    If scaled = Limit Then
        Exit While
    ElseIf scaled < Limit Then
        scaled += Limit - scaled
        Continue While
    End If
End While
scaled -= 2
Select Case scaled
    Case 11, 12
        Print scaled
    Case Else
        Print "Unexpected scale"
End Select
Dim adjust = FixtureShared.AddOffset(2)
Print adjust.Invoke(scaled)
Print ReadLine()
''', encoding="utf-8")
        program = program_source.with_suffix(".blc")
        reference_program = working / "reference.blc"
        run(self_hosted, "check", program_source, **kwargs)
        run(reference, "check", program_source, **kwargs)
        assert not program.exists(), "Checking a source file must not create a bytecode file."
        run(self_hosted, "compile", program_source, **kwargs)
        run(reference, "compile", program_source, reference_program, **kwargs)
        assert program.read_bytes() == reference_program.read_bytes()
        run(self_hosted, "check", reference_program, **kwargs)
        run(reference, "check", program, **kwargs)
        expected = ["12", "14", "Bath"]
        for executable, artifact in ((self_hosted, reference_program), (reference, program)):
            assert run(executable, "run", artifact, stdin="Bath\n", **kwargs).stdout.splitlines() == expected
        print("Compiled-only module import, named function, closure, default output, check and cross-runtime execution verified")

        invalid = working / "Invalid.bas"
        invalid.write_text("Print 1e+\n", encoding="utf-8")
        previous = program.read_bytes()
        for executable in (self_hosted, reference):
            checked = run(executable, "check", invalid, expected_code=1, **kwargs)
            failure = run(executable, "compile", invalid, program, expected_code=1, **kwargs)
            for diagnostic in (checked, failure):
                location = re.search(r"^(.+?):([1-9]\d*):([1-9]\d*): error:", diagnostic.stderr, re.MULTILINE)
                assert location and Path(location[1]).samefile(invalid), diagnostic.stderr
                assert (int(location[2]), int(location[3])) == (1, 7), diagnostic.stderr
            assert program.read_bytes() == previous, "A failed compilation replaced a previously valid artifact."
        print("Invalid source rejected and existing output preserved by both compilers")

        if os.name != "nt":
            line_break_source = working / "new\nline.bas"
            line_break_source.write_text("Print 43\n", encoding="utf-8")
            self_artifact = line_break_source.with_suffix(".blc")
            reference_artifact = working / "newline-reference.blc"
            run(self_hosted, "compile", line_break_source, **kwargs)
            run(reference, "compile", line_break_source, reference_artifact, **kwargs)
            assert self_artifact.read_bytes() == reference_artifact.read_bytes()
            print("POSIX newline in source path verified")

        for executable, name, artifact in (
            (self_hosted, "linked-self", program), (reference, "linked-reference", reference_program)
        ):
            linked = working / (name + suffix)
            run(executable, "link", artifact, linked, **kwargs)
            assert run(linked, stdin="Bath\n", **kwargs).stdout.splitlines() == expected
        print("Both commands produced executable standalone programs")

        for executable, template, name in (
            (self_hosted, reference, "linked-reference-template"),
            (reference, self_hosted, "linked-self-template"),
        ):
            linked = working / (name + suffix)
            run(executable, "link", program, linked, "--template", template, **kwargs)
            assert run(linked, stdin="Bath\n", **kwargs).stdout.splitlines() == expected
        print("Cross-compiler linker templates verified")


if __name__ == "__main__":
    main()
