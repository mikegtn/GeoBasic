"""Prepare the 0.53 companion assets from tested packages and the public 0.52 kit."""
import argparse
import hashlib
import shutil
import tarfile
import zipfile
from pathlib import Path

from package_portable import RUNTIMES, digest


def skill(previous, dest):
    expected = "e38a57b773b2d5ba95af509b0ce259be2144a3b3624152ca0ee26c3d2c9c106b"
    if hashlib.sha256(previous.read_bytes()).hexdigest() != expected:
        raise ValueError("Unexpected GeoBasic-Skill-0.52.zip")
    with zipfile.ZipFile(previous) as old, zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED) as out:
        for name in old.namelist():
            data = old.read(name)
            if name.endswith((".py", ".json", ".md")) and not name.endswith("VALIDATION.md"):
                text = data.decode("utf-8").replace("0.52.0", "0.53.0")
                text = text.replace(r"0\.52\.0", r"0\.53\.0")
                text = text.replace("0.52-release-notes", "0.53-release-notes")
                text = text.replace("GeoBook-0.52", "GeoBook-0.53").replace("GeoBook 0.52", "GeoBook 0.53")
                text = text.replace("**0.52**", "**0.53**").replace("language 0.52,", "language 0.53,")
                if name.endswith("SKILL.md"):
                    text = text.replace("types, libraries,", "types, Decimal, Data, direct binding, libraries,")
                    text = text.replace("## Establish the version", """## Working with 0.53 data

Read the [Data guide](references/data.md) and [technical reference](references/GeoBook-0.53-Appendix-A.md).
Use Decimal literals such as 0.10D for money. Preserve source cells, distinguish missing values from
zero and keep conversion diagnostics. Require an explicit application policy before rounding a value.
Bind Data.ITableView directly to the grid and use stable keys to follow selections through a sort.
From the kit root, run `geobasic run examples/data-summary/summary.bas Terminal` to inspect a group.

## Establish the version""")
                if name.endswith("snapshot_reference.py"):
                    text = text.replace("FIXED = [", "FIXED = ['docs/data.md', 'src/GeoBasic.Cli/modules/Data.bas', ")
                data = text.encode("utf-8")
            out.writestr(name, data)
        for name in ("data.md", "GeoBook-0.53.md", "GeoBook-0.53-Appendix-A.md"):
            body = (Path("docs") / name).read_text("utf8")
            body = body.replace("](../", "](https://github.com/mikegtn/GeoBasic/blob/v0.53.0/")
            out.writestr("geobasic/references/" + name, body)
        for name in ("payments.csv", "summary.bas", "summary.xml"):
            path = Path("examples/data-summary") / name
            out.write(path, "geobasic/" + path.as_posix())


def companions(stage, previous):
    expected = {"geobasic-0.53.0.vsix", "GeoBasic-0.53.0-signing.cer"}
    for name in ("GeoBook-0.53.pdf", "GeoBook-0.53-Appendix-A.pdf"):
        shutil.copyfile(Path("docs") / name, stage / name)
        expected.add(name)
    guide = "GeoBasic-0.53.0-INSTALL.md"
    shutil.copyfile("installer/README.md", stage / guide)
    kit = "GeoBasic-Skill-0.53.zip"
    skill(previous, stage / kit)
    notices = "GeoBasic-0.53.0-dependency-notices.zip"
    expected.update((guide, kit, notices))
    required = {"modules/Data.blc", "modules/Xml.blc", "modules/HttpApi.blc",
                "Notices/THIRD-PARTY-NOTICES.txt", "Notices/DOTNET-LICENSE.TXT"}
    with zipfile.ZipFile(stage / notices, "w", zipfile.ZIP_DEFLATED) as dest:
        for rid in RUNTIMES:
            prefix = "GeoBasic-0.53.0-" + rid
            win = rid.startswith("win-")
            name = prefix + (".zip" if win else ".tar.gz")
            expected.add(name)
            if win:
                expected.add(prefix + ".msix")
            with (zipfile.ZipFile(stage / name) if win else tarfile.open(stage / name)) as archive:
                names = set(archive.namelist() if win else archive.getnames())
                if not required <= names:
                    raise ValueError(f"{rid} missing {required - names}")
                for item in sorted(names):
                    if item.startswith("Notices/"):
                        source = archive.open(item) if win else archive.extractfile(item)
                        with source:
                            dest.writestr(f"{rid}/{item}", source.read())
    actual = {p.name for p in stage.iterdir()}
    if expected != actual:
        raise ValueError(f"Unexpected release inventory difference {actual ^ expected}")
    with (stage / "SHA256SUMS.txt").open("w", encoding="ascii", newline="\n") as manifest:
        for name in sorted(expected):
            path = stage / name
            if not path.stat().st_size:
                raise ValueError(f"Empty {name}")
            with path.open("rb") as f:
                print(digest(f), name, sep="  ", file=manifest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", type=Path)
    parser.add_argument("previous", type=Path)
    args = parser.parse_args()
    companions(args.stage, args.previous)
