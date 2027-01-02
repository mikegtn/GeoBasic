"""Inventory a fresh browser probe publish and its .NET linker diagnostics.

This measures published files. Use smoke.py to measure HTTP response bodies.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import sys


# Exact assembly names or namespace prefixes. Keep shared framework libraries separate.
HOSTS = {
    "database": ("Microsoft.Data.SqlClient", "Microsoft.Data.Sqlite", "Microsoft.SqlServer",
                 "MySqlConnector", "Npgsql", "SQLitePCLRaw"),
    "MCP and AI": ("ModelContextProtocol", "Microsoft.Extensions.AI"),
    "graphics": ("SkiaSharp", "Microsoft.Web.WebView2"),
}


def category(name):
    if name.endswith((".wasm", ".dll")):
        # .NET 10 inserts a ten-character fingerprint immediately before the extension.
        assembly = re.sub(r"(?:\.[a-z0-9]{10})?\.(?:wasm|dll)$", "", name)
        for group, prefixes in HOSTS.items():
            if any(assembly == p or assembly.startswith(p + ".") for p in prefixes):
                return group
        if assembly in ("GeoBasic.BrowserProbe", "GeoBasic.Core"):
            return assembly
        if assembly == "dotnet.native":
            return "native runtime"
        return "other assemblies"
    if name.startswith("icudt") and name.endswith(".dat"):
        return "ICU data"
    return "page, scripts and other"


def read_lines(log):
    data = log.read_bytes()
    encoding = "utf-16" if data.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"
    return data.decode(encoding).splitlines()


def diagnostics(log):
    lines = read_lines(log)
    if not any("GeoBasic.BrowserProbe ->" in line for line in lines):
        raise ValueError("Supply the full, uncoloured .NET publish log for GeoBasic.BrowserProbe")
    if any("Build FAILED." in line or ": error " in line for line in lines):
        raise ValueError("Publish log contains a build failure")
    warnings = Counter()
    for line in lines:
        warning = re.search(r"\bwarning (IL\d{4}):", line)
        if warning:
            file = re.search(r"([\w.-]+\.(?:cs|dll))(?:\(\d+,\d+\))?\s*:", line[:warning.start()])
            source = file[1] if file else "ILLink"
            if not file and "Microsoft.Data.SqlClient." in line[warning.end():]:
                source = "Microsoft.Data.SqlClient"
            warnings[warning[1], source] += 1
    return {
        "linker_warning_lines": sum(warnings.values()),
        "warnings": [{"code": code, "source": source, "count": total}
                     for (code, source), total in sorted(warnings.items())],
        "unlinked_sqlite_archive": any("NativeFileReference" in line and "e_sqlite3.a" in line
                                       for line in lines),
    }


def responses(log, sizes):
    """Reconcile actual response-body totals with files in this publish, per browser."""
    result = []
    browser = None
    total = None
    waiting_for_completion = False
    for line in read_lines(log):
        if "Traceback (most recent call last)" in line:
            raise ValueError("Smoke log contains a failed test")
        if re.fullmatch(r"\S+ \d\S* (?:identity|gzip)", line):
            if browser is not None:
                raise ValueError(f"Incomplete first response for {browser}")
            browser = line
        elif line.startswith("PASS browser smoke "):
            if not waiting_for_completion or line != "PASS browser smoke " + browser.split()[0]:
                raise ValueError("Unexpected browser completion marker")
            browser = total = None
            waiting_for_completion = False
        elif line.startswith("First load response body bytes "):
            if browser is None or total is not None:
                raise ValueError("Unexpected response total in smoke log")
            total = int(line.split()[-1])
        elif line.startswith("First response bytes by file "):
            if total is None or waiting_for_completion:
                raise ValueError("Missing response total before file list")
            measured = json.loads(line[len("First response bytes by file "):])
            if not isinstance(measured, dict):
                raise ValueError("Expected an object of response byte counts")
            groups = Counter()
            assets = set()
            for name, count in measured.items():
                # smoke.py aggregates repeated requests for a file. Only whole bodies count.
                size = sizes.get(name)
                if not size or type(count) is not int or count <= 0 or count % size:
                    raise ValueError(f"Unrecognised file or inconsistent size for {name}")
                if name.endswith(".br") or (browser.endswith(" identity") and name.endswith(".gz")):
                    raise ValueError(f"Unexpected encoding for {name}")
                raw = name.removesuffix(".gz")
                assets.add(raw)
                groups[category(Path(raw).name)] += count
            if sum(groups.values()) != total:
                raise ValueError(f"Response sum disagrees with {browser} total")
            required = {"index.html", "worker.js", "_framework/dotnet.js"}
            if "expected.json" in sizes:
                required.add("expected.json")
            if not required <= assets or not (
                    groups["native runtime"] and groups["GeoBasic.BrowserProbe"]):
                raise ValueError(f"Missing startup assets for {browser}")
            result.append({"browser": browser, "body_bytes": total, "groups": dict(groups)})
            waiting_for_completion = True
    if not result or browser is not None:
        raise ValueError("Incomplete or missing first-response measurements")
    return result


def audit(root, log, smoke_log=None):
    for name in ("index.html", "worker.js", "_framework/dotnet.js"):
        if not (root / name).is_file():
            raise ValueError(f"Expected {name} in the published wwwroot")
    files = sorted(p for p in root.rglob("*") if p.is_file())
    groups = {}
    hosts = []
    sizes = {}
    for path in files:
        size = path.stat().st_size
        sizes[path.relative_to(root).as_posix()] = size
        if path.suffix in (".br", ".gz"):
            if not path.with_suffix("").is_file():
                raise ValueError(f"Orphaned compressed file {path.name}. Publish to a fresh folder.")
            continue
        gzip = path.with_name(path.name + ".gz")
        gzip_size = gzip.stat().st_size if gzip.is_file() else size
        group = category(path.name)
        totals = groups.setdefault(group, {"files": 0, "identity": 0, "gzip_or_identity": 0})
        totals["files"] += 1
        totals["identity"] += size
        totals["gzip_or_identity"] += gzip_size
        if group in HOSTS:
            hosts.append({"file": path.relative_to(root).as_posix(), "group": group,
                          "identity": size, "gzip_or_identity": gzip_size})
    for expected in ("GeoBasic.BrowserProbe", "native runtime"):
        if groups.get(expected, {}).get("files") != 1:
            raise ValueError(f"Expected one {expected} image. Publish to a fresh folder.")
    return {
        "all_files_bytes": sum(sizes.values()),
        "first_response": responses(smoke_log, sizes) if smoke_log else [],
        "identity_bytes": sum(g["identity"] for g in groups.values()),
        "gzip_or_identity_bytes": sum(g["gzip_or_identity"] for g in groups.values()),
        "groups": groups,
        "host_assets": hosts,
        **diagnostics(log),
    }


def report(result):
    print("Published bytes, including all encodings", result["all_files_bytes"])
    print(f"{'Group':26} {'files':>6} {'identity':>12} {'gzip or raw':>12}")
    for group, row in sorted(result["groups"].items()):
        print(f"{group:26} {row['files']:6} {row['identity']:12} {row['gzip_or_identity']:12}")
    print(f"{'One copy of every asset':33} {result['identity_bytes']:12} {result['gzip_or_identity_bytes']:12}")
    if not result["first_response"]:
        print("Use --smoke-log for network measurements.")
    for example in result["first_response"]:
        print("First output", example["browser"], example["body_bytes"], "body bytes")
        for group, count in sorted(example["groups"].items()):
            print(f"  {group:24} {count:12}")
    print("Host dependencies", len(result["host_assets"]), "files (see --json for names)")
    print("Linker warning lines", result["linker_warning_lines"])
    for row in result["warnings"]:
        print(row["code"], row["source"], row["count"])
    if result["unlinked_sqlite_archive"]:
        print("Publish also reported the unlinked native SQLite archive.")


def m1_findings(result):
    """Apply the M1 transfer budget only to completed browser measurements."""
    if result["linker_warning_lines"]:
        yield "Linker warnings remain in the browser publish."
    measured = set()
    for item in result["first_response"]:
        browser, _, encoding = item["browser"].split()
        if encoding == "gzip":
            measured.add(browser)
            if item["body_bytes"] > 5_800_000:
                yield f"{browser} exceeded the 5,800,000-byte first-output budget."
    for missing in sorted({"chrome", "firefox"} - measured):
        yield f"Missing {missing} gzip smoke measurement."


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wwwroot", type=Path)
    parser.add_argument("publish_log", type=Path)
    parser.add_argument("--smoke-log", type=Path, help="smoke.py output from this publish")
    parser.add_argument("--json", action="store_true", help="emit a machine-readable inventory")
    parser.add_argument("--check-hosts", action="store_true",
                        help="exit 1 if the listed host assemblies or native SQLite warning remain")
    parser.add_argument("--check-m1", action="store_true",
                        help="also require no linker warnings and both browsers within the M1 gzip budget")
    args = parser.parse_args()
    try:
        result = audit(args.wwwroot, args.publish_log, args.smoke_log)
    except (OSError, ValueError) as error:
        parser.error(str(error))
    if args.json:
        print(json.dumps(result, indent=2, sort_keys=True))
    else:
        report(result)
    findings = list(m1_findings(result)) if args.check_m1 else []
    if (args.check_hosts or args.check_m1) and (result["host_assets"] or result["unlinked_sqlite_archive"]):
        findings.append("Desktop dependencies remain in the browser publish.")
    for finding in findings:
        print(finding, file=sys.stderr)
    return 1 if findings else 0


if __name__ == "__main__":
    sys.exit(main())
