"""Verify the native apphost and bundled third-party libraries for a target RID."""

import argparse
from pathlib import Path, PurePosixPath
import struct
import zlib


BUNDLE_SIGNATURE = bytes.fromhex("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE")


def check_mach_o(data, rid, name, library):
    expected = 0x0100000C if rid == "osx-arm64" else 0x01000007
    # Apphosts must be thin. A universal dylib (e.g. SkiaSharp) has a big-endian
    # fat_arch or fat_arch_64 table followed by independent Mach-O images.
    if library and data[:4] in (b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf"):
        assert len(data) >= 8, f"{name}: truncated universal header"
        entry = struct.Struct(">IIIII" if data[3] == 0xBE else ">IIQQII")
        count = struct.unpack_from(">I", data, 4)[0]
        end = 8 + count * entry.size
        assert end <= len(data), f"{name}: truncated architecture table"
        for i in range(count):
            cpu, _, start, size, *_ = entry.unpack_from(data, 8 + i * entry.size)
            if cpu == expected:
                assert end <= start and start + size <= len(data), f"{name}: invalid {rid} slice"
                data = memoryview(data)[start:start + size]
                break
        else:
            raise AssertionError(f"{name}: missing {rid} slice")
    assert len(data) >= 32 and data[:4] == b"\xcf\xfa\xed\xfe", f"{name}: expected thin 64-bit Mach-O"
    cpu, _, kind, count, size = struct.unpack_from("<5I", data, 4)
    assert cpu == expected, f"{name}: CPU {cpu:#x}, expected {expected:#x}"
    assert kind == (6 if library else 2), f"{name}: incorrect Mach-O file type {kind}"
    assert count and count * 8 <= size <= len(data) - 32, f"{name}: invalid Mach-O load command table"


def check_architecture(data, rid, name, *, library=False):
    if rid.startswith("win-"):
        assert data[:2] == b"MZ", f"{name}: expected Windows PE"
        header = struct.unpack_from("<I", data, 0x3C)[0]
        assert data[header:header + 4] == b"PE\0\0", f"{name}: invalid PE signature"
        machine = struct.unpack_from("<H", data, header + 4)[0]
        expected = 0xAA64 if rid.endswith("arm64") else 0x8664
        assert machine == expected, f"{name}: machine {machine:#06x}, expected {expected:#06x}"
        assert struct.unpack_from("<H", data, header + 24)[0] == 0x20B, f"{name}: expected PE32+"
    elif rid.startswith("osx-"):
        check_mach_o(data, rid, name, library)
    else:
        assert data[:6] == b"\x7fELF\x02\x01", f"{name}: expected little-endian ELF64"
        machine = struct.unpack_from("<H", data, 18)[0]
        expected = 183 if rid.endswith("arm64") else 62
        assert machine == expected, f"{name}: machine {machine}, expected {expected}"


def read_string(data, offset):
    size = 0
    for shift in range(0, 35, 7):
        byte = data[offset]
        offset += 1
        size |= (byte & 0x7F) << shift
        if not byte & 0x80:
            return data[offset:offset + size].decode("utf-8"), offset + size
    raise AssertionError("Invalid bundle manifest string")


def check_bundle(path, rid):
    data = path.read_bytes()
    check_architecture(data, rid, path.name)
    marker = data.index(BUNDLE_SIGNATURE)
    manifest = struct.unpack_from("<Q", data, marker - 8)[0]
    major, minor, count = struct.unpack_from("<III", data, manifest)
    assert (major, minor) == (6, 0) and 0 < count <= 10000, "Unsupported .NET bundle manifest"
    _, offset = read_string(data, manifest + 12)  # Bundle ID.
    offset += 40  # deps.json location, runtimeconfig.json location and bundle flags.
    native = set()
    for _ in range(count):
        start, size, packed, kind = struct.unpack_from("<QQQB", data, offset)
        name, offset = read_string(data, offset + 25)
        if kind != 2:  # FileType.NativeBinary.
            continue
        contents = data[start:start + (packed or size)]
        if packed:
            contents = zlib.decompress(contents, -15)
        assert len(contents) == size, f"{name}: incorrect extracted size"
        check_architecture(contents, rid, name, library=True)
        native.add(PurePosixPath(name).name)
    if rid.startswith("win-"):
        expected = {"Microsoft.Data.SqlClient.SNI.dll", "WebView2Loader.dll", "libSkiaSharp.dll", "e_sqlite3.dll"}
    elif rid.startswith("osx-"):
        expected = {"libSkiaSharp.dylib", "libe_sqlite3.dylib"}
    else:
        expected = {"libSkiaSharp.so", "libe_sqlite3.so"}
    assert expected <= native, f"Missing native libraries: {expected - native}"
    print(f"PASS {rid}: {path.name} plus {', '.join(sorted(native))}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--rid", choices=("win-x64", "win-arm64", "linux-x64", "linux-arm64",
                                          "osx-x64", "osx-arm64"), required=True)
    arguments = parser.parse_args()
    if not __debug__:
        parser.error("The native bundle checks require Python assertions")
    check_bundle(arguments.runtime.resolve(strict=True), arguments.rid)


if __name__ == "__main__":
    main()
