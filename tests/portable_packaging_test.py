"""Exercise macOS native checks and per-target portable packaging on any build host."""

from pathlib import Path
import struct
import subprocess
import sys
import tarfile
from tempfile import TemporaryDirectory
import unittest
import zipfile

from native_bundle_conformance import BUNDLE_SIGNATURE, check_bundle


SCRIPTS = Path(__file__).resolve().parents[1] / "scripts"
ARM64, X64 = 0x0100000C, 0x01000007


def mach(cpu, kind=2):
    # A thin mach_header_64 followed by LC_UUID.
    return struct.pack("<10I16x", 0xFEEDFACF, cpu, 0, kind, 1, 24, 0, 0, 0x1B, 24)


def universal(slices, wide=False):
    entry = struct.Struct(">IIQQI4x" if wide else ">IIIII")
    table = struct.pack(">II", 0xCAFEBABF if wide else 0xCAFEBABE, len(slices))
    start = len(table) + len(slices) * entry.size
    body = b""
    for cpu, content in slices:
        table += entry.pack(cpu, 0, start + len(body), len(content), 0)
        body += content
    return table + body


def bundle(host, libraries):
    """A .NET 6.0-format bundle with just the supplied native records."""
    data = bytearray(host + bytes(8) + BUNDLE_SIGNATURE)
    manifest = struct.pack("<III", 6, 0, len(libraries)) + b"\x02id" + bytes(40)
    for name, content in libraries.items():
        manifest += struct.pack("<QQQBB", len(data), len(content), 0, 2, len(name)) + name.encode()
        data.extend(content)
    struct.pack_into("<Q", data, len(host), len(data))
    return data + manifest


class PortablePackaging(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory(prefix="GeoBasic packaging ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def test_powershell_accepts_only_thin_executables_for_the_requested_cpu(self):
        path = self.root / "geobasic"
        for rid, cpu, other in [("osx-arm64", ARM64, X64), ("osx-x64", X64, ARM64)]:
            for label, data in [("valid", mach(cpu)), ("wrong CPU", mach(other)), ("dylib", mach(cpu, 6)),
                                ("truncated", mach(cpu)[:20]), ("incomplete commands", mach(cpu)[:-1]),
                                ("universal", universal([(cpu, mach(cpu))]))]:
                with self.subTest(rid=rid, case=label):
                    path.write_bytes(data)
                    result = subprocess.run(["pwsh", "-NoProfile", "-File", SCRIPTS / "Assert-NativeExecutable.ps1",
                                             "-Path", path, "-Runtime", rid], capture_output=True, text=True, timeout=30)
                    self.assertEqual(result.returncode == 0, label == "valid", result.stderr)

    def test_bundle_accepts_thin_sqlite_and_universal_skia(self):
        path = self.root / "geobasic"
        for rid, cpu in [("osx-arm64", ARM64), ("osx-x64", X64)]:
            for wide in (False, True):
                with self.subTest(rid=rid, wide=wide):
                    skia = universal([(X64, mach(X64, 6)), (ARM64, mach(ARM64, 6))], wide)
                    path.write_bytes(bundle(mach(cpu), {"libSkiaSharp.dylib": skia, "libe_sqlite3.dylib": mach(cpu, 6)}))
                    check_bundle(path, rid)

    def test_bundle_rejects_incompatible_hosts_and_libraries(self):
        path = self.root / "geobasic"
        host, dylib = mach(ARM64), mach(ARM64, 6)
        for label, launcher, skia in [
                ("wrong host", mach(X64), dylib), ("universal host", universal([(ARM64, host)]), dylib),
                ("dylib host", dylib, dylib), ("incomplete commands", host, dylib[:-1]),
                ("wrong library", host, mach(X64, 6)), ("executable library", host, host),
                ("missing slice", host, universal([(X64, mach(X64, 6))])),
                ("mislabelled slice", host, universal([(ARM64, mach(X64, 6))])),
                ("truncated table", host, universal([(ARM64, dylib)])[:12]),
                ("truncated slice", host, universal([(ARM64, dylib)])[:-1])]:
            with self.subTest(case=label):
                path.write_bytes(bundle(launcher, {"libe_sqlite3.dylib": dylib, "libSkiaSharp.dylib": skia}))
                with self.assertRaises(AssertionError):
                    check_bundle(path, "osx-arm64")

    def test_bundle_requires_both_native_dependencies(self):
        path = self.root / "geobasic"
        for present in ("libe_sqlite3.dylib", "libSkiaSharp.dylib"):
            with self.subTest(present=present):
                path.write_bytes(bundle(mach(X64), {present: mach(X64, 6)}))
                with self.assertRaisesRegex(AssertionError, "Missing native libraries"):
                    check_bundle(path, "osx-x64")

    def test_package_one_mac_target_preserves_launchers_and_notices(self):
        template = self.root / "osx-arm64"
        (template / "modules").mkdir(parents=True)
        (template / "modules/HttpApi.blc").write_bytes(b"module")
        (template / "modules/Data.blc").write_bytes(b"data module")
        (template / "modules/Xml.blc").write_bytes(b"xml module")
        (template / "Notices").mkdir()
        for name in ("THIRD-PARTY-NOTICES.txt", "DOTNET-LICENSE.TXT"):
            (template / "Notices" / name).write_bytes(b"notice")
        for name in ("geobasic", "geobasic-cs"):
            (template / name).write_bytes(mach(ARM64) + name.encode())
        result = subprocess.run([sys.executable, SCRIPTS / "package_portable.py", "--templates", self.root,
                                 "--output", self.root, "--version", "test", "--rid", "osx-arm64"],
                                capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stderr)
        with tarfile.open(self.root / "GeoBasic-test-osx-arm64.tar.gz") as archive:
            for name in ("geobasic", "geobasic-cs"):
                self.assertEqual(archive.getmember(name).mode, 0o755)
                self.assertEqual(archive.extractfile(name).read(), (template / name).read_bytes())
            self.assertEqual(archive.extractfile("modules/HttpApi.blc").read(), b"module")
            self.assertEqual(archive.extractfile("modules/Data.blc").read(), b"data module")
            self.assertEqual(archive.extractfile("modules/Xml.blc").read(), b"xml module")
        with zipfile.ZipFile(self.root / "GeoBasic-test-dependency-notices.zip") as archive:
            self.assertEqual(archive.read("osx-arm64/Notices/THIRD-PARTY-NOTICES.txt"), b"notice")


if __name__ == "__main__":
    unittest.main()
