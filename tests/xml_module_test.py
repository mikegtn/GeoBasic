"""Exercise packaged Xml with native commands or published DLLs and an empty module store."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.dom.minidom as dom
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
BOARD = """<?xml version="1.0" encoding="utf-16"?>
<!--board--><?mode test?><board xmlns:r="urn:rail">
  <service id="1A23" platform="2">Bath <via>via Bristol</via> at 10:20</service>
  <service id="1B07" platform="1">Taunton at 10:25</service>
  <r:note r:id="N1"><![CDATA[Note & text]]></r:note>
  <note xmlns="urn:other">Other</note>
</board><!--end-->"""
LAYOUT = """<?xml version="1.0" encoding="utf-16"?>
<ui:Window xmlns:ui="urn:geobasic:ui" Title="Board">
  <ui:StackPanel Name="panel">
    <ui:Label Name="caption"><![CDATA[First & last]]></ui:Label>
    <!-- comment --><?layout test?><ui:Button Name="next" Text="Go &#x1F686;"/>
  </ui:StackPanel>
</ui:Window>"""
FLAT = '<service>\n <code>004</code><Code>Other</Code><empty/><blank>  </blank><platform>2</platform>\n</service>'


def check_files(work):
    values = {item.tag: item.text or "" for item in ET.parse(work / "service.xml").getroot()}
    assert values == {"code": "004", "empty": "", "blank": "  ", "platform": "4", "status": "Bristol & Bath <🚆>"}
    changed = (work / "amended.xml").read_text("utf-8-sig")
    expected = BOARD.replace('platform="2"', 'platform="4"')
    assert ET.canonicalize(changed, with_comments=True) == ET.canonicalize(expected, with_comments=True)
    document = dom.parseString(changed)
    assert document.documentElement.getAttribute("xmlns:r") == "urn:rail"
    assert document.getElementsByTagNameNS("urn:rail", "note")[0].getAttributeNS("urn:rail", "id") == "N1"
    assert ET.canonicalize(from_file=work / "edited.xml") == ET.canonicalize("<a><b/><c/><d>changed</d></a>")


def exercise(commands, work):
    env = dict(os.environ, GEOBASIC_MODULE_STORE=str(work / "empty-store"))

    def run(cmd, *args):
        result = subprocess.run([*cmd, *map(str, args)], cwd=work, env=env, capture_output=True,
                                encoding="utf-8", timeout=150)
        assert result.returncode == 0, (cmd, args, result.stdout, result.stderr)
        return result.stdout

    for file in (ROOT / "tests/xml").glob("*.bas"):
        shutil.copyfile(file, work / file.name)
    for name in ("ui-canvas-designer.bas", "ui-designer-document.bas", "xml-board.bas", "change.xml"):
        shutil.copyfile(ROOT / "examples" / name, work / name)
    modules = []
    for n, cmd in enumerate(commands):
        print(run(cmd, "--help").splitlines()[:2], flush=True)
        compiled = work / f"compiled-{n}.blc"
        run(cmd, "compile", ROOT / "src/GeoBasic.Cli/modules/Xml.bas", compiled)
        run(cmd, "check", compiled)
        modules.append(compiled.read_bytes())
        assert "Xml\tpackaged\t" in run(cmd, "query-modules")
        library = Path(cmd[-1]).parent / "modules" / "Xml.blc"
        listing = run(cmd, "disassemble", library).replace("\\", "/")
        assert "  ; Xml.bas:" in listing and "/Xml.bas:" not in listing
    assert all(module == modules[0] for module in modules), "Xml.bas"
    if len(modules) > 1:
        print("PASS identical bytecode Xml.bas", flush=True)
    programs = sorted(file.name for file in (ROOT / "tests/xml").glob("*.bas"))
    for source in [*programs, "xml-board.bas", "ui-canvas-designer.bas"]:
        blobs = []
        for n, cmd in enumerate(commands):
            target = work / f"{n}-{source}.blc"
            run(cmd, "check", source)
            run(cmd, "compile", source, target)
            run(cmd, "check", target)
            blobs.append(target.read_bytes())
            for path in (source, target):
                (work / "layout.xml").write_text(LAYOUT, encoding="utf-16")
                (work / "board.xml").write_text(BOARD, encoding="utf-16")
                (work / "service.xml").write_text(FLAT, encoding="utf-8")
                (work / "protected.xml").write_text("unchanged", encoding="utf-8")
                args = ["--self-test"] if source == "ui-canvas-designer.bas" else []
                if source == "xml-board.bas":
                    args = ["change.xml", ROOT / "examples/board.xml", "result.xml"]
                for name in ("amended.xml", "edited.xml", "updated.xml", "result.xml"):
                    (work / name).unlink(missing_ok=True)
                output = run(cmd, "run", path, *args)
                if source == "xml-board.bas":
                    assert output.strip() == "1A23  Bath via Bristol at 10:20  Platform 4", output
                    before = Path(args[1]).read_text(encoding="utf-8")
                    expected = before.replace('platform="2"', 'platform="4"')
                    assert ET.canonicalize(from_file=work / "result.xml") == ET.canonicalize(expected)
                else:
                    assert "PASS " in output, output
                if source == "roundtrip.bas":
                    check_files(work)
                print(Path(cmd[-1]).stem, Path(path).name, output.strip(), flush=True)
        assert all(blob == blobs[0] for blob in blobs), source
        if len(blobs) > 1:
            print("PASS identical bytecode", source, flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("compilers", nargs="+", type=Path)
    options = parser.parse_args()
    commands = [(["dotnet"] if path.suffix.lower() == ".dll" else []) + [str(path.resolve())]
                for path in options.compilers]
    with tempfile.TemporaryDirectory(prefix="xml module ") as directory:
        exercise(commands, Path(directory))
