"""Link with real macOS templates, including from a Windows or Linux host."""

import argparse
import hashlib
from pathlib import Path
import struct
import subprocess
import sys
import tempfile

from native_bundle_conformance import BUNDLE_SIGNATURE, read_string


def commands(data):
    count, size = struct.unpack_from("<II", data, 16)
    pos = 32
    for _ in range(count):
        cmd, length = struct.unpack_from("<II", data, pos)
        yield cmd, pos
        pos += length
    assert pos == 32 + size


def check_signature(data, rid):
    """Check the signature against the final bytes, including the new load commands."""
    magic, cpu, _, kind = struct.unpack_from("<4I", data)
    assert magic == 0xFEEDFACF and kind == 2
    assert cpu == {"osx-arm64": 0x100000C, "osx-x64": 0x1000007}[rid]
    loads = list(commands(data))
    sig, = [p for cmd, p in loads if cmd == 0x1D]
    sym, = [p for cmd, p in loads if cmd == 2]
    segment, = [p for cmd, p in loads if cmd == 0x19 and data[p + 8:p + 19] == b"__LINKEDIT\0"]
    start, length = struct.unpack_from("<II", data, sig + 8)
    assert start % 16 == 0 and start + length == len(data)
    vmsize, offset, filesize = struct.unpack_from("<QQQ", data, segment + 32)
    assert offset + filesize == len(data) and vmsize >= filesize
    strings, string_size = struct.unpack_from("<II", data, sym + 16)
    assert 0 <= start - (strings + string_size) < 16
    magic, total, slots = struct.unpack_from(">3I", data, start)
    assert magic == 0xFADE0CC0 and total <= length
    blobs = dict(struct.unpack_from(">II", data, start + 12 + 8 * i) for i in range(slots))
    directory = start + blobs[0]
    magic, size, version, flags, hashes, _, special, pages, limit = struct.unpack_from(">9I", data, directory)
    assert magic == 0xFADE0C02 and version >= 0x20400 and flags & 2
    assert limit == start and data[directory + 36:directory + 40] == bytes([32, 2, 0, 12])
    assert hashes + pages * 32 <= size and pages == (limit + 4095) // 4096
    h = directory + hashes
    for slot in range(1, special + 1):
        expected = bytes(32)
        if slot in blobs:
            p = start + blobs[slot]
            blob_size, = struct.unpack_from(">I", data, p + 4)
            expected = hashlib.sha256(data[p:p + blob_size]).digest()
        assert data[h - slot * 32:h - (slot - 1) * 32] == expected
    for i in range(pages):
        block = data[i * 4096:min((i + 1) * 4096, limit)]
        assert data[h + i * 32:h + (i + 1) * 32] == hashlib.sha256(block).digest(), i
    return strings + string_size


def check_payload(data, end, bytecode):
    manifest, = struct.unpack_from("<Q", data, data.index(BUNDLE_SIGNATURE) - 8)
    count, = struct.unpack_from("<I", data, manifest + 8)
    _, offset = read_string(data, manifest + 12)
    offset += 40
    for _ in range(count):
        _, offset = read_string(data, offset + 25)
    expected = (b"GB-LINK-PROGRAM!" + struct.pack("<II", 1, len(bytecode)) +
                hashlib.sha256(bytecode).digest() + bytecode + b"GB-END-PROGRAM!!")
    assert data[offset:end] == expected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True, help="Runnable GeoBasic CLI or DLL on this computer")
    parser.add_argument("--template", type=Path, required=True)
    parser.add_argument("--rid", choices=["osx-x64", "osx-arm64"], required=True)
    args = parser.parse_args()
    cli = (["dotnet"] if args.runtime.suffix == ".dll" else []) + [str(args.runtime.resolve())]
    rid = args.rid
    template = args.template.resolve()

    def run(*arguments, error=None):
        result = subprocess.run([*cli, *arguments], capture_output=True, text=True, timeout=90)
        assert result.returncode == (2 if error else 0), (result.stdout, result.stderr)
        if error:
            assert error in result.stderr, result.stderr

    with tempfile.TemporaryDirectory(prefix="GeoBasic Mac link ") as tmp:
        directory = Path(tmp)
        source = directory / "counter.bas"
        source.write_text('Print "Linked for macOS"\n', encoding="utf-8")
        compiled = source.with_suffix(".blc")
        run("compile", source, compiled)
        linked = directory / "linked program"
        run("link", compiled, linked, "--rid", rid, "--template", template)
        data = linked.read_bytes()
        check_payload(data, check_signature(data, rid), compiled.read_bytes())
        if sys.platform == "darwin":
            subprocess.run(["/usr/bin/codesign", "--verify", "--strict", linked], check=True)
            assert subprocess.check_output([linked], text=True).strip() == "Linked for macOS"
        original = hashlib.sha256(data).digest()
        run("link", compiled, linked, "--rid", rid, "--template", template)
        assert hashlib.sha256(linked.read_bytes()).digest() == original
        print(f"PASS {rid} linked payload, ad hoc signature and reproducible relink")

        wrong = "osx-x64" if rid == "osx-arm64" else "osx-arm64"
        run("link", compiled, linked, "--rid", wrong, "--template", template, error="requested target")
        run("link", compiled, directory / "other", "--rid", rid, "--template", linked,
            error="already contains data")
        malformed = directory / "malformed"
        raw = bytearray(template.read_bytes())
        sig, = [p for cmd, p in commands(raw) if cmd == 0x1D]
        sym, = [p for cmd, p in commands(raw) if cmd == 2]
        for position, value in [(4, 0), (12, 6), (20, 0xFFFFFFFF), (36, 0),
                                (sig + 8, 1), (sig + 12, 0xFFFFFFFF), (sym + 20, 0xFFFFFFFF)]:
            saved = raw[position:position + 4]
            struct.pack_into("<I", raw, position, value)
            malformed.write_bytes(raw)
            run("link", compiled, linked, "--rid", rid, "--template", malformed,
                error="Invalid GeoBasic linker template")
            raw[position:position + 4] = saved
        assert hashlib.sha256(linked.read_bytes()).digest() == original
        print(f"PASS {rid} mismatched architecture, invalid headers and safe output replacement")


if __name__ == "__main__":
    main()
