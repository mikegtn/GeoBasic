"""Run with python -B experiments/browser/audit_test.py. No SDK or network required."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import audit


class AuditTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / "wwwroot"
        self.log = self.root.parent / "publish.log"
        self.log.write_text("GeoBasic.BrowserProbe -> probe.dll\n", encoding="utf-8")
        self.smoke = self.root.parent / "smoke.log"
        self.files = {
            "index.html": 13, "index.html.gz": 7, "index.html.br": 5,
            "worker.js": 31, "_framework/dotnet.js": 101,
            "_framework/dotnet.native.1234567890.wasm": 400,
            "_framework/GeoBasic.BrowserProbe.abc1234567.wasm": 500,
        }
        for name, size in self.files.items():
            self.asset(name, size)

    def asset(self, name, size):
        path = self.root / name
        path.parent.mkdir(exist_ok=True, parents=True)
        path.write_bytes(b"x" * size)

    def run_gate(self):
        return subprocess.run([sys.executable, "-B", audit.__file__, self.root, self.log,
                               "--json", "--check-hosts"], text=True, capture_output=True)

    def test_encodings_and_gate(self):
        clean = self.run_gate()
        self.assertEqual(clean.returncode, 0, clean.stderr)
        inventory = json.loads(clean.stdout)
        self.assertEqual(inventory["all_files_bytes"], 1057)
        self.assertEqual(inventory["identity_bytes"], 1045)
        self.assertEqual(inventory["gzip_or_identity_bytes"], 1039)
        self.assertEqual(inventory["first_response"], [])
        self.asset("_framework/fr/Microsoft.Data.SqlClient.resources.abc1234567.wasm", 11)
        self.asset("_framework/System.Data.Common.wasm", 5)
        self.asset("_framework/MySqlConnector.dll", 17)
        self.asset("_framework/ModelContextProtocol.Core.wasm", 13)
        self.asset("_framework/SkiaSharp.wasm", 19)
        blocked = self.run_gate()
        self.assertEqual(blocked.returncode, 1, blocked.stderr)
        result = json.loads(blocked.stdout)
        self.assertEqual(len(result["host_assets"]), 4)
        self.assertEqual(result["groups"]["database"]["files"], 2)

    def test_warning_sources(self):
        self.log.write_text(
            "GeoBasic.BrowserProbe -> probe.dll\n"
            r"C:\work\BytecodeFile.cs(2,12): Trim analysis warning IL2026: details" "\n"
            "/repo/BytecodeFile.cs(1,2): Trim analysis warning IL2026: details\n"
            "ILLink : Trim analysis warning IL2026: Microsoft.Data.SqlClient.Foo()\n"
            "/sdk/System.Private.CoreLib.dll : warning IL2104: library\n"
            "warning : NativeFileReference=artifacts/e_sqlite3.a\n", encoding="utf-16")
        result = audit.audit(self.root, self.log)
        self.assertEqual(result["linker_warning_lines"], 4)
        self.assertEqual(result["warnings"], [
            {"code": "IL2026", "source": "BytecodeFile.cs", "count": 2},
            {"code": "IL2026", "source": "Microsoft.Data.SqlClient", "count": 1},
            {"code": "IL2104", "source": "System.Private.CoreLib.dll", "count": 1},
        ])
        self.assertTrue(result["unlinked_sqlite_archive"])
        self.assertEqual(self.run_gate().returncode, 1)

    def test_actual_response_bodies(self):
        raw = {k: v for k, v in self.files.items() if not k.endswith((".gz", ".br"))}
        gzip = dict(raw)
        del gzip["index.html"]
        gzip["index.html.gz"] = 7
        gzip["worker.js"] *= 2  # Two whole responses for the same file.
        log = ("chrome 159.0 gzip\nFirst load response body bytes 1070\n"
               f"First response bytes by file {json.dumps(gzip)}\n"
               "PASS browser smoke chrome\n"
               "firefox 159.0 identity\nFirst load response body bytes 1045\n"
               f"First response bytes by file {json.dumps(raw)}\n"
               "PASS browser smoke firefox\n")
        self.smoke.write_text(log, encoding="utf-8")
        result = audit.audit(self.root, self.log, self.smoke)
        self.assertEqual([m["body_bytes"] for m in result["first_response"]], [1070, 1045])
        for broken in (log.replace("1045", "5"), log + "chrome 159.0 gzip\n",
                       log.replace("worker.js", "../other.js"), log.replace(": 62", ": 61"),
                       log.replace("PASS browser smoke firefox", ""),
                       log + "Traceback (most recent call last):\n",
                       log.replace("PASS browser smoke chrome", "PASS browser smoke firefox")):
            self.smoke.write_text(broken, encoding="utf-8")
            with self.assertRaises(ValueError):
                audit.audit(self.root, self.log, self.smoke)

    def test_m1_budget_and_required_browsers(self):
        result = audit.audit(self.root, self.log)
        self.assertEqual(len(list(audit.m1_findings(result))), 2)
        result["first_response"] = [
            {"browser": "chrome 159.0 gzip", "body_bytes": 5_800_000},
            {"browser": "firefox 159.0 identity", "body_bytes": 9_000_000},
        ]
        self.assertEqual(list(audit.m1_findings(result)), ["Missing firefox gzip smoke measurement."])
        result["first_response"].append({"browser": "firefox 159.0 gzip", "body_bytes": 5_800_001})
        self.assertIn("firefox exceeded", next(audit.m1_findings(result)))
        result["first_response"][-1]["body_bytes"] -= 1
        self.assertEqual(list(audit.m1_findings(result)), [])
        result["linker_warning_lines"] = 1
        self.assertIn("Linker warnings", next(audit.m1_findings(result)))

    def test_stale_publish(self):
        self.asset("_framework/GeoBasic.BrowserProbe.0000000000.wasm", 12)
        with self.assertRaisesRegex(ValueError, "fresh folder"):
            audit.audit(self.root, self.log)


if __name__ == "__main__":
    unittest.main()
