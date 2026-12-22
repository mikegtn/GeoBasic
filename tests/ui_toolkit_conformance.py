"""Run the same GeoBasic form with the installed graphical backends.

Requires the relevant Python toolkit dependencies and a graphical desktop
(or an appropriate virtual display). Supply any subset with --backend.
"""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


PROGRAM = """
Class FormModel
    Public Property Station As String
    Public Property Express As Boolean
    Public Property Status As String
End Class

Dim model = New FormModel()
model.Station = "Bath Spa"
model.Status = "Ready"
Dim backend = ReadLine()
Dim window = New UIWindow("Station form", backend)
window.LoadFile("ui-form.xml")
Dim save = New UIElement("Button", "save")
save.Text = "Save"
window.Find("form").Add(save)
window.Find("station").Bind(model, "Station", "Text", True)
window.Find("express").Bind(model, "Express", "Checked", True)
window.Find("status").Bind(model, "Status")

Try
    window.Show()
    Print window.IsOpen
    Print window.Find("station").Text
    model.Station = "Bristol Temple Meads"
    model.Express = True
    model.Status = "Updated"
    window.Refresh()
    Print window.Find("station").Text
    Print window.Find("express").Checked
    Print window.Find("status").Text
    save.Text = "Submit"
    save.Enabled = False
    window.Width = 550
    window.Height = 360
    window.Refresh()
    Print window.Find("save").Text
    Dim event = window.NextEvent(0)
    Print event = Nothing
    If event <> Nothing Then
        Print event.Kind
        Print event.Name
        Print event.Text
        Print event.Checked
    End If
Finally
    window.Close()
End Try
Print window.IsOpen
"""

EXPECTED = [
    "True", "Bath Spa", "Bristol Temple Meads", "True",
    "Updated", "Submit", "True", "False",
]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--backend", action="append",
                        help="Backend to exercise; repeat to select several")
    args = parser.parse_args()
    runtime = args.runtime.resolve(strict=True)
    command = ["dotnet", str(runtime)] if runtime.suffix == ".dll" else [str(runtime)]
    available = ["Windows", "Tk", "GTK", "Qt"] if sys.platform == "win32" else ["Tk", "GTK", "Qt"]
    backends = args.backend or available
    example = Path(__file__).resolve().parents[1] / "examples" / "ui-form.xml"

    with tempfile.TemporaryDirectory(prefix="geobasic-toolkit-") as directory:
        directory = Path(directory)
        shutil.copyfile(example, directory / example.name)
        source = directory / "form.bas"
        source.write_text(PROGRAM, encoding="utf-8")
        compiled = source.with_suffix(".blc")
        compilation = subprocess.run([*command, "compile", str(source), str(compiled)],
                                     cwd=directory, timeout=30, capture_output=True,
                                     text=True, encoding="utf-8")
        if compilation.returncode:
            raise RuntimeError(compilation.stderr)
        for backend in backends:
            for program in (source, compiled):
                result = subprocess.run(
                    [*command, "run", str(program)], cwd=directory,
                    input=backend + "\n", capture_output=True, text=True,
                    encoding="utf-8", timeout=30,
                )
                if result.returncode or result.stdout.splitlines() != EXPECTED:
                    raise AssertionError(f"{backend} {program.suffix}: {result.stdout}\n{result.stderr}")
                print(f"PASS {backend} {program.suffix}")


if __name__ == "__main__":
    main()
