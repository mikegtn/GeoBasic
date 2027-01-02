#!/usr/bin/env python3
"""Package and verify dual-compiler portable distributions and notices."""

import argparse
import hashlib
import tarfile
import zipfile
from pathlib import Path


RUNTIMES = ("win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64")


def digest(stream):
    hash_value = hashlib.sha256()
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        hash_value.update(block)
    return hash_value.hexdigest()


def expected_files(template, rid):
    extension = ".exe" if rid.startswith("win-") else ""
    files = {name + extension: template / (name + extension)
             for name in ("geobasic", "geobasic-cs")}
    for module in ("HttpApi.blc", "Xml.blc", "Data.blc"):
        files[f"modules/{module}"] = template / "modules" / module
    notices = template / "Notices"
    files.update({path.relative_to(template).as_posix(): path
                  for path in sorted(notices.rglob("*")) if path.is_file()})
    for name, path in files.items():
        if not path.is_file():
            raise FileNotFoundError(path)
        if not path.stat().st_size:
            raise ValueError(f"Empty release member: {name}")
    if "Notices/THIRD-PARTY-NOTICES.txt" not in files or "Notices/DOTNET-LICENSE.TXT" not in files:
        raise ValueError(f"Incomplete notices for {rid}")
    return files


def verify_files(files, members, open_member):
    if sorted(members) != sorted(files):
        raise ValueError("Archive inventory differs from the expected distribution.")
    for name, path in files.items():
        with path.open("rb") as original, open_member(name) as member:
            if digest(original) != digest(member):
                raise ValueError(f"Archive member differs from the build output: {name}")


def make_zip(destination, files):
    with zipfile.ZipFile(destination, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for name, path in files.items():
            archive.write(path, name)
    with zipfile.ZipFile(destination) as archive:
        verify_files(files, archive.namelist(), archive.open)


def make_tar(destination, files):
    with tarfile.open(destination, "w:gz", compresslevel=6) as archive:
        for name, path in files.items():
            member = archive.gettarinfo(str(path), name)
            member.mode = 0o755 if name in ("geobasic", "geobasic-cs") else 0o644
            member.uid = member.gid = 0
            member.uname = member.gname = "root"
            with path.open("rb") as source:
                archive.addfile(member, source)
    with tarfile.open(destination, "r:gz") as archive:
        verify_files(files, archive.getnames(), archive.extractfile)
        for name in ("geobasic", "geobasic-cs"):
            if archive.getmember(name).mode != 0o755:
                raise ValueError(f"Archive launcher has incorrect permissions: {name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--templates", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--version", required=True)
    parser.add_argument("--rid", action="append", choices=RUNTIMES,
                        help="Package only this target. Repeat for multiple targets. Defaults to all targets.")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    notices = {}
    for rid in args.rid or RUNTIMES:
        files = expected_files(args.templates / rid, rid)
        archive_name = f"GeoBasic-{args.version}-{rid}"
        if rid.startswith("win-"):
            destination = args.output / (archive_name + ".zip")
            make_zip(destination, files)
        else:
            destination = args.output / (archive_name + ".tar.gz")
            make_tar(destination, files)
        notices.update({f"{rid}/{name}": path for name, path in files.items()
                        if name.startswith("Notices/")})
        print(f"Verified {destination} ({destination.stat().st_size:,} bytes)", flush=True)
    destination = args.output / f"GeoBasic-{args.version}-dependency-notices.zip"
    make_zip(destination, notices)
    print(f"Verified {destination} ({destination.stat().st_size:,} bytes)", flush=True)


if __name__ == "__main__":
    main()
