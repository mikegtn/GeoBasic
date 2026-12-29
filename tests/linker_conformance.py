"""Verify a published self-contained GeoBasic host and linked executables."""
import argparse
import base64
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

EXPECTED = ["Hello Bristol", "13", "#FF112233", "1", "True", "Bristol"]
MODULE = """Module Greeting
    Function Greet(name As String) As String
        Return "Hello " & name
    End Function
End Module
"""
PROGRAM = """Import Greeting
Import Math
Import Map
Dim name = ReadLine()
Print Greeting.Greet(name)
Print Math.Hypot(5, 12)
Dim canvas = New UICanvas(20, 20)
canvas.Clear("#FF112233")
Print canvas.GetPixel(0, 0)
Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
Try
    db.ExecuteSql("CREATE TABLE samples (id INTEGER)")
    db.ExecuteSql("INSERT INTO samples VALUES (1)")
    Print db.Count(New DBQuery("samples"))
Finally
    db.Close()
End Try
Dim view = Map.Attach(canvas)
Print Len(view.LeafletHtml()) > 10000
WriteText("result.txt", name)
Print ReadText("result.txt")
"""


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def run(executable, *args, cwd, stdin="", code=0, diagnostic=None, environment=None):
    process = subprocess.run(
        [str(executable), *(str(arg) for arg in args)], cwd=cwd, input=stdin,
        capture_output=True, text=True, encoding="utf-8", env=environment,
        timeout=90, check=False,
    )
    if process.returncode != code:
        raise AssertionError(f"{executable} {args}: expected exit {code}, got {process.returncode}\n"
                             f"stdout:\n{process.stdout}\nstderr:\n{process.stderr}")
    if diagnostic and diagnostic not in process.stderr:
        raise AssertionError(f"Missing diagnostic {diagnostic!r}: {process.stderr}")
    return process.stdout.removeprefix("\ufeff").strip().splitlines()


def assert_program(executable, directory, environment, *arguments):
    result = run(executable, *arguments, cwd=directory, stdin="Bristol\n", environment=environment)
    if result != EXPECTED or (directory / "result.txt").read_text(encoding="utf-8-sig") != "Bristol":
        raise AssertionError(f"Incorrect standalone output: {result}")


def write_damaged(path, data):
    path.write_bytes(data)
    if os.name != "nt":
        path.chmod(0o755)
    if sys.platform == "darwin":
        # macOS checks the outer signature before GeoBasic can diagnose the
        # damaged inner bytecode. Sign only this deliberately broken fixture.
        subprocess.run(["/usr/bin/codesign", "--force", "--sign", "-", "--timestamp=none",
                        "--identifier", "geobasic.test.damaged", path], check=True, timeout=30)


