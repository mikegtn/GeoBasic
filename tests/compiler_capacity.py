"""Opt-in large-artifact interoperability checks for the GeoBasic compiler.

The fixture embeds ASCII payloads in ordinary string literals. Each literal is
present in both syntax metadata and bytecode, so substantial artifact sizes
can be tested without generating hundreds of thousands of declarations.
"""

import argparse
import hashlib
from pathlib import Path
import tempfile
import time

from compiler_conformance import COMPILER, compile_with, invoke


MIB = 1024 * 1024
MAX_ARTIFACT = 256 * MIB
CHUNK_SIZE = 4 * MIB


def write_payload_source(path, payload_size, *, module):
    """Write a source fixture with a small syntax tree and large string literals."""
    with path.open("wb") as stream:
        if module:
            stream.write(b"Module LargePayload\nFunction PayloadLength() As Integer\n")
        stream.write(b"Dim total = 0\n")
        remaining = payload_size
        index = 0
        while remaining:
            count = min(remaining, CHUNK_SIZE)
            stream.write(b'total = total + Len("')
            stream.write(bytes([ord("A") + index % 26]) * count)
            stream.write(b'")\n')
            remaining -= count
            index += 1
        if module:
            stream.write(b"Return total\nEnd Function\nEnd Module\n")
        else:
            stream.write(b"Print total\n")


def compare_large(actual, reference):
    """Compare byte for byte without loading two complete artifacts into Python."""
    assert actual.stat().st_size == reference.stat().st_size, (actual, reference)
    digest = hashlib.sha256()
    offset = 0
    with actual.open("rb") as left, reference.open("rb") as right:
        while data := left.read(MIB):
            other = right.read(MIB)
            if data != other:
                difference = next(i for i, (a, b) in enumerate(zip(data, other)) if a != b)
                raise AssertionError(f"{actual.name} differs at byte {offset + difference}")
            digest.update(data)
            offset += len(data)
        assert not right.read(1), reference
    assert 64 * MIB < offset <= MAX_ARTIFACT, (actual, offset)
    print(f"PASS {actual.name}: {offset:,} bytes, SHA-256 {digest.hexdigest()}", flush=True)


def timed(label, action):
    start = time.perf_counter()
    result = action()
    print(f"{label}: {time.perf_counter() - start:.2f} s", flush=True)
    return result


def check_large_module(runtime, compiler, directory, payload_size, timeout):
    source = directory / "LargePayload.bas"
    reference = directory / "native-module.blc"
    module = directory / "LargePayload.blc"
    write_payload_source(source, payload_size, module=True)

    timed("Reference module compile", lambda: invoke(runtime, "compile", source, reference, timeout=timeout))
    timed("Self-hosted module compile", lambda: compile_with(runtime, compiler, source, module, timeout=timeout))
    compare_large(module, reference)
    invoke(runtime, "check", module, timeout=timeout)

    # Only the compiled module is available when the consumer is linked.
    source.unlink()
    consumer = directory / "consumer.bas"
    consumer.write_bytes(b"Import LargePayload\nPrint LargePayload.PayloadLength()\n")
    reference_program = directory / "native-program.blc"
    program = directory / "self-hosted-program.blc"
    timed("Reference compiled-module import", lambda: invoke(runtime, "compile", consumer, reference_program, timeout=timeout))
    timed("Self-hosted compiled-module import", lambda: compile_with(runtime, compiler, consumer, program, timeout=timeout))
    compare_large(program, reference_program)
    invoke(runtime, "check", program, timeout=timeout)
    for artifact in (reference_program, program):
        result = invoke(runtime, "run", artifact, timeout=timeout)
        assert result.stdout.splitlines() == [str(payload_size)], (artifact, result.stdout)
    print("PASS verified and executed both large linked programs", flush=True)


def reject_without_replacement(runtime, compiler, source, destination, timeout):
    sentinel = b"existing destination"
    for name in ("reference", "self-hosted"):
        destination.write_bytes(sentinel)
        if name == "reference":
            result = invoke(runtime, "compile", source, destination, success=False, timeout=timeout)
        else:
            result = compile_with(runtime, compiler, source, destination, success=False, timeout=timeout)
        diagnostic = result.stderr.casefold()
        assert "file size" in diagnostic or "256 mib" in diagnostic, result.stderr
        assert destination.read_bytes() == sentinel, (name, destination)
    print(f"PASS both compilers reject {source.name} and preserve existing output", flush=True)


def check_oversize_input(runtime, compiler, directory, timeout):
    oversize = directory / "oversize.blc"
    with oversize.open("wb") as stream:
        stream.truncate(MAX_ARTIFACT + 1)
    source = directory / "oversize-import.bas"
    source.write_bytes(b'Import "oversize.blc"\nPrint 1\n')
    reject_without_replacement(runtime, compiler, source, directory / "oversize-import-output.blc", timeout)


def check_oversize_output(runtime, compiler, directory, timeout):
    source = directory / "oversize-output.bas"
    # The literal payloads alone occupy the entire file allowance once present
    # in both the metadata and the instruction stream. Headers and checksum
    # put the resulting artifact beyond the supported limit.
    write_payload_source(source, MAX_ARTIFACT // 2, module=False)
    reject_without_replacement(runtime, compiler, source, directory / "oversize-output.blc", timeout)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--compiler", type=Path, help="an existing compiled GeoBasic compiler; otherwise bootstrap from source")
    parser.add_argument("--artifact-mib", type=int, default=70, choices=range(65, 256), metavar="65..255")
    parser.add_argument("--oversize-output", action="store_true", help="also compile a 128 MiB source beyond the output limit")
    parser.add_argument("--timeout", type=int, default=600, help="maximum seconds for each compiler invocation")
    args = parser.parse_args()

    executable = args.runtime.resolve()
    runtime = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]
    with tempfile.TemporaryDirectory(prefix="geobasic capacity ") as temporary:
        directory = Path(temporary)
        compiler = args.compiler.resolve() if args.compiler else directory / "compiler.blc"
        if not args.compiler:
            invoke(runtime, "compile", COMPILER, compiler, timeout=args.timeout)
        invoke(runtime, "check", compiler, timeout=args.timeout)
        check_large_module(runtime, compiler, directory, args.artifact_mib * MIB // 2, args.timeout)
        check_oversize_input(runtime, compiler, directory, args.timeout)
        if args.oversize_output:
            check_oversize_output(runtime, compiler, directory, args.timeout)


if __name__ == "__main__":
    main()