def sign_windows(paths, thumbprint):
    if os.name != "nt":
        raise AssertionError("Authenticode signing requires Windows.")
    script = r"""
$ErrorActionPreference = 'Stop'
Import-Module Microsoft.PowerShell.Security
$cert = Get-Item -LiteralPath ("Cert:\CurrentUser\My\" + $env:GEOBASIC_TEST_SIGN_CERT)
foreach ($file in $env:GEOBASIC_TEST_SIGN_FILES.Split('|')) {
    $signed = Set-AuthenticodeSignature -LiteralPath $file -Certificate $cert -HashAlgorithm SHA256
    if ($null -eq $signed.SignerCertificate -or $signed.SignerCertificate.Thumbprint -ne $cert.Thumbprint) {
        throw "Authenticode did not sign $file"
    }
}
"""
    environment = os.environ.copy()
    environment.pop("PSModulePath", None)
    environment["GEOBASIC_TEST_SIGN_CERT"] = thumbprint
    environment["GEOBASIC_TEST_SIGN_FILES"] = "|".join(str(path) for path in paths)
    encoded = base64.b64encode(script.encode("utf-16-le")).decode("ascii")
    shell = shutil.which("pwsh") or "powershell.exe"
    signed = subprocess.run([shell, "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
                            env=environment, capture_output=True, text=True, timeout=120)
    if signed.returncode:
        raise AssertionError(f"Signing failed: {signed.stdout}\n{signed.stderr}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True, help="Unlinked self-contained GeoBasic executable")
    parser.add_argument("--sign-check", metavar="THUMBPRINT",
                        help="Also test Authenticode using an existing current-user signing certificate")
    options = parser.parse_args()
    runtime = options.runtime.resolve(strict=True)
    suffix = ".exe" if os.name == "nt" else ""

    with tempfile.TemporaryDirectory(prefix="geobasic-linker-") as temp:
        root = Path(temp)
        source = root / "source"
        source.mkdir()
        release = root / "release"
        release.mkdir()
        working = root / "working"
        working.mkdir()
        unlinked_hash = digest(runtime)
        module = source / "Greeting.bas"
        module.write_text(MODULE, encoding="utf-8")
        program = source / "hello.bas"
        program.write_text(PROGRAM, encoding="utf-8")
        compiled_module = module.with_suffix(".blc")
        compiled = program.with_suffix(".blc")
        run(runtime, "compile", module, cwd=root)
        module.unlink()
        run(runtime, "compile", program, cwd=root)
        output = run(runtime, "run", compiled, cwd=working, stdin="Bristol\n")
        if output != EXPECTED:
            raise AssertionError(f"Compiled program fixture output differs from the expected result: {output}")

        run(runtime, "link", compiled, cwd=root)
        default = source / ("hello" + suffix)
        linked = release / ("my program" + suffix)
        run(runtime, "link", compiled, linked, "--template", runtime, cwd=root)
        if digest(default) != digest(linked):
            raise AssertionError("Equivalent links produced different executable bytes.")
        first_link_hash = digest(linked)
        run(runtime, "link", compiled, linked, cwd=root)
        if digest(linked) != first_link_hash:
            raise AssertionError("Relinking an executable produced different bytes.")
        print("PASS self-contained host, default and explicit linkage, deterministic output")

        unrelated = release / ("unrelated" + suffix)
        unrelated.write_bytes(b"keep this file")
        rejected = release / ("rejected" + suffix)
        run(runtime, "link", compiled_module, rejected, cwd=root, code=1, diagnostic="not a module")
        run(runtime, "link", program, rejected, cwd=root, code=2, diagnostic="requires a .blc")
        bad_bytecode = source / "bad.blc"
        contents = bytearray(compiled.read_bytes())
        contents[-1] ^= 1
        bad_bytecode.write_bytes(contents)
        run(runtime, "link", bad_bytecode, rejected, cwd=root, code=1, diagnostic="checksum")
        run(runtime, "link", compiled, rejected, "--template", unrelated, cwd=root, code=2,
            diagnostic="Invalid GeoBasic linker template")
        wrong_rid = "linux-x64" if os.name == "nt" else "win-x64"
        run(runtime, "link", compiled, rejected, "--template", runtime, "--rid", wrong_rid,
            cwd=root, code=2, diagnostic="requested target")
        run(runtime, "link", compiled, compiled, cwd=root, code=2, diagnostic="cannot overwrite")
        run(runtime, "link", compiled, runtime, cwd=root, code=2, diagnostic="cannot overwrite")
        run(runtime, "link", compiled, unrelated, cwd=root, code=2, diagnostic="already exists")
        run(runtime, "link", compiled, rejected, "--template", linked, cwd=root, code=2,
            diagnostic="already contains data")
        if rejected.exists() or unrelated.read_bytes() != b"keep this file" or digest(runtime) != unlinked_hash:
            raise AssertionError("Rejected link modified a source, template, or existing output.")
        unrelated.unlink()
        print("PASS invalid artifacts, target and template rejection, safe output replacement")

        failed_source = source / "failure.bas"
        failed_source.write_text('Throw "linked failure"\n', encoding="utf-8")
        failed_executable = root / ("failure" + suffix)
        run(runtime, "compile", failed_source, cwd=root)
        run(runtime, "link", failed_source.with_suffix(".blc"), failed_executable, cwd=root)

        # Remove every source dependency and use a fresh native extraction
        # directory, disabling SDK discovery to exercise the self-contained EXE.
        for file in source.iterdir():
            file.unlink()
        source.rmdir()
        isolated = os.environ.copy()
        isolated["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = str(root / "native-extract")
        isolated["DOTNET_ROOT"] = str(root / "no-dotnet")
        isolated["DOTNET_ROOT_X64"] = str(root / "no-dotnet")
        isolated["DOTNET_ROOT_ARM64"] = str(root / "no-dotnet")
        isolated["PATH"] = ""
        assert_program(linked, working, isolated)
        assert_program(linked, working, isolated, "--help")
        assert_program(linked, working, isolated, "debug-adapter")
        run(failed_executable, cwd=working, code=1, diagnostic="linked failure", environment=isolated)
        print("PASS standalone program, compiled import, Math, SQLite/Skia, Leaflet assets, stdio and exit code")

        linked_bytes = bytearray(linked.read_bytes())
        marker = linked_bytes.rfind(b"GB-LINK-PROGRAM!")
        if marker < 0:
            raise AssertionError("Missing linked program marker.")
        linked_bytes[marker + 16 + 4 + 4 + 32] ^= 1
        damaged = root / ("damaged" + suffix)
        write_damaged(damaged, linked_bytes)
        run(damaged, "--help", cwd=working, code=2, diagnostic="checksum", environment=isolated)
        linked_bytes = bytearray(linked.read_bytes())
        footer = linked_bytes.rfind(b"GB-END-PROGRAM!!")
        if footer < 0:
            raise AssertionError("Missing linked program footer.")
        linked_bytes[footer] ^= 1
        damaged = root / ("damaged-footer" + suffix)
        write_damaged(damaged, linked_bytes)
        run(damaged, cwd=working, code=2, diagnostic="footer", environment=isolated)
        print("PASS damaged standalone payload and footer detection")

        if options.sign_check:
            signed_template = root / "signed-runtime.exe"
            signed_program = root / "signed-program.exe"
            shutil.copy2(runtime, signed_template)
            shutil.copy2(linked, signed_program)
            sign_windows([signed_template, signed_program], options.sign_check)
            assert_program(signed_program, working, isolated)
            signed_source = root / "resign.bas"
            signed_source.write_text('Print "signed template"\n', encoding="utf-8")
            resigned = root / "resign.exe"
            run(runtime, "compile", signed_source, cwd=root)
            run(runtime, "link", signed_source.with_suffix(".blc"), resigned, "--template", signed_template, cwd=root)
            if run(resigned, cwd=working, environment=isolated) != ["signed template"]:
                raise AssertionError("Linking with a signed template failed.")
            print("PASS Authenticode signed linked executable and signed runtime template")

    print("PASS standalone linker conformance")


if __name__ == "__main__":
    main()
